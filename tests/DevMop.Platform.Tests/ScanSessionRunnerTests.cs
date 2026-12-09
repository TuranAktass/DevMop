using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class ScanSessionRunnerTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public async Task CancellationDuringProposalsKeepsProjectsSizesAndEarlierProposals()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("app.csproj", "<Project />");
        var bin = sandbox.CreateDirectory("bin");
        sandbox.WriteFile("bin/output.txt", "hello");
        sandbox.CreateDirectory("obj");
        var scope = await ScopeAsync(sandbox.Root);
        var registry = ProviderRegistry.Create([new DotNetProvider(scope)], []).Value!;
        using var cancellation = new CancellationTokenSource();
        var progress = new List<ScanProgress>();
        var observer = new InlineProgress(update =>
        {
            progress.Add(update);
            if (update.Proposals == 1) cancellation.Cancel();
        });

        var result = await new ScanSessionRunner(FileSystem).RunAsync(scope, registry, observer, cancellation.Token);

        Assert.Equal(ScanStatus.Cancelled, result.Status);
        Assert.Single(result.Discovery.Projects);
        Assert.Equal(2, result.Storage!.FileEntries);
        Assert.Equal(bin, Assert.Single(result.Proposals).Path);
        Assert.Equal(ScanPhase.Finished, progress[^1].Phase);
        Assert.Equal(1, progress[^1].Proposals);
    }

    [Fact]
    public async Task ScanStreamsWarningsAndRetainsTheReadableResults()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        sandbox.WriteFile("requirements.txt", "");
        target.WriteFile("outside.txt", "outside");
        var junction = WindowsJunctionFixture.Create(sandbox, "link", target);
        var scope = await ScopeAsync(sandbox.Root);
        var progress = new List<ScanProgress>();

        var result = await new ScanSessionRunner(FileSystem).RunAsync(scope, ProviderRegistry.Create([], []).Value!,
            new InlineProgress(progress.Add));

        Assert.Equal(ScanStatus.Partial, result.Status);
        Assert.Single(result.Discovery.Projects);
        Assert.Equal(1, result.Storage!.FileEntries);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(junction, warning.Path);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, warning.Code);
        Assert.Contains(progress, update => update.LatestWarning == warning && update.Phase != ScanPhase.Finished);
    }

    [Fact]
    public async Task PrecancelledScanReturnsAnEmptyCancelledResult()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("requirements.txt", "");
        var scope = await ScopeAsync(sandbox.Root);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await new ScanSessionRunner(FileSystem).RunAsync(scope, ProviderRegistry.Create([], []).Value!,
            cancellationToken: cancellation.Token);

        Assert.Equal(ScanStatus.Cancelled, result.Status);
        Assert.Empty(result.Discovery.Projects);
        Assert.Empty(result.Proposals);
        Assert.Null(result.Storage);
    }

    private static async Task<ScanScope> ScopeAsync(string path)
    {
        var result = await new ScanRootResolver(FileSystem)
            .ResolveAsync([new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private sealed class InlineProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }
}
