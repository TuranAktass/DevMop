using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class ProviderRegistryTests
{
    private static readonly IEcosystemProvider Provider = new TestProvider("example");
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public void ProviderLookupIsCaseInsensitiveAndRegistryOwnsItsSnapshot()
    {
        var providers = new List<IEcosystemProvider> { Provider };
        var registry = ProviderRegistry.Create(providers, []).Value!;
        providers.Clear();

        Assert.Same(Provider, Assert.Single(registry.Providers));
        Assert.Same(Provider, registry.GetProvider("EXAMPLE").Value);
        Assert.Equal(ApplicationErrorCode.Unavailable, registry.GetProvider("unknown").Error?.Code);
    }

    [Fact]
    public void DuplicateProviderAndRuleIdsAreRejected()
    {
        Assert.Equal(ApplicationErrorCode.Conflict,
            ProviderRegistry.Create([Provider, new TestProvider("EXAMPLE")], []).Error?.Code);
        var rule = Rule("bin");
        Assert.Equal(ApplicationErrorCode.Conflict,
            ProviderRegistry.Create([Provider], [rule, rule with { Id = "OUTPUT", ProviderId = "EXAMPLE" }])
                .Error?.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("../project-other/bin")]
    [InlineData("bin/../obj")]
    [InlineData("bin//obj")]
    [InlineData("bin.")]
    [InlineData("/bin")]
    [InlineData(@"\bin")]
    [InlineData(@"\\server\share\bin")]
    [InlineData(@"C:\bin")]
    [InlineData("C:bin")]
    [InlineData("bin:stream")]
    [InlineData("bin/*")]
    [InlineData("NUL.txt")]
    [InlineData("BIN~1")]
    [InlineData(".GiT/objects")]
    public void MalformedOrEscapingRulesAreRejected(string path)
    {
        Assert.Equal(ApplicationErrorCode.InvalidInput,
            ProviderRegistry.Create([Provider], [Rule(path)]).Error?.Code);
    }

    [Fact]
    public void RuleMustBelongToARegisteredProviderAndDeclareAValidEntryKind()
    {
        var rule = Rule("bin");
        Assert.Equal(ApplicationErrorCode.InvalidInput,
            ProviderRegistry.Create([], [rule]).Error?.Code);
        Assert.Equal(ApplicationErrorCode.InvalidInput,
            ProviderRegistry.Create([Provider], [rule with { Kind = (FileSystemEntryKind)99 }]).Error?.Code);
    }

    [Fact]
    public async Task RelativePathResolvesToAnExistingEntryUnderTheProject()
    {
        using var sandbox = new TempSandbox();
        var bin = sandbox.CreateDirectory("project/generated/bin");
        var scope = await ResolveScopeAsync(sandbox.CreateDirectory("project"));
        var project = new ProjectDescriptor(Guid.NewGuid(), Path.Combine(sandbox.Root, "project"));
        var registry = Registry(@"generated\bin");

        var result = await registry.ResolveRuleAsync("EXAMPLE", "OUTPUT", project, scope, FileSystem);

        Assert.True(result.IsSuccess);
        Assert.Equal(bin, result.Value!.Path);
        Assert.NotNull(result.Value.Fingerprint);
        Assert.Equal(ApplicationErrorCode.Unavailable,
            (await registry.ResolveRuleAsync("example", "missing", project, scope, FileSystem)).Error?.Code);
    }

    [Fact]
    public async Task ScanExclusionsBlockPathsInBothDirections()
    {
        using var sandbox = new TempSandbox();
        var excluded = sandbox.CreateDirectory("project/generated/bin");
        var scope = await ResolveScopeAsync(sandbox.Root,
            new ExclusionRule(Guid.NewGuid(), excluded, ExclusionScope.Scan));
        var project = new ProjectDescriptor(Guid.NewGuid(), sandbox.Resolve("project"));
        foreach (var path in new[] { "generated", "generated/bin", "generated/bin/missing" })
        {
            var result = await Registry(path).ResolveRuleAsync("example", "output", project, scope, FileSystem);
            Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code);
        }
    }

    [Fact]
    public async Task SimilarPrefixDoesNotPutAProjectInsideTheScanScope()
    {
        using var sandbox = new TempSandbox();
        var scope = await ResolveScopeAsync(sandbox.CreateDirectory("project"));
        sandbox.CreateDirectory("project-other/bin");
        var outside = new ProjectDescriptor(Guid.NewGuid(), sandbox.Resolve("project-other"));

        var result = await Registry("bin").ResolveRuleAsync("example", "output", outside, scope, FileSystem);

        Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code);
    }

    [Fact]
    public async Task MissingPathAndWrongEntryKindReturnTypedFailures()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("obj", "file");
        var scope = await ResolveScopeAsync(sandbox.Root);
        var project = new ProjectDescriptor(Guid.NewGuid(), sandbox.Root);

        Assert.Equal(ApplicationErrorCode.MissingPath,
            (await Registry("bin").ResolveRuleAsync("example", "output", project, scope, FileSystem)).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            (await Registry("obj").ResolveRuleAsync("example", "output", project, scope, FileSystem)).Error?.Code);
    }

    [Fact]
    public async Task JunctionIsBlockedAsTargetAndAsAncestor()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var source = new TempSandbox();
        using var target = new TempSandbox();
        target.CreateDirectory("bin");
        WindowsJunctionFixture.Create(source, "link", target);
        var scope = await ResolveScopeAsync(source.Root);
        var project = new ProjectDescriptor(Guid.NewGuid(), source.Root);

        foreach (var path in new[] { "link", "link/bin" })
        {
            var result = await Registry(path).ResolveRuleAsync("example", "output", project, scope, FileSystem);
            Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code);
        }
    }

    [Fact]
    public async Task RegistrationAndResolutionHonorCancellation()
    {
        using var sandbox = new TempSandbox();
        var scope = await ResolveScopeAsync(sandbox.Root);
        var registry = Registry("bin");
        var project = new ProjectDescriptor(Guid.NewGuid(), sandbox.Root);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ProviderRegistry.Create([], [], cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await registry.ResolveRuleAsync("example", "output", project, scope, FileSystem, cancellation.Token));
    }

    private static ProviderPathRule Rule(string path) =>
        new(Provider.Id, "output", path, FileSystemEntryKind.Directory);

    private static ProviderRegistry Registry(string path) => ProviderRegistry.Create([Provider], [Rule(path)]).Value!;

    private static async ValueTask<ScanScope> ResolveScopeAsync(string path, params ExclusionRule[] exclusions)
    {
        var result = await new ScanRootResolver(FileSystem)
            .ResolveAsync([new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], exclusions, CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private sealed class TestProvider(string id) : IEcosystemProvider
    {
        public string Id { get; } = id;

        public ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project, IReadOnlyFileSystem fileSystem,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<Outcome<ArtifactProposal>> DiscoverArtifactsAsync(ProjectDescriptor project,
            IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
            IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
