using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class FlutterProviderTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Theory]
    [InlineData("name: app\ndependencies:\n  flutter:\n    sdk: flutter\n")]
    [InlineData("name: app\ndependencies: {flutter: {sdk: 'flutter'}}\n")]
    [InlineData("name: app\ndev_dependencies:\n  flutter_test:\n    sdk: flutter\n")]
    public async Task SdkDependencyConfirmsOnlyTheProjectsOwnOutputs(string pubspec)
    {
        using var sandbox = new TempSandbox();
        var marker = sandbox.WriteFile("app/pubspec.yaml", pubspec);
        var build = sandbox.CreateDirectory("app/build");
        var tools = sandbox.CreateDirectory("app/.dart_tool");
        sandbox.CreateDirectory("build");
        var scope = await ScopeAsync(sandbox.Root);
        var provider = ProviderRegistry.Create([new FlutterProvider(scope)], []).Value!.GetProvider("flutter").Value!;
        var project = Descriptor(sandbox.Resolve("app"));
        var results = await CollectAsync(provider, project);

        Assert.Collection(results,
            result =>
            {
                Assert.Equal(build, result.Value!.Path);
                Assert.Equal(ArtifactKind.BuildOutput, result.Value.Kind);
                Assert.Equal(marker, result.Value.Evidence.Source);
            },
            result =>
            {
                Assert.Equal(tools, result.Value!.Path);
                Assert.Equal(ArtifactKind.ToolCache, result.Value.Kind);
            });
    }

    [Theory]
    [InlineData("name: dart_project\nenvironment:\n  sdk: ^3.0.0\n")]
    [InlineData("name: dart_project\ndependencies:\n  flutter: ^1.0.0\n")]
    [InlineData("name: dart_project\ndescription: |\n  dependencies:\n    flutter:\n      sdk: flutter\n")]
    public async Task PlainDartDoesNotProduceFlutterProposals(string pubspec)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pubspec.yaml", pubspec);
        sandbox.CreateDirectory("build");
        sandbox.CreateDirectory(".dart_tool");
        var scope = await ScopeAsync(sandbox.Root);
        var discovery = await new ProjectDiscovery(new SafeDirectoryWalker(FileSystem)).DiscoverAsync(scope);
        Assert.Equal("Dart", Assert.Single(discovery.Technologies).Name);

        Assert.Empty(await CollectAsync(new FlutterProvider(scope), Descriptor(sandbox.Root)));
    }

    [Theory]
    [InlineData("dependencies: [")]
    [InlineData("dependencies: &deps { flutter: {sdk: flutter} }\nextra: *deps")]
    [InlineData("dependencies: { flutter: {sdk: flutter} }\n---\ndependencies: {}")]
    public async Task InvalidOrUnsupportedYamlReturnsTypedFailure(string pubspec)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pubspec.yaml", pubspec);
        var provider = new FlutterProvider(await ScopeAsync(sandbox.Root));

        Assert.Equal(ApplicationErrorCode.InvalidInput,
            Assert.Single(await CollectAsync(provider, Descriptor(sandbox.Root))).Error?.Code);
    }

    [Fact]
    public async Task JunctionAndExcludedOutputDoNotProduceProposals()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        sandbox.WriteFile("pubspec.yaml", "dependencies: {flutter: {sdk: flutter}}");
        var excluded = sandbox.WriteFile(".dart_tool/keep.txt", "keep");
        WindowsJunctionFixture.Create(sandbox, "build", target);
        var scope = await ScopeAsync(sandbox.Root, new ExclusionRule(Guid.NewGuid(), excluded, ExclusionScope.Scan));
        var provider = new FlutterProvider(scope);

        Assert.Collection(await CollectAsync(provider, Descriptor(sandbox.Root)),
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code),
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code));
    }

    [Fact]
    public async Task CancellationStopsFurtherProposals()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pubspec.yaml", "dependencies: {flutter: {sdk: flutter}}");
        sandbox.CreateDirectory("build");
        sandbox.CreateDirectory(".dart_tool");
        var provider = new FlutterProvider(await ScopeAsync(sandbox.Root));
        var project = Descriptor(sandbox.Root);
        using var cancellation = new CancellationTokenSource();
        await using var results = provider.DiscoverArtifactsAsync(project, FileSystem, cancellation.Token).GetAsyncEnumerator();
        Assert.True(await results.MoveNextAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await results.MoveNextAsync());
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
