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
                Assert.Empty(model.Roots);
                Assert.Null(model.SelectedCache);
                model.RootInput = folder;
                await model.AddRootAsync();
                model.SelectedRoot = Assert.Single(model.Roots);
                await model.ScanAsync();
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
