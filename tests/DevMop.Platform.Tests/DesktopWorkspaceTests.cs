using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using DevMop.Desktop;
using DevMop.Desktop.ViewModels;
using DevMop.Domain;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class DesktopWorkspaceTests
{
    [Fact]
    public async Task ShellLoadsNavigationAndCanScanAndReviewWithoutNetwork()
    {
        using var sandbox = new TempSandbox();
        var state = sandbox.CreateDirectory("state");
        var folder = sandbox.CreateDirectory("workspace");
        var file = sandbox.WriteFile("workspace/bin/generated.txt", "generated");
        sandbox.WriteFile("workspace/app.csproj", "<Project />");
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessProgram), AvaloniaTestIsolationLevel.PerTest);
        await session.Dispatch(async () =>
        {
            var model = new WorkspaceViewModel(new DesktopWorkspace(state));
            await model.InitializeAsync();
            var window = new MainWindow { DataContext = model };
            try
            {
                window.Measure(new Size(1100, 760));
                var navigation = window.FindControl<TabControl>("Navigation");
                Assert.NotNull(navigation);
                Assert.Equal(8, navigation!.Items.Count);
                var exportButton = window.FindControl<Button>("ExportScanButton");
                Assert.NotNull(exportButton);
                Assert.False(exportButton!.IsEnabled);
                Assert.Empty(model.Roots);
                Assert.Null(model.SelectedCache);
                model.RootInput = folder;
                await model.AddRootAsync();
                model.SelectedRoot = Assert.Single(model.Roots);
                await model.ScanAsync();
                Assert.True(exportButton.IsEnabled);
                model.SelectedProject = Assert.Single(model.Projects);
                await model.InspectProjectAsync();
                var candidate = Assert.Single(model.Candidates);
                Assert.True(candidate.Eligible);
                candidate.IsSelected = true;
                await model.ReviewAsync();
                Assert.True(model.HasReview);
                Assert.False(model.ApplyCommand.CanExecute(null));
                model.Acknowledged = true;
                Assert.True(model.ApplyCommand.CanExecute(null));
                candidate.IsSelected = false;
                Assert.False(model.HasReview);
                Assert.False(model.ApplyCommand.CanExecute(null));
                await model.RemoveRootAsync();
                Assert.Empty(model.Roots);
                Assert.True(File.Exists(file));
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ScanReportExportsAllDiscoveredProjectsAndPreservesAnExistingFile()
    {
        using var sandbox = new TempSandbox();
        var folder = sandbox.CreateDirectory("workspace");
        var exports = sandbox.CreateDirectory("exports");
        sandbox.WriteFile("workspace/First/First.csproj", "<Project />");
        sandbox.WriteFile("workspace/=Second,Project/requirements.txt", "");
        var model = new WorkspaceViewModel(new DesktopWorkspace(sandbox.CreateDirectory("state"))) { RootInput = folder };
        await model.AddRootAsync();
        await model.ScanAsync();
        model.ProjectFilter = "First";
        Assert.Single(model.Projects);

        var destination = Path.Combine(exports, "scan.zip");
        await model.ExportScanReportAsync(() => Task.FromResult<string?>(destination));
        Assert.Equal("Scan report saved: scan.zip", model.Status);
        using (var archive = ZipFile.OpenRead(destination))
        {
            Assert.Equal(3, archive.Entries.Count);
            using var summary = new StreamReader(archive.GetEntry("summary.txt")!.Open());
            var summaryText = await summary.ReadToEndAsync();
            Assert.Contains("Scan status: Completed", summaryText);
            Assert.Contains("Projects: 2", summaryText);
            Assert.Contains("Logical bytes:", summaryText);
            Assert.DoesNotContain(folder, summaryText);
            using var diagnostic = new StreamReader(archive.GetEntry("diagnostics.json")!.Open());
            var diagnosticText = await diagnostic.ReadToEndAsync();
            Assert.DoesNotContain(folder, diagnosticText);
            Assert.DoesNotContain("Second,Project", diagnosticText);
            Assert.Contains("\"schemaVersion\":2", diagnosticText);
            using var csv = new StreamReader(archive.GetEntry("projects.csv")!.Open());
            Assert.Equal("Project,Path,Workspace,Technologies,Artifact proposals,Project ID", await csv.ReadLineAsync());
            var rows = await csv.ReadToEndAsync();
            Assert.Contains("\"First\"", rows);
            Assert.Contains("\"'=Second,Project\"", rows);
            Assert.Contains("\".NET\"", rows);
            Assert.Contains("\"Python\"", rows);
        }

        var original = await File.ReadAllBytesAsync(destination);
        await model.ExportScanReportAsync(() => Task.FromResult<string?>(destination));
        Assert.Equal("The export file already exists. Choose a new filename.", model.Status);
        Assert.Equal(original, await File.ReadAllBytesAsync(destination));

        var cancelled = Path.Combine(exports, "cancelled.zip");
        await model.ExportScanReportAsync(() =>
        {
            model.CancelCurrent();
            return Task.FromResult<string?>(cancelled);
        });
        Assert.Equal("Cancelled.", model.Status);
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFiles(exports)));
    }

    [Fact]
    public async Task ProtectedCandidateIsNotSelectableAndNewSettingsBlockAnExistingReview()
    {
        using var sandbox = new TempSandbox();
        var state = sandbox.CreateDirectory("state");
        var folder = sandbox.CreateDirectory("workspace");
        sandbox.WriteFile("workspace/app.csproj", "<Project />");
        var safe = sandbox.WriteFile("workspace/bin/generated.txt", "generated");
        sandbox.WriteFile("workspace/obj/.env.local", "keep");
        var workspace = new DesktopWorkspace(state);
        var model = new WorkspaceViewModel(workspace) { RootInput = folder };
        await model.AddRootAsync();
        await model.ScanAsync();
        model.SelectedProject = Assert.Single(model.Projects);
        await model.InspectProjectAsync();
        var blocked = Assert.Single(model.Candidates, candidate => candidate.Disposition == nameof(SafetyDisposition.Blocked));
        blocked.IsSelected = true;
        Assert.False(blocked.IsSelected);
        var allowed = Assert.Single(model.Candidates, candidate => candidate.Eligible);
        var review = await workspace.ReviewAsync([new(Guid.NewGuid(), allowed.Detail.Proposal)],
            DevMop.Application.Cleanup.CleanupAction.PermanentlyDelete, CancellationToken.None);
        Assert.True(review.IsSuccess, review.Error?.Code.ToString());

        Assert.True((await new DesktopWorkspace(state).SaveSettingsAsync(100 << 20, [safe])).IsSuccess);
        var result = await workspace.ApplyAsync(review.Value!, review.Value!.ContentHash, CancellationToken.None);

        Assert.Equal(DevMop.Application.Contracts.ApplicationErrorCode.SafetyBlocked, result.Error?.Code);
        Assert.True(File.Exists(safe));
    }

    public static class HeadlessProgram
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
