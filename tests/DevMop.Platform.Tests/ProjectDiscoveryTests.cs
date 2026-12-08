using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class ProjectDiscoveryTests
{
    [Fact]
    public async Task MixedWorkspaceAndNestedProjectsExcludeDependencies()
    {
        using var sandbox = new TempSandbox();
        sandbox.CreateDirectory("repo/.git");
        sandbox.WriteFile("repo/app/package.json", "{}");
        sandbox.WriteFile("repo/api/api.csproj", "<Project />");
        sandbox.WriteFile("repo/api/pyproject.toml", "[project]");
        sandbox.WriteFile("repo/app/node_modules/library/package.json", "{}");
        sandbox.WriteFile("repo/api/obj/generated.csproj", "<Project />");
        sandbox.WriteFile("repo/nested/.git", "gitdir: ../.git/modules/nested");
        sandbox.WriteFile("repo/nested/mobile/pubspec.yaml", "name: mobile");

        var result = await DiscoverAsync(sandbox.Root);
        Assert.Equal(2, result.Workspaces.Length);
        Assert.Equal(3, result.Projects.Length);
        Assert.Equal(4, result.Technologies.Length);
        var app = Assert.Single(result.Projects, project => project.Path.EndsWith("app"));
        var mobile = Assert.Single(result.Projects, project => project.Path.EndsWith("mobile"));
        var nestedWorkspace = Assert.Single(result.Workspaces,
            workspace => workspace.Path.EndsWith("nested"));
        Assert.Equal(nestedWorkspace.Id, mobile.WorkspaceId);
        Assert.Contains(result.Technologies, technology =>
            technology.ProjectId == app.Id && technology.Name == "Node");
        Assert.DoesNotContain(result.Projects, project =>
            project.Path.Contains("node_modules", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task RootWithoutGitUsesRootAsWorkspace()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("plain/pom.xml", "<project />");
        var result = await DiscoverAsync(sandbox.Root);
        var workspace = Assert.Single(result.Workspaces);
        Assert.Equal(sandbox.Root, workspace.Path);
        Assert.Equal(workspace.Id, Assert.Single(result.Projects).WorkspaceId);
    }

    [Fact]
    public async Task MissingRootIsReportedAsPartialWarning()
    {
        using var sandbox = new TempSandbox();
        var reader = new WindowsFileSystemReader();
        var scope = await new ScanRootResolver(reader).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), sandbox.Root, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        Assert.True(scope.IsSuccess);
        Directory.Delete(sandbox.Root);
        var result = await new ProjectDiscovery(new SafeDirectoryWalker(reader))
            .DiscoverAsync(scope.Value!);
        Assert.NotEmpty(result.Warnings);
        Assert.Empty(result.Projects);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        using var sandbox = new TempSandbox();
        var reader = new WindowsFileSystemReader();
        var scope = await new ScanRootResolver(reader).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), sandbox.Root, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new ProjectDiscovery(new SafeDirectoryWalker(reader))
                .DiscoverAsync(scope.Value!, cancellation.Token));
    }

    private static async Task<DiscoveryResult> DiscoverAsync(string path)
    {
        var reader = new WindowsFileSystemReader();
        var scope = await new ScanRootResolver(reader).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        Assert.True(scope.IsSuccess);
        return await new ProjectDiscovery(new SafeDirectoryWalker(reader)).DiscoverAsync(scope.Value!);
    }
}
