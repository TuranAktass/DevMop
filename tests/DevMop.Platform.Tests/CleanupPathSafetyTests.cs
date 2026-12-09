using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class CleanupPathSafetyTests
{
    [Fact]
    public void OnlyStrictDescendantsOfAuthorizedRootsAreAccepted()
    {
        using var sandbox = new TempSandbox();
        var root = sandbox.CreateDirectory("project");
        var nested = sandbox.CreateDirectory("project/nested");
        var boundary = CleanupPathBoundary.Create([root, nested]).Value!;
        var output = sandbox.Resolve("project/nested/bin");
        var authorized = boundary.Validate(output.Replace('\\', '/') + "/").Value!;
        Assert.Equal(nested, authorized.Root);
        Assert.Equal(output, authorized.Path);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, boundary.Validate(root).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, boundary.Validate(nested).Error?.Code);
        var area = sandbox.CreateDirectory("project/area");
        var inner = sandbox.CreateDirectory("project/area/isolate");
        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            CleanupPathBoundary.Create([root, inner]).Value!.Validate(area).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            boundary.Validate(sandbox.Resolve("project-other/bin")).Error?.Code);
    }

    [Theory]
    [InlineData("bin")]
    [InlineData(@"C:bin")]
    [InlineData(@"C:\project\bin\..\obj")]
    [InlineData(@"C:\project\bin:stream")]
    [InlineData(@"C:\project\bin.")]
    [InlineData(@"C:\project\NUL.txt")]
    [InlineData(@"C:\project\.git\objects")]
    [InlineData(@"\\server\share\project\bin")]
    [InlineData(@"\\?\C:\project\bin")]
    public void AmbiguousPathsAreRejected(string candidate)
    {
        using var sandbox = new TempSandbox();
        var boundary = CleanupPathBoundary.Create([sandbox.Root]).Value!;

        Assert.Equal(ApplicationErrorCode.InvalidInput, boundary.Validate(candidate).Error?.Code);
    }

    [Fact]
    public void VolumeRootIsNotAnAuthorization()
    {
        using var sandbox = new TempSandbox();

        Assert.Equal(ApplicationErrorCode.InvalidInput,
            CleanupPathBoundary.Create([Path.GetPathRoot(sandbox.Root)!]).Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, CleanupPathBoundary.Create([]).Error?.Code);
    }

    [Fact]
    public async Task AlreadyApprovedObservationRejectsAReplacementJunction()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        var file = sandbox.WriteFile("output/safe.txt", "original");
        var outside = target.WriteFile("safe.txt", "outside");
        var boundary = CleanupPathBoundary.Create([sandbox.Root]).Value!;
        var validator = new CleanupIdentityValidator(new WindowsFileSystemReader());
        var captured = await validator.CaptureAsync(boundary.Validate(file).Value!);
        Assert.True(captured.IsSuccess, captured.Error?.Code.ToString());
        Assert.True((await validator.RevalidateAsync(captured.Value!)).IsSuccess);

        Directory.Move(sandbox.Resolve("output"), sandbox.Resolve("retained"));
        WindowsJunctionFixture.Create(sandbox, "output", target);
        var result = await validator.RevalidateAsync(captured.Value!);

        Assert.Equal(ApplicationErrorCode.SafetyBlocked, result.Error?.Code);
        Assert.Equal("outside", File.ReadAllText(outside));
        Assert.Equal("original", File.ReadAllText(sandbox.Resolve("retained/safe.txt")));
    }

    [Fact]
    public async Task SamePathWithNewFileIdentityIsStale()
    {
        using var sandbox = new TempSandbox();
        var path = sandbox.WriteFile("item.txt", "data");
        var boundary = CleanupPathBoundary.Create([sandbox.Root]).Value!;
        var validator = new CleanupIdentityValidator(new WindowsFileSystemReader());
        var captured = await validator.CaptureAsync(boundary.Validate(path).Value!);
        Assert.True(captured.IsSuccess, captured.Error?.Code.ToString());
        File.Move(path, sandbox.Resolve("retained.txt"));
        sandbox.WriteFile("item.txt", "data");

        Assert.Equal(ApplicationErrorCode.StaleState, (await validator.RevalidateAsync(captured.Value!)).Error?.Code);
    }

    [Fact]
    public async Task CancellationStopsBoundaryAndIdentityChecks()
    {
        using var sandbox = new TempSandbox();
        var boundary = CleanupPathBoundary.Create([sandbox.Root]).Value!;
        var authorization = boundary.Validate(sandbox.Resolve("item")).Value!;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => boundary.Validate(authorization.Path, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new CleanupIdentityValidator(new WindowsFileSystemReader()).CaptureAsync(authorization, cancellation.Token));
    }
}
