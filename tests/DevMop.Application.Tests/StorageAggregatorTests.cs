using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using Xunit;

namespace DevMop.Application.Tests;

public sealed class StorageAggregatorTests
{
    [Fact]
    public async Task HardLinkedPathsCountLogicalNamesButAllocatedIdentityOnce()
    {
        var result = await StorageAggregator.AggregateAsync(Records(
            File("one", "same", 100, 64), File("two", "same", 100, 64)));
        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.Value!.LogicalBytes);
        Assert.Equal(100, result.Value.UniqueLogicalBytes);
        Assert.Equal(64, result.Value.AllocatedBytes);
        Assert.Equal(2, result.Value.FileEntries);
        Assert.Equal(1, result.Value.UniqueFileIdentities);
    }

    [Fact]
    public async Task UnknownAllocatedSizeRemainsUnknown()
    {
        var result = await StorageAggregator.AggregateAsync(Records(
            File("known", "one", 1, 4), File("unknown", "two", 1, null)));
        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.AllocatedBytes);
        Assert.Equal(2, result.Value.LogicalBytes);
    }

    [Fact]
    public async Task MissingIdentityAndWalkErrorsYieldPartialWarnings()
    {
        var entry = new FileSystemEntry("no-identity", FileSystemEntryKind.File, false,
            new StorageSize(3, 4), null);
        var result = await StorageAggregator.AggregateAsync(Records(WalkRecord.Found(entry),
            WalkRecord.Warning("unreadable", ApplicationErrorCode.AccessDenied)));
        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.AllocatedBytes);
        Assert.Equal(2, result.Value.Warnings.Length);
    }

    [Fact]
    public async Task OverflowFailsWithTypedError()
    {
        var result = await StorageAggregator.AggregateAsync(Records(
            File("huge", "one", long.MaxValue, 1), File("small", "two", 1, 1)));
        Assert.Equal(ApplicationErrorCode.Unavailable, result.Error?.Code);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await StorageAggregator.AggregateAsync(Records(File("one", "one", 1, 1)),
                cancellation.Token));
    }

    private static WalkRecord File(string path, string identity, long logical, long? allocated) =>
        WalkRecord.Found(new FileSystemEntry(path, FileSystemEntryKind.File, false,
            new StorageSize(logical, allocated),
            new FileFingerprint(identity, logical, DateTimeOffset.UtcNow)));

    private static async IAsyncEnumerable<WalkRecord> Records(params WalkRecord[] records)
    {
        foreach (var record in records)
        {
            yield return record;
            await Task.Yield();
        }
    }
}
