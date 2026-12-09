using System.Text.Json;
using DevMop.Application.Analysis;
using DevMop.Application.Discovery;
using DevMop.Cli;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class CleanupCommandTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public async Task PlanAndApplyRequireTheExactReviewedHashAndExplicitApprovalAcrossInstances()
    {
        using var sandbox = new TempSandbox();
        var workspace = sandbox.CreateDirectory("workspace");
        var state = sandbox.CreateDirectory("state");
        sandbox.WriteFile("workspace/app.csproj", "<Project />");
        var selected = sandbox.WriteFile("workspace/bin/generated.txt", "generated");
        var keep = sandbox.WriteFile("workspace/keep.txt", "keep");
        var projectId = await ProjectIdAsync(workspace);

        var planned = await RunAsync(state, workspace, ["cleanup", "plan", "--project", projectId.ToString(),
            "--kind", "build-output", "--action", "permanent"]);
        using var review = JsonDocument.Parse(planned.Json);
        Assert.Equal(0, planned.Code);
        var id = review.RootElement.GetProperty("id").GetString()!;
        var hash = review.RootElement.GetProperty("contentHash").GetString()!;
        Assert.Equal("permanentlyDelete", review.RootElement.GetProperty("action").GetString());
        Assert.True(File.Exists(selected));

        Assert.Equal(2, (await RunAsync(state, workspace, ["cleanup", "apply", id, "--hash", hash])).Code);
        Assert.True(File.Exists(selected));
        var wrongHash = new string(hash[0] == 'A' ? 'B' : 'A', 64);
        Assert.Equal(5, (await RunAsync(state, workspace, ["cleanup", "apply", id, "--hash", wrongHash, "--yes"])).Code);
        Assert.True(File.Exists(selected));

        var applied = await RunAsync(state, workspace, ["cleanup", "apply", id, "--hash", hash, "--yes"]);
        Assert.Equal(0, applied.Code);
        Assert.False(File.Exists(selected));
        Assert.Equal("keep", File.ReadAllText(keep));
        using var result = JsonDocument.Parse(applied.Json);
        Assert.Equal("completed", result.RootElement.GetProperty("operation").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ChangingAReviewedMemberMakesTheReceiptStale()
    {
        using var sandbox = new TempSandbox();
        var workspace = sandbox.CreateDirectory("workspace");
        var state = sandbox.CreateDirectory("state");
        sandbox.WriteFile("workspace/app.csproj", "<Project />");
        var selected = sandbox.WriteFile("workspace/bin/generated.txt", "generated");
        var projectId = await ProjectIdAsync(workspace);
        var planned = await RunAsync(state, workspace, ["cleanup", "plan", "--project", projectId.ToString(),
            "--kind", "build-output", "--action", "permanent"]);
        Assert.Equal(0, planned.Code);
        using var review = JsonDocument.Parse(planned.Json);
        var id = review.RootElement.GetProperty("id").GetString()!;
        var hash = review.RootElement.GetProperty("contentHash").GetString()!;
        File.AppendAllText(selected, " changed");

        var result = await RunAsync(state, workspace, ["cleanup", "apply", id, "--hash", hash, "--yes"]);

        Assert.Equal(5, result.Code);
        Assert.Equal("generated changed", File.ReadAllText(selected));
    }

    [Fact]
    public async Task GlobalCacheCleanupRequiresSeparatePlanAndCurrentCacheScope()
    {
        using var sandbox = new TempSandbox();
        var root = sandbox.CreateDirectory("cache");
        var elsewhere = sandbox.CreateDirectory("other-cache");
        var state = sandbox.CreateDirectory("state");
        var selected = sandbox.WriteFile("cache/generated.dat", "cache data");
        var keep = sandbox.WriteFile("cache/keep.dat", "keep");
        var config = new GlobalCacheEnvironment(sandbox.Root, sandbox.Root, sandbox.Root,
            new Dictionary<string, string> { ["nuget.http"] = root }, new Dictionary<string, string>());
        var command = new CleanupCommand(FileSystem, state, config);
        using var output = new StringWriter();
        var planned = await command.RunAsync(["cleanup", "plan-cache", "--cache", "NuGetHttp", "--root", root,
            "--child", selected, "--action", "permanent"], sandbox.Root, output);
        Assert.True(planned == 0, output.ToString());
        using var review = JsonDocument.Parse(output.ToString());
        var id = review.RootElement.GetProperty("id").GetString()!;
        var hash = review.RootElement.GetProperty("contentHash").GetString()!;
        Assert.Equal(2, await command.RunAsync(["cleanup", "apply", id, "--hash", hash], sandbox.Root, TextWriter.Null));
        var changed = new CleanupCommand(FileSystem, state,
            config with { Overrides = new Dictionary<string, string> { ["nuget.http"] = elsewhere } });
        var apply = new[] { "cleanup", "apply", id, "--hash", hash, "--yes" };
        Assert.Equal(4, await changed.RunAsync(apply, sandbox.Root, TextWriter.Null));
        Assert.Equal("cache data", File.ReadAllText(selected));
        Assert.Equal(0, await command.RunAsync(apply, sandbox.Root, TextWriter.Null));
        Assert.False(File.Exists(selected));
        Assert.Equal("keep", File.ReadAllText(keep));
    }

    private static async Task<Guid> ProjectIdAsync(string path)
    {
        var scope = await new ScanRootResolver(FileSystem)
            .ResolveAsync([new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        var found = await new ProjectDiscovery(new SafeDirectoryWalker(FileSystem)).DiscoverAsync(scope.Value!);
        return Assert.Single(found.Projects).Id;
    }

    private static async Task<(int Code, string Json)> RunAsync(string state, string workspace, string[] args)
    {
        using var output = new StringWriter();
        var code = await new CleanupCommand(FileSystem, state).RunAsync(args, workspace, output);
        return (code, output.ToString());
    }
}
