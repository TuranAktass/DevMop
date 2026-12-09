using DevMop.Application.Contracts;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class WindowsFileSystemReaderTests
{
    private readonly WindowsFileSystemReader _reader = new();

    [Fact]
    public async Task MissingPathReturnsTypedError()
    {
        using var sandbox = new TempSandbox();
        var outcome = await _reader.GetEntryAsync(sandbox.Resolve("missing"), CancellationToken.None);
        Assert.False(outcome.IsSuccess);
        Assert.Equal(OperatingSystem.IsWindows() ? ApplicationErrorCode.MissingPath : ApplicationErrorCode.Unsupported,
            outcome.Error?.Code);
    }

    [Fact]
    public async Task MetadataUsesStableFileIdentityAndHandleAllocation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        var original = sandbox.WriteFile("first.txt", "hello");
        var first = await _reader.GetEntryAsync(original, CancellationToken.None);
        Assert.True(first.IsSuccess);
        Assert.Equal(5L, first.Value?.Size.LogicalBytes);
        Assert.NotNull(first.Value?.Size.AllocatedBytes);
        Assert.False(string.IsNullOrWhiteSpace(first.Value?.Fingerprint?.Identity));

        var renamed = sandbox.Resolve("second.txt");
        File.Move(original, renamed);
        var second = await _reader.GetEntryAsync(renamed, CancellationToken.None);
        Assert.Equal(first.Value?.Fingerprint?.Identity, second.Value?.Fingerprint?.Identity);
    }

    [Fact]
    public async Task ReadTextIsBounded()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        var path = sandbox.WriteFile("marker.txt", "hello");
        var tooSmall = await _reader.ReadTextAsync(path, 2, CancellationToken.None);
        Assert.Equal(ApplicationErrorCode.InvalidInput, tooSmall.Error?.Code);
        var withinLimit = await _reader.ReadTextAsync(path, 10, CancellationToken.None);
        Assert.Equal("hello", withinLimit.Value);
    }

    [Fact]
    public async Task EnumerationReturnsImmediateChildren()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("one.txt", "a");
        sandbox.CreateDirectory("nested");
        var entries = new List<FileSystemEntry>();
        await foreach (var outcome in _reader.EnumerateChildrenAsync(sandbox.Root, CancellationToken.None))
        {
            Assert.True(outcome.IsSuccess);
            entries.Add(outcome.Value!);
        }
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public async Task SharingViolationIsTypedAsAccessDenied()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        var path = sandbox.WriteFile("locked.txt", "x");
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var outcome = await _reader.ReadTextAsync(path, 10, CancellationToken.None);
        Assert.Equal(ApplicationErrorCode.AccessDenied, outcome.Error?.Code);
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        using var sandbox = new TempSandbox();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _reader.GetEntryAsync(sandbox.Root, cancellation.Token));
    }
}
