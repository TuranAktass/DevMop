using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class JvmProviderTests
{
    private const string Pom = """<project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion></project>""";
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public async Task NestedModulesProposeOnlyTheirOwnVerifiedOutputs()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("root/pom.xml", Pom);
        sandbox.WriteFile("root/gradle/settings.gradle.kts", "include(\":sub\")");
        sandbox.WriteFile("root/gradle/sub/build.gradle.kts", "plugins { java }");
        sandbox.WriteFile("root/maven/pom.xml", Pom);
        var mavenMarker = sandbox.WriteFile("root/maven/target/maven-archiver/pom.properties", "artifactId=maven");
        var gradleMarker = sandbox.WriteFile("root/gradle/sub/build/tmp/compileJava/previous-compilation-data.bin", "fixture");
        var cacheMarker = sandbox.WriteFile("root/gradle/.gradle/buildOutputCleanup/cache.properties", "gradle.version=9.0.0");
        sandbox.CreateDirectory("root/target");
        sandbox.CreateDirectory("root/gradle/build");
        var scope = await ScopeAsync(sandbox.Root);
        var discovered = await new ProjectDiscovery(new SafeDirectoryWalker(FileSystem)).DiscoverAsync(scope);
        var registry = ProviderRegistry.Create([new MavenProvider(scope), new GradleProvider(scope)], []).Value!;
        var maven = registry.GetProvider("maven").Value!;
        var gradle = registry.GetProvider("gradle").Value!;

        Assert.Equal(4, discovered.Projects.Length);
        Assert.Empty(await CollectAsync(maven, FromDiscovery("root")));
        var target = Assert.Single(await CollectAsync(maven, FromDiscovery("root/maven"))).Value!;
        Assert.Equal(sandbox.Resolve("root/maven/target"), target.Path);
        Assert.Equal(mavenMarker, target.Evidence.Source);
        var gradleCache = Assert.Single(await CollectAsync(gradle, FromDiscovery("root/gradle"))).Value!;
        Assert.Equal(ArtifactKind.ToolCache, gradleCache.Kind);
        Assert.Equal(cacheMarker, gradleCache.Evidence.Source);
        var build = Assert.Single(await CollectAsync(gradle, FromDiscovery("root/gradle/sub"))).Value!;
        Assert.Equal(sandbox.Resolve("root/gradle/sub/build"), build.Path);
        Assert.Equal(gradleMarker, build.Evidence.Source);

        ProjectDescriptor FromDiscovery(string path)
        {
            var match = Assert.Single(discovered.Projects, project => project.Path == sandbox.Resolve(path));
            return new ProjectDescriptor(match.Id, match.Path);
        }
    }

    [Theory]
    [InlineData("<other/>")]
    [InlineData("<project>")]
    [InlineData("<!DOCTYPE project [<!ENTITY sample 'text'>]><project>&sample;</project>")]
    public async Task InvalidOrUnsafePomReturnsTypedFailure(string content)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pom.xml", content);
        sandbox.WriteFile("target/maven-archiver/pom.properties", "artifactId=sample");
        var provider = new MavenProvider(await ScopeAsync(sandbox.Root));

        Assert.Equal(ApplicationErrorCode.InvalidInput,
            Assert.Single(await CollectAsync(provider, Descriptor(sandbox.Root))).Error?.Code);
    }

    [Fact]
    public async Task GradleMarkersAndOutputsRemainSubjectToScopeAndLinks()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        sandbox.WriteFile("build.gradle", "");
        sandbox.CreateDirectory("build/tmp");
        WindowsJunctionFixture.Create(sandbox, "build/tmp/compileJava", target);
        var excluded = sandbox.WriteFile(".gradle/buildOutputCleanup/cache.properties", "gradle.version=9.0.0");
        var scope = await ScopeAsync(sandbox.Root, new ExclusionRule(Guid.NewGuid(), excluded, ExclusionScope.Scan));

        Assert.Collection(await CollectAsync(new GradleProvider(scope), Descriptor(sandbox.Root)),
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code),
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code));
    }

    [Fact]
    public async Task CancellationStopsFurtherGradleProposals()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("build.gradle", "");
        sandbox.WriteFile("build/reports/problems/problems-report.html", "<html></html>");
        sandbox.WriteFile(".gradle/buildOutputCleanup/cache.properties", "gradle.version=9.0.0");
        var provider = new GradleProvider(await ScopeAsync(sandbox.Root));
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
