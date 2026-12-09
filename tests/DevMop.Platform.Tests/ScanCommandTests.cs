using System.Text.Json;
using DevMop.Cli;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class ScanCommandTests
{
    [Fact]
    public async Task ScanListsAndInspectsTheSameProjectWithoutChangingItsFiles()
    {
        using var sandbox = new TempSandbox();
        var marker = sandbox.WriteFile("repo/app/app.csproj", "<Project />");
        var output = sandbox.WriteFile("repo/app/bin/result.txt", "generated");
        var excluded = sandbox.WriteFile("repo/ignored/package.json", "{}");
        var scan = await InvokeAsync(sandbox.Root, ["scan", "--root", "repo", "--exclude", "repo/ignored", "--json"]);
        using var scanJson = JsonDocument.Parse(scan.Output);
        Assert.Equal(0, scan.ExitCode);
        Assert.Equal("completed", scanJson.RootElement.GetProperty("status").GetString());
        Assert.Single(scanJson.RootElement.GetProperty("discovery").GetProperty("projects").EnumerateArray());
        Assert.Single(scanJson.RootElement.GetProperty("proposals").EnumerateArray());
        Assert.Contains("Finished", scan.Errors);

        var list = await InvokeAsync(sandbox.Root, ["projects", "list", "--root", "repo", "--exclude", "repo/ignored"]);
        using var listJson = JsonDocument.Parse(list.Output);
        Assert.Equal(0, list.ExitCode);
        var id = Assert.Single(listJson.RootElement.GetProperty("projects").EnumerateArray()).GetProperty("id").GetString()!;
        var inspect = await InvokeAsync(sandbox.Root, ["projects", "inspect", id, "--root", "repo"]);
        using var inspectJson = JsonDocument.Parse(inspect.Output);
        Assert.Equal(0, inspect.ExitCode);
        Assert.Equal(id, inspectJson.RootElement.GetProperty("project").GetProperty("id").GetString());
        var proposal = Assert.Single(inspectJson.RootElement.GetProperty("proposals").EnumerateArray());
        Assert.Equal(Path.GetDirectoryName(output), proposal.GetProperty("path").GetString());

        Assert.Equal("<Project />", File.ReadAllText(marker));
        Assert.Equal("generated", File.ReadAllText(output));
        Assert.Equal("{}", File.ReadAllText(excluded));
        Assert.Equal(3, Directory.EnumerateFiles(sandbox.Root, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public async Task InvalidArgumentsAndCancellationReturnJsonWithTheirExitCodes()
    {
        using var sandbox = new TempSandbox();
        var invalid = await InvokeAsync(sandbox.Root, ["scan", "--root"]);
        using var invalidJson = JsonDocument.Parse(invalid.Output);
        Assert.Equal(2, invalid.ExitCode);
        Assert.Equal("invalidInput", invalidJson.RootElement.GetProperty("error").GetString());

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await InvokeAsync(sandbox.Root, ["scan"], cancellation.Token);
        using var cancelledJson = JsonDocument.Parse(cancelled.Output);
        Assert.Equal(130, cancelled.ExitCode);
        Assert.Equal("cancelled", cancelledJson.RootElement.GetProperty("status").GetString());
    }

    private static async Task<(int ExitCode, string Output, string Errors)> InvokeAsync(string cwd, string[] args,
        CancellationToken cancellationToken = default)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exitCode = await new ScanCommand(new WindowsFileSystemReader())
            .RunAsync(args, cwd, output, errors, cancellationToken);
        return (exitCode, output.ToString(), errors.ToString());
    }
}
