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
        long logical = 0;
        long uniqueLogical = 0;
        long allocated = 0;
        int fileEntries = 0;
        bool allocatedKnown = true;
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = ImmutableArray.CreateBuilder<DiscoveryWarning>();

        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.ErrorCode is { } error)
            {
                warnings.Add(new DiscoveryWarning(record.Path, error));
                continue;
            }
            var entry = record.Entry;
            if (entry?.Kind != FileSystemEntryKind.File) continue;
            try
            {
                logical = checked(logical + entry.Size.LogicalBytes);
                fileEntries = checked(fileEntries + 1);
                var identity = entry.Fingerprint?.Identity;
                if (string.IsNullOrWhiteSpace(identity))
                {
                    allocatedKnown = false;
                    warnings.Add(new DiscoveryWarning(entry.Path, ApplicationErrorCode.Unavailable));
                    continue;
                }
                if (!identities.Add(identity)) continue;
                uniqueLogical = checked(uniqueLogical + entry.Size.LogicalBytes);
                if (entry.Size.AllocatedBytes is { } bytes)
                    allocated = checked(allocated + bytes);
                else allocatedKnown = false;
            }
            catch (OverflowException)
            {
                return Outcome<StorageAggregation>.Failure(ApplicationErrorCode.Unavailable);
            }
        }
        return Outcome<StorageAggregation>.Success(new StorageAggregation(logical, uniqueLogical,
            allocatedKnown ? allocated : null, fileEntries, identities.Count, warnings.ToImmutable()));
    }
}
