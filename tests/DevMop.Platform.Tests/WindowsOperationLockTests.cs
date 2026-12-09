using System.Diagnostics;
using DevMop.Application.Contracts;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class WindowsOperationLockTests
{
    [Fact]
    public async Task ASecondProcessCannotEnterUntilTheFirstReleasesItsLease()
    {
        using var sandbox = new TempSandbox();
        var mutationLock = new WindowsOperationLock(sandbox.Root);
        var result = await mutationLock.AcquireAsync();
        Assert.True(result.IsSuccess, result.Error?.Code.ToString());
        await using (result.Value!)
        {
            Assert.Equal(6, await RunProbeAsync(sandbox.Root));
            Assert.Equal(ApplicationErrorCode.Conflict, (await mutationLock.AcquireAsync()).Error?.Code);
        }
        Assert.Equal(0, await RunProbeAsync(sandbox.Root));
    }

    [Fact]
    public async Task TheLockRejectsAJunctionDirectoryAndCancellation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        var link = WindowsJunctionFixture.Create(sandbox, "redirect", target);
        var mutationLock = new WindowsOperationLock(link);

        Assert.Equal(ApplicationErrorCode.SafetyBlocked, (await mutationLock.AcquireAsync()).Error?.Code);
        Assert.False(File.Exists(target.Resolve("operation.lock")));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await mutationLock.AcquireAsync(cancellation.Token));
    }

    private static async Task<int> RunProbeAsync(string path)
    {
        var testAssembly = typeof(WindowsOperationLockTests).Assembly.Location;
        var probeAssembly = typeof(DevMop.LockProbe.Program).Assembly.Location;
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var launch = new ProcessStartInfo(string.IsNullOrWhiteSpace(host) ? "dotnet" : host)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            "exec", "--runtimeconfig", Path.ChangeExtension(testAssembly, ".runtimeconfig.json"),
            "--depsfile", Path.ChangeExtension(testAssembly, ".deps.json"), probeAssembly, path
        })
            launch.ArgumentList.Add(argument);
        using var child = Process.Start(launch)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            return child.ExitCode;
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }
}
