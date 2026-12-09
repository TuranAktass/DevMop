using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public sealed record StorageAggregation(
    long LogicalBytes,
    long UniqueLogicalBytes,
    long? AllocatedBytes,
    int FileEntries,
    int UniqueFileIdentities,
    ImmutableArray<DiscoveryWarning> Warnings);

/// <summary>Summarizes scan observations; these totals do not authorize or predict deletion.</summary>
public static class StorageAggregator
{
    public static async ValueTask<Outcome<StorageAggregation>> AggregateAsync(
        IAsyncEnumerable<WalkRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        var counter = new StorageCounter();

        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { counter.Observe(record); }
            catch (OverflowException)
            {
                return Outcome<StorageAggregation>.Failure(ApplicationErrorCode.Unavailable);
            }
        }
        return Outcome<StorageAggregation>.Success(counter.Snapshot());
    }
}

internal sealed class StorageCounter
{
    private long _logical;
    private long _uniqueLogical;
    private long _allocated;
    private int _fileEntries;
    private bool _allocatedKnown = true;
    private readonly HashSet<string> _identities = new(StringComparer.OrdinalIgnoreCase);
    private readonly ImmutableArray<DiscoveryWarning>.Builder _warnings = ImmutableArray.CreateBuilder<DiscoveryWarning>();

    internal void Observe(WalkRecord record)
    {
        if (record.ErrorCode is { } error) _warnings.Add(new(record.Path, error));
        else if (record.Entry is { Kind: FileSystemEntryKind.File } entry)
        {
            _logical = checked(_logical + entry.Size.LogicalBytes);
            _fileEntries = checked(_fileEntries + 1);
            var identity = entry.Fingerprint?.Identity;
            if (string.IsNullOrWhiteSpace(identity))
            {
                _allocatedKnown = false;
                _warnings.Add(new(entry.Path, ApplicationErrorCode.Unavailable));
                return;
            }
            if (!_identities.Add(identity)) return;
            _uniqueLogical = checked(_uniqueLogical + entry.Size.LogicalBytes);
            if (entry.Size.AllocatedBytes is { } bytes) _allocated = checked(_allocated + bytes);
            else _allocatedKnown = false;
        }
    }

    internal StorageAggregation Snapshot() => new(_logical, _uniqueLogical, _allocatedKnown ? _allocated : null,
        _fileEntries, _identities.Count, _warnings.ToImmutable());
}
