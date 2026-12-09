using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class NodeAndNextProviderTests
{
    private const string NextManifest = """{"dependencies":{"next":"^16.0.0"}}""";
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Theory]
    [InlineData("package-lock.json")]
    [InlineData("pnpm-lock.yaml")]
    [InlineData("yarn.lock")]
    [InlineData("bun.lock")]
    public async Task NodeReportsProjectModulesWithLockfileEvidence(string name)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("app/package.json", "{}");
        var lockfile = sandbox.WriteFile($"app/{name}", "");
        var modules = sandbox.CreateDirectory("app/node_modules");
        sandbox.CreateDirectory("node_modules");
        sandbox.CreateDirectory("app/other/node_modules");
        var scope = await ScopeAsync(sandbox.Root);
        var provider = new NodeProvider(scope);
        var project = Descriptor(sandbox.Resolve("app"));

        var candidate = Assert.Single(await CollectAsync(provider, project)).Value!;
        Assert.Equal(modules, candidate.Path);
        Assert.Equal(lockfile, candidate.Evidence.Source);
        Assert.Equal(ArtifactKind.DependencyCache, candidate.Kind);
        Assert.Equal(Recoverability.Unknown, candidate.Recoverability);
        Assert.Null(candidate.EstimatedReclaimableBytes);
    }

    [Fact]
    public async Task LockfileAloneDoesNotConfirmNodeProject()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("package-lock.json", "{}");
        sandbox.CreateDirectory("node_modules");
        var provider = new NodeProvider(await ScopeAsync(sandbox.Root));

        Assert.Empty(await CollectAsync(provider, Descriptor(sandbox.Root)));
    }

    [Fact]
    public async Task NextDependencyAndOutputMarkersAreBothRequired()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("plain/package.json", """{"scripts":{"build":"next build"}}""");
        sandbox.CreateDirectory("plain/.next/static");
        sandbox.WriteFile("plain/.next/build-manifest.json", "{}");
        sandbox.WriteFile("next/package.json", NextManifest);
        sandbox.CreateDirectory("next/.next/static");
        sandbox.CreateDirectory("next/out");
        var provider = new NextProvider(await ScopeAsync(sandbox.Root));

        Assert.Empty(await CollectAsync(provider, Descriptor(sandbox.Resolve("plain"))));
        Assert.Empty(await CollectAsync(provider, Descriptor(sandbox.Resolve("next"))));
    }

    [Fact]
    public async Task ConfirmedBuildAndStaticExportAreReportedThroughTheRegistry()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("app/package.json", NextManifest);
        sandbox.WriteFile("app/.next/package.json", "{}");
        var buildMarker = sandbox.WriteFile("app/.next/build-manifest.json", "{}");
        sandbox.CreateDirectory("app/.next/static");
        var exportMarker = sandbox.WriteFile("app/out/404.html", "<html></html>");
        sandbox.CreateDirectory("app/out/_next/static");
        var scope = await ScopeAsync(sandbox.Root);
        var found = await new ProjectDiscovery(new SafeDirectoryWalker(FileSystem)).DiscoverAsync(scope);
        var project = Assert.Single(found.Projects);
        var descriptor = new ProjectDescriptor(project.Id, project.Path);
        var registry = ProviderRegistry.Create([new NodeProvider(scope), new NextProvider(scope)], []).Value!;
        var provider = registry.GetProvider("next").Value!;
        var results = await CollectAsync(provider, descriptor);

        Assert.Collection(results,
            result =>
            {
                Assert.Equal(sandbox.Resolve("app/.next"), result.Value!.Path);
                Assert.Equal(buildMarker, result.Value.Evidence.Source);
                Assert.Equal(ArtifactKind.BuildOutput, result.Value.Kind);
            },
            result =>
            {
                Assert.Equal(sandbox.Resolve("app/out"), result.Value!.Path);
                Assert.Equal(exportMarker, result.Value.Evidence.Source);
            });
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    public async Task InvalidJsonReturnsTypedFailures(string content)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("package.json", content);
        var scope = await ScopeAsync(sandbox.Root);
        var project = Descriptor(sandbox.Root);

        Assert.Equal(ApplicationErrorCode.InvalidInput,
            Assert.Single(await CollectAsync(new NodeProvider(scope), project)).Error?.Code);
        Assert.Equal(ApplicationErrorCode.InvalidInput,
            Assert.Single(await CollectAsync(new NextProvider(scope), project)).Error?.Code);
    }

    [Fact]
    public async Task ExclusionsAndNestedJunctionsBlockOutputProposals()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        sandbox.WriteFile("package.json", NextManifest);
        sandbox.WriteFile(".next/build-manifest.json", "{}");
        WindowsJunctionFixture.Create(sandbox, ".next/static", target);
        var excluded = sandbox.WriteFile("node_modules/keep.txt", "keep");
        var scope = await ScopeAsync(sandbox.Root, new ExclusionRule(Guid.NewGuid(), excluded, ExclusionScope.Scan));
        var project = Descriptor(sandbox.Root);

        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            Assert.Single(await CollectAsync(new NextProvider(scope), project)).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            Assert.Single(await CollectAsync(new NodeProvider(scope), project)).Error?.Code);
    }

    [Fact]
    public async Task CancellationStopsFurtherNextProposals()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("package.json", NextManifest);
        sandbox.WriteFile(".next/build-manifest.json", "{}");
        sandbox.CreateDirectory(".next/static");
        var scope = await ScopeAsync(sandbox.Root);
        var project = Descriptor(sandbox.Root);
        using var cancellation = new CancellationTokenSource();
        await using var results = new NextProvider(scope).DiscoverArtifactsAsync(project, FileSystem, cancellation.Token)
            .GetAsyncEnumerator();
        Assert.True(await results.MoveNextAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await results.MoveNextAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new NodeProvider(scope).DetectAsync(project, FileSystem, cancellation.Token));
    }

    private static ProjectDescriptor Descriptor(string path) => new(Guid.NewGuid(), path);

    private static async Task<ScanScope> ScopeAsync(string path, params ExclusionRule[] exclusions)
    {
        var result = await new ScanRootResolver(FileSystem)
            .ResolveAsync([new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], exclusions, CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private static async Task<List<Outcome<ArtifactProposal>>> CollectAsync(IEcosystemProvider provider,
        ProjectDescriptor project)
    {
        var results = new List<Outcome<ArtifactProposal>>();
        await foreach (var result in provider.DiscoverArtifactsAsync(project, FileSystem, CancellationToken.None))
            results.Add(result);
        return results;
    }
}
