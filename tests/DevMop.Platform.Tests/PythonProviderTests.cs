using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class PythonProviderTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Theory]
    [InlineData("pyproject.toml")]
    [InlineData("requirements.txt")]
    [InlineData("Pipfile")]
    public async Task PythonProjectMarkersReachTheProviderThroughDiscovery(string marker)
    {
        using var sandbox = new TempSandbox();
        var markerPath = sandbox.WriteFile($"app/{marker}", "");
        var scope = await ScopeAsync(sandbox.Root);
        var discovered = await new ProjectDiscovery(new SafeDirectoryWalker(FileSystem)).DiscoverAsync(scope);
        var project = Assert.Single(discovered.Projects);
        Assert.Equal("Python", Assert.Single(discovered.Technologies).Name);
        var registry = ProviderRegistry.Create([new PythonProvider(scope)], []).Value!;
        var provider = registry.GetProvider("python").Value!;
        var descriptor = new ProjectDescriptor(project.Id, project.Path);

        var detection = await provider.DetectAsync(descriptor, FileSystem, CancellationToken.None);
        Assert.True(detection.Value!.IsMatch);
        Assert.Equal(markerPath, detection.Value.Evidence!.Source);
        var recipe = await provider.CreateRestoreRecipeAsync(descriptor, FileSystem, CancellationToken.None);
        Assert.Equal(RecoveryRecipeKind.Manual, recipe.Value!.Kind);
        Assert.True(recipe.Value.IsBestEffort);
    }

    [Fact]
    public async Task VerifiedEnvironmentAndConventionalCachesAreProposed()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pyproject.toml", "");
        var metadata = CreateEnvironment(sandbox, ".venv", EnvironmentConfiguration(sandbox));
        foreach (var name in new[] { "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache" })
            sandbox.CreateDirectory(name);
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root));
        var project = Descriptor(sandbox.Root);

        var results = await CollectAsync(provider, project);
        var proposals = results.Select(result => Assert.IsType<ArtifactProposal>(result.Value)).ToArray();

        var environment = Assert.Single(proposals, proposal => proposal.Kind == ArtifactKind.DependencyCache);
        Assert.Equal(sandbox.Resolve(".venv"), environment.Path);
        Assert.Equal(metadata, environment.Evidence.Source);
        Assert.Equal(Recoverability.Unknown, environment.Recoverability);
        var caches = proposals.Where(proposal => proposal.Kind == ArtifactKind.ToolCache).ToArray();
        Assert.Equal(new[] { "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache" },
            caches.Select(proposal => Path.GetFileName(proposal.Path)));
        Assert.All(caches, proposal => Assert.Equal(Recoverability.Regenerable, proposal.Recoverability));
        Assert.All(proposals, proposal =>
        {
            Assert.Equal(project.Id, proposal.ProjectId);
            Assert.Null(proposal.EstimatedReclaimableBytes);
            Assert.False(string.IsNullOrWhiteSpace(proposal.Fingerprint.Identity));
        });
    }

    [Fact]
    public async Task DirectoryNameOrMetadataAloneDoesNotVerifyAnEnvironment()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("requirements.txt", "");
        sandbox.WriteFile("venv/user-notes.txt", "keep");
        sandbox.WriteFile(".venv/pyvenv.cfg", EnvironmentConfiguration(sandbox));
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root));

        Assert.Empty(await CollectAsync(provider, Descriptor(sandbox.Root)));
    }

    [Theory]
    [InlineData("home = ../unverified\ninclude-system-site-packages = false")]
    [InlineData("include-system-site-packages = false")]
    [InlineData("home = C:/Python\ninclude-system-site-packages = perhaps")]
    [InlineData("home = C:/Python\nhome = C:/Other\ninclude-system-site-packages = false")]
    public async Task MalformedEnvironmentConfigurationReturnsATypedFailure(string config)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pyproject.toml", "");
        CreateEnvironment(sandbox, "venv", config);
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root));

        var results = await CollectAsync(provider, Descriptor(sandbox.Root));

        Assert.Equal(ApplicationErrorCode.InvalidInput, Assert.Single(results).Error?.Code);
    }

    [Fact]
    public async Task OversizeMetadataDoesNotPreventReportingIndependentCaches()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pyproject.toml", "");
        CreateEnvironment(sandbox, "venv", EnvironmentConfiguration(sandbox) + new string('x', 20 * 1024));
        var cache = sandbox.CreateDirectory(".pytest_cache");
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root));

        Assert.Collection(await CollectAsync(provider, Descriptor(sandbox.Root)),
            result => Assert.Equal(ApplicationErrorCode.InvalidInput, result.Error?.Code),
            result => Assert.Equal(cache, result.Value?.Path));
    }

    [Fact]
    public async Task NoOutputsAreProposedWithoutAVisibleProjectMarker()
    {
        using var sandbox = new TempSandbox();
        var marker = sandbox.WriteFile("pyproject.toml", "");
        sandbox.WriteFile("nested/requirements.txt", "");
        sandbox.CreateDirectory("__pycache__");
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root, Exclude(marker)));

        var results = await CollectAsync(provider, Descriptor(sandbox.Root));

        Assert.Equal(ApplicationErrorCode.SafetyBlocked, Assert.Single(results).Error?.Code);
    }

    [Fact]
    public async Task ExcludedDescendantAndJunctionBlockTheirDirectories()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        sandbox.WriteFile("pyproject.toml", "");
        var excluded = sandbox.WriteFile(".pytest_cache/keep.txt", "keep");
        CreateEnvironment(target, "environment", EnvironmentConfiguration(target));
        WindowsJunctionFixture.Create(sandbox, "venv", target);
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root, Exclude(excluded)));

        Assert.Collection(await CollectAsync(provider, Descriptor(sandbox.Root)),
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code),
            result => Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code));
    }

    [Fact]
    public async Task CancellationStopsDetectionAndFurtherProposals()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("pyproject.toml", "");
        sandbox.CreateDirectory("__pycache__");
        sandbox.CreateDirectory(".pytest_cache");
        var project = Descriptor(sandbox.Root);
        var provider = new PythonProvider(await ScopeAsync(sandbox.Root));
        using var cancellation = new CancellationTokenSource();
        await using var proposals = provider.DiscoverArtifactsAsync(project, FileSystem, cancellation.Token)
            .GetAsyncEnumerator();
        Assert.True(await proposals.MoveNextAsync());
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await proposals.MoveNextAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await provider.DetectAsync(project, FileSystem, cancellation.Token));
    }

    private static string EnvironmentConfiguration(TempSandbox sandbox) =>
        $"home = {sandbox.Resolve("unused-python")}\ninclude-system-site-packages = false\nversion = 3.14.0\n";

    private static string CreateEnvironment(TempSandbox sandbox, string name, string config)
    {
        var metadata = sandbox.WriteFile($"{name}/pyvenv.cfg", config);
        sandbox.WriteFile($"{name}/Scripts/python.exe", "fixture launcher");
        sandbox.CreateDirectory($"{name}/Lib/site-packages");
        return metadata;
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
