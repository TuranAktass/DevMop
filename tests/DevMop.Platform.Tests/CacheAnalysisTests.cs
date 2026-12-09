using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Cli;
using DevMop.Domain;
using DevMop.Infrastructure.Processes;
using DevMop.Platform.Windows;
using DevMop.Providers.GlobalCaches;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class CacheAnalysisTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public async Task CustomToolPathsAndMavenSettingsAreResolvedWithoutExposingConfiguration()
    {
        using var sandbox = new TempSandbox();
        var nuget = sandbox.CreateDirectory("custom/nuget");
        var nugetHttp = sandbox.CreateDirectory("custom/nuget-http");
        var pip = sandbox.CreateDirectory("custom/pip");
        var npm = sandbox.CreateDirectory("custom/npm");
        var pnpm = sandbox.CreateDirectory("custom/pnpm");
        var maven = sandbox.CreateDirectory("home/maven-repository");
        sandbox.WriteFile("home/.m2/settings.xml", """
            <settings><localRepository>${user.home}/maven-repository</localRepository>
            <servers><server><password>fixture-password</password></server></servers></settings>
            """);
        var gradleHome = sandbox.CreateDirectory("custom/gradle");
        var gradle = sandbox.CreateDirectory("custom/gradle/caches");
        sandbox.WriteFile("custom/gradle/gradle.properties", "credential=fixture-password");
        sandbox.WriteFile("custom/gradle/wrapper/wrapper.properties", "fixture");
        var pub = sandbox.CreateDirectory("custom/pub");
        var hf = sandbox.CreateDirectory("custom/hf");
        var torchHome = sandbox.CreateDirectory("custom/torch");
        var torch = sandbox.CreateDirectory("custom/torch/hub");
        var environment = EnvironmentFor(sandbox, new Dictionary<string, string>
        {
            ["NUGET_PACKAGES"] = nuget, ["PIP_CACHE_DIR"] = pip, ["npm_config_cache"] = npm,
            ["npm_config_store_dir"] = pnpm, ["GRADLE_USER_HOME"] = gradleHome,
            ["PUB_CACHE"] = pub, ["HF_HUB_CACHE"] = hf, ["TORCH_HOME"] = torchHome
        });
        var probes = new FixtureProbes($"http-cache: {nugetHttp}");

        var result = await new GlobalCacheDiscovery(FileSystem).DiscoverAsync(GlobalCacheCatalog.Create(probes), environment);
        var byKind = result.Locations.ToDictionary(location => location.Kind);
        Assert.Empty(result.Warnings);
        Assert.Equal(nuget, byKind[GlobalCacheKind.NuGetPackages].Path);
        Assert.Equal(nugetHttp, byKind[GlobalCacheKind.NuGetHttp].Path);
        Assert.Equal(CacheLocationSource.Tool, byKind[GlobalCacheKind.NuGetHttp].Source);
        Assert.Equal(pip, byKind[GlobalCacheKind.Pip].Path);
        Assert.Equal(npm, byKind[GlobalCacheKind.Npm].Path);
        Assert.Equal(pnpm, byKind[GlobalCacheKind.Pnpm].Path);
        Assert.Equal(maven, byKind[GlobalCacheKind.Maven].Path);
        Assert.Equal(gradle, byKind[GlobalCacheKind.Gradle].Path);
        Assert.Equal(pub, byKind[GlobalCacheKind.Pub].Path);
        Assert.Equal(hf, byKind[GlobalCacheKind.HuggingFace].Path);
        Assert.Equal(torch, byKind[GlobalCacheKind.PyTorch].Path);
        Assert.All(new[] { GlobalCacheKind.Pnpm, GlobalCacheKind.HuggingFace, GlobalCacheKind.PyTorch }, kind =>
            Assert.Equal(CacheCleanupScope.ReportOnly, byKind[kind].CleanupScope));
        Assert.DoesNotContain("fixture-password", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task PipVirtualEnvironmentAndUnreviewedScopesProduceNoCleanupProposal()
    {
        using var sandbox = new TempSandbox();
        var venv = sandbox.CreateDirectory("venv");
        sandbox.WriteFile("venv/pyvenv.cfg", "home = fixture");
        var environment = EnvironmentFor(sandbox, new Dictionary<string, string> { ["PIP_CACHE_DIR"] = venv });
        var found = await new GlobalCacheDiscovery(FileSystem).DiscoverAsync([new PipCacheProvider()], environment);
        Assert.Empty(found.Locations);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, Assert.Single(found.Warnings).Code);

        var child = sandbox.WriteFile("cache/wheels/cache.bin", "generated");
        var root = sandbox.Resolve("cache");
        var analyzer = new GlobalCacheAnalyzer(FileSystem);
        var location = new GlobalCacheLocation(GlobalCacheKind.Pip, root, CacheLocationSource.ExplicitConfiguration,
            CacheCleanupScope.SelectedChildren, false);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, (await analyzer.ProposeAsync(location, sandbox.Root, child)).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, (await analyzer.ProposeAsync(location, root, root)).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            (await analyzer.ProposeAsync(location with { MayShareFiles = true }, root, child)).Error?.Code);
        Assert.Equal(child, (await analyzer.ProposeAsync(location, root, child)).Value?.Path);
        Assert.True(File.Exists(child));
    }

    [Fact]
    public async Task PathsSharedByTwoModelCachesAreOnlyCountedOnce()
    {
        using var sandbox = new TempSandbox();
        var repeated = sandbox.WriteFile("shared/hub/blobs/cached", "same");
        var alias = sandbox.Resolve("shared/hub/blobs/cached-link");
        Assert.True(CreateHardLinkW(alias, repeated, IntPtr.Zero));
        var hub = sandbox.Resolve("shared/hub");
        var environment = EnvironmentFor(sandbox, new Dictionary<string, string>
        {
            ["HF_HUB_CACHE"] = hub, ["TORCH_HOME"] = sandbox.Resolve("shared")
        });
        var found = await new GlobalCacheDiscovery(FileSystem).DiscoverAsync([new ModelCacheProvider()], environment);
        var location = Assert.Single(found.Locations);
        var summary = (await new GlobalCacheAnalyzer(FileSystem).AnalyzeAsync(location)).Value!.Storage;
        Assert.Equal(2, summary.FileEntries);
        Assert.Equal(1, summary.UniqueFileIdentities);
        Assert.Equal(4, summary.UniqueLogicalBytes);
        Assert.True(location.MayShareFiles);
    }

    [Fact]
    public async Task CliListsCachesAndReportsOnlyNonCacheLargeFiles()
    {
        using var sandbox = new TempSandbox();
        var cached = sandbox.WriteFile("repo/pip/wheels/cached.bin", "cache content");
        var database = sandbox.WriteFile("repo/db.sqlite", "database content");
        var unknown = sandbox.WriteFile("repo/random.unknown", "unknown content");
        sandbox.WriteFile("repo/small.txt", "small");
        var env = EnvironmentFor(sandbox, new Dictionary<string, string> { ["PIP_CACHE_DIR"] = sandbox.Resolve("repo/pip") });
        var cli = new CacheAnalysisCommand(FileSystem, env);
        using var caches = new StringWriter();
        Assert.Equal(0, await cli.RunAsync(["caches", "list"], sandbox.Root, caches));
        using var cacheJson = JsonDocument.Parse(caches.ToString());
        Assert.Equal("pip", Assert.Single(cacheJson.RootElement.GetProperty("locations").EnumerateArray()).GetProperty("kind").GetString());

        using var large = new StringWriter();
        Assert.Equal(0, await cli.RunAsync(["large-files", "list", "--root", "repo", "--min-size", "10B"], sandbox.Root, large));
        using var largeJson = JsonDocument.Parse(large.ToString());
        var items = largeJson.RootElement.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("path").GetString()!);
        Assert.Equal("database", items[database].GetProperty("category").GetString());
        Assert.Equal("unknown", items[unknown].GetProperty("category").GetString());
        Assert.DoesNotContain(cached, items.Keys);
        Assert.All(items.Values, item => Assert.Equal("reportOnly", item.GetProperty("disposition").GetString()));
        Assert.True(File.Exists(cached));
    }

    [Fact]
    public async Task LargeFileCancellationIsObservableBetweenResults()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("one.bin", "first");
        sandbox.WriteFile("two.bin", "second");
        var scope = await new ScanRootResolver(FileSystem)
            .ResolveAsync([new ScanRoot(Guid.NewGuid(), sandbox.Root, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        await using var result = new LargeFileAnalyzer(FileSystem).ScanAsync(scope.Value!, [], 1, cancellation.Token)
            .GetAsyncEnumerator();
        Assert.True(await result.MoveNextAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await result.MoveNextAsync());
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task ToolRunnerSendsOnlyFixedArgumentsAndEnforcesTimeout()
    {
        using var sandbox = new TempSandbox();
        var root = sandbox.CreateDirectory("installed");
        var cwd = sandbox.CreateDirectory("data");
        var probe = CopyProbe(sandbox);
        var runner = new AllowlistedToolProbeRunner(new Dictionary<ToolProbe, TrustedToolInstallation>
        {
            [ToolProbe.NuGetLocations] = new(root, probe),
            [ToolProbe.PipCacheDirectory] = new(root, probe + " & injected.exe")
        }, FileSystem, cwd, TimeSpan.FromSeconds(3));
        var success = await runner.RunAsync(ToolProbe.NuGetLocations);
        Assert.True(success.IsSuccess, success.Error?.Code.ToString());
        Assert.Equal("probe arguments matched", success.Value!.Text.Trim());
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, (await runner.RunAsync(ToolProbe.PipCacheDirectory)).Error?.Code);

        sandbox.WriteFile("data/stall-probe");
        Assert.Equal(ApplicationErrorCode.Unavailable, (await runner.RunAsync(ToolProbe.NuGetLocations)).Error?.Code);
        var probeId = int.Parse(File.ReadAllText(sandbox.Resolve("data/probe.pid")), CultureInfo.InvariantCulture);
        using var stoppedProbe = LookupProcess(probeId);
        Assert.True(stoppedProbe is null || stoppedProbe.HasExited);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await runner.RunAsync(ToolProbe.NuGetLocations, cancellation.Token));
    }

    private static Process? LookupProcess(int id)
    {
        try { return Process.GetProcessById(id); }
        catch (ArgumentException) { return null; }
    }

    private static string CopyProbe(TempSandbox sandbox)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(output.FullName, "DevMop.sln")))
            output = output.Parent ?? throw new InvalidOperationException("Solution root not found.");
        var framework = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = framework.Parent!.Name;
        var build = Path.Combine(output.FullName, "tests", "DevMop.LockProbe", "bin", configuration, framework.Name);
        foreach (var file in new[] { "DevMop.LockProbe.dll", "DevMop.LockProbe.runtimeconfig.json",
            "DevMop.LockProbe.deps.json", "DevMop.Application.dll", "DevMop.Platform.dll", "DevMop.Domain.dll" })
            File.Copy(Path.Combine(build, file), sandbox.Resolve($"installed/{file}"));
        var executable = sandbox.Resolve("installed/dotnet.exe");
        File.Copy(Path.Combine(build, "DevMop.LockProbe.exe"), executable);
        return executable;
    }

    private static GlobalCacheEnvironment EnvironmentFor(TempSandbox sandbox, Dictionary<string, string> variables) =>
        new(sandbox.CreateDirectory("home"), sandbox.CreateDirectory("local"), sandbox.CreateDirectory("temp"),
            new Dictionary<string, string>(), variables);

    private sealed class FixtureProbes(string output) : IToolProbeRunner
    {
        public ValueTask<Outcome<ToolProbeOutput>> RunAsync(ToolProbe probe, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Outcome<ToolProbeOutput>.Success(new ToolProbeOutput(output)));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newPath, string existingPath, IntPtr securityAttributes);
}
