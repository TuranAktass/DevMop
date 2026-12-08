using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class ScanRootResolverTests
{
    [Fact]
    public async Task OverlappingRootsAreScannedOnce()
    {
        using var sandbox = new TempSandbox();
        var parent = sandbox.CreateDirectory("a");
        var nested = sandbox.CreateDirectory("a/nested");
        var scope = await ResolveAsync([Root(nested), Root(parent), Root(parent)], []);
        Assert.True(scope.IsSuccess);
        Assert.Single(scope.Value!.Roots);
        Assert.Equal(parent, scope.Value.Roots[0].Path);
    }

    [Fact]
    public async Task SimilarPathPrefixesRemainSeparateRoots()
    {
        using var sandbox = new TempSandbox();
        var a = sandbox.CreateDirectory("a");
        var ab = sandbox.CreateDirectory("ab");
        var scope = await ResolveAsync([Root(a), Root(ab)], []);
        Assert.True(scope.IsSuccess);
        Assert.Equal(2, scope.Value!.Roots.Length);
    }

    [Fact]
    public async Task ScanExclusionSkipsDescendantsAndPreservesSibling()
    {
        using var sandbox = new TempSandbox();
        var excluded = sandbox.CreateDirectory("a/bin");
        sandbox.WriteFile("a/bin/skip.txt", "skip");
        var kept = sandbox.WriteFile("a/keep.txt", "keep");
        var root = sandbox.CreateDirectory("a");
        var scope = await ResolveAsync([Root(root)], [new ExclusionRule(Guid.NewGuid(), excluded, ExclusionScope.Scan)]);
        Assert.True(scope.IsSuccess);
        var records = new List<WalkRecord>();
        await foreach (var record in new SafeDirectoryWalker(new WindowsFileSystemReader())
            .WalkAsync(root, isExcluded: scope.Value!.IsExcluded)) records.Add(record);
        Assert.Contains(records, record => record.Entry?.Path == kept);
        Assert.DoesNotContain(records, record => record.Path == excluded ||
            record.Path.StartsWith(excluded + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WildcardExclusionIsRejected()
    {
        using var sandbox = new TempSandbox();
        var result = await ResolveAsync([Root(sandbox.Root)],
            [new ExclusionRule(Guid.NewGuid(), Path.Combine(sandbox.Root, "*"), ExclusionScope.Scan)]);
        Assert.Equal(ApplicationErrorCode.InvalidInput, result.Error?.Code);
    }

    [Fact]
    public async Task JunctionRootIsRejected()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var source = new TempSandbox();
        using var target = new TempSandbox();
        var link = WindowsJunctionFixture.Create(source, "junction", target);
        var result = await ResolveAsync([Root(link)], []);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code);
    }

    [Fact]
    public async Task CancellationStopsRootResolution()
    {
        using var sandbox = new TempSandbox();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new ScanRootResolver(new WindowsFileSystemReader())
                .ResolveAsync([Root(sandbox.Root)], [], cancellation.Token));
    }

    private static ScanRoot Root(string path) => new(Guid.NewGuid(), path, DateTimeOffset.UtcNow);

    private static ValueTask<Outcome<ScanScope>> ResolveAsync(IEnumerable<ScanRoot> roots,
        IEnumerable<ExclusionRule> exclusions) =>
        new ScanRootResolver(new WindowsFileSystemReader()).ResolveAsync(roots, exclusions, CancellationToken.None);
}
