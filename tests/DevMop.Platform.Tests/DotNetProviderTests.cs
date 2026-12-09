using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class DotNetProviderTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Theory]
    [InlineData("app.csproj")]
    [InlineData("app.FSPROJ")]
    [InlineData("app.vbproj")]
    public async Task DiscoveredDotNetProjectsOnlyProposeTheirOwnConventionalOutputs(string markerName)
    {
        using var sandbox = new TempSandbox();
        var marker = sandbox.WriteFile($"repo/app/{markerName}", "<Project />");
        var bin = sandbox.CreateDirectory("repo/app/bin");
        var obj = sandbox.CreateDirectory("repo/app/obj");
        var results = sandbox.CreateDirectory("repo/app/TestResults");
        sandbox.CreateDirectory("repo/app/scripts/bin");
        sandbox.CreateDirectory("repo/bin");
        sandbox.CreateDirectory("repo/app-other/bin");
        var scope = await ScopeAsync(sandbox.Root);
        var discovery = await new ProjectDiscovery(new SafeDirectoryWalker(FileSystem)).DiscoverAsync(scope);
        var project = Assert.Single(discovery.Projects);
        Assert.Equal(".NET", Assert.Single(discovery.Technologies).Name);
        var descriptor = new ProjectDescriptor(project.Id, project.Path);
        var registry = ProviderRegistry.Create([new DotNetProvider(scope)], []).Value!;
        var provider = registry.GetProvider("dotnet").Value!;

        var detection = await provider.DetectAsync(descriptor, FileSystem, CancellationToken.None);
        Assert.True(detection.Value!.IsMatch);
        Assert.Equal(marker, detection.Value.Evidence!.Source);
        var proposals = (await CollectAsync(provider, descriptor))
            .Select(result => Assert.IsType<ArtifactProposal>(result.Value)).ToArray();

        Assert.Equal([bin, obj, results], proposals.Select(proposal => proposal.Path));
        Assert.All(proposals, proposal =>
        {
            Assert.Equal(project.Id, proposal.ProjectId);
            Assert.Equal(ArtifactKind.BuildOutput, proposal.Kind);
            Assert.Null(proposal.EstimatedReclaimableBytes);
            Assert.Equal(marker, proposal.Evidence.Source);
            Assert.False(string.IsNullOrWhiteSpace(proposal.Fingerprint.Identity));
        });
        Assert.Equal(Recoverability.Regenerable, proposals[0].Recoverability);
        Assert.Equal(Recoverability.Unknown, proposals[2].Recoverability);
        var recipe = await provider.CreateRestoreRecipeAsync(descriptor, FileSystem, CancellationToken.None);
        Assert.Equal(RecoveryRecipeKind.Manual, recipe.Value!.Kind);
        Assert.True(recipe.Value.IsBestEffort);
    }

    [Fact]
    public async Task NestedProjectAndDirectoryNamedLikeAProjectAreNotEvidence()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("nested/nested.csproj", "<Project />");
        sandbox.CreateDirectory("fake.fsproj");
        sandbox.CreateDirectory("bin");
        var provider = new DotNetProvider(await ScopeAsync(sandbox.Root));
        var project = Descriptor(sandbox.Root);

        var detection = await provider.DetectAsync(project, FileSystem, CancellationToken.None);
        Assert.False(detection.Value!.IsMatch);
        Assert.Empty(await CollectAsync(provider, project));
        Assert.Equal(ApplicationErrorCode.Unsupported,
            (await provider.CreateRestoreRecipeAsync(project, FileSystem, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public async Task ExcludedMarkerCannotConfirmTheProject()
    {
        using var sandbox = new TempSandbox();
        var marker = sandbox.WriteFile("app.csproj", "<Project />");
        sandbox.CreateDirectory("bin");
        var scope = await ScopeAsync(sandbox.Root, Exclude(marker));
        var provider = new DotNetProvider(scope);

        Assert.Empty(await CollectAsync(provider, Descriptor(sandbox.Root)));
    }

    [Fact]
    public async Task ExcludedDescendantBlocksOutputAndMissingOutputsAreSkipped()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("app.csproj", "<Project />");
        var excluded = sandbox.WriteFile("bin/keep.txt", "keep");
        var obj = sandbox.CreateDirectory("obj");
        var provider = new DotNetProvider(await ScopeAsync(sandbox.Root, Exclude(excluded)));

        var results = await CollectAsync(provider, Descriptor(sandbox.Root));

        Assert.Collection(results,
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code),
            result => Assert.Equal(obj, result.Value?.Path));
    }

    [Fact]
    public async Task ExistingProjectOutsideScopeAndMissingProjectReturnTypedFailures()
    {
        using var sandbox = new TempSandbox();
        var allowed = sandbox.CreateDirectory("app");
        sandbox.WriteFile("app-other/app.csproj", "<Project />");
        sandbox.CreateDirectory("app-other/bin");
        var provider = new DotNetProvider(await ScopeAsync(allowed));

        var outside = await CollectAsync(provider, Descriptor(sandbox.Resolve("app-other")));
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, Assert.Single(outside).Error?.Code);
        var missing = await CollectAsync(provider, Descriptor(sandbox.Resolve("app/missing")));
        Assert.Equal(ApplicationErrorCode.MissingPath, Assert.Single(missing).Error?.Code);
    }

    [Fact]
    public async Task JunctionOutputAndProjectAcrossAJunctionAreBlocked()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var source = new TempSandbox();
        using var target = new TempSandbox();
        source.WriteFile("app.csproj", "<Project />");
        target.WriteFile("nested/other.csproj", "<Project />");
        target.CreateDirectory("nested/bin");
        WindowsJunctionFixture.Create(source, "bin", target);
        var provider = new DotNetProvider(await ScopeAsync(source.Root));

        var results = await CollectAsync(provider, Descriptor(source.Root));
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, Assert.Single(results).Error?.Code);
        var linkedProject = await CollectAsync(provider, Descriptor(source.Resolve("bin/nested")));
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, Assert.Single(linkedProject).Error?.Code);
    }

    [Fact]
    public async Task CancellationStopsDetectionAndFurtherProposals()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("app.csproj", "<Project />");
        sandbox.CreateDirectory("bin");
        sandbox.CreateDirectory("obj");
        var provider = new DotNetProvider(await ScopeAsync(sandbox.Root));
        var project = Descriptor(sandbox.Root);
        using var cancellation = new CancellationTokenSource();
        await using var proposals = provider.DiscoverArtifactsAsync(project, FileSystem, cancellation.Token)
            .GetAsyncEnumerator();
        Assert.True(await proposals.MoveNextAsync());
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await proposals.MoveNextAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await provider.DetectAsync(project, FileSystem, cancellation.Token));
    }

    private static ProjectDescriptor Descriptor(string path) => new(Guid.NewGuid(), path);

    private static ExclusionRule Exclude(string path) => new(Guid.NewGuid(), path, ExclusionScope.Scan);

    private static async Task<ScanScope> ScopeAsync(string path, params ExclusionRule[] exclusions)
    {
        var scope = await new ScanRootResolver(FileSystem)
            .ResolveAsync([new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], exclusions, CancellationToken.None);
        Assert.True(scope.IsSuccess);
        return scope.Value!;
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
