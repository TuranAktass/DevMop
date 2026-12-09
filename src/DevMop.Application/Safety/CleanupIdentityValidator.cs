using System.Collections.Immutable;
using DevMop.Application.Contracts;

namespace DevMop.Application.Safety;

public interface ICleanupIdentityReader
{
    ValueTask<Outcome<FileSystemEntry>> GetCanonicalEntryAsync(string path, CancellationToken cancellationToken);
}

public sealed record CleanupAncestor(string Path, string Identity);

public sealed class CleanupIdentitySnapshot
{
    public AuthorizedCleanupPath Authorization { get; }
    public ImmutableArray<CleanupAncestor> Ancestors { get; }
    public FileSystemEntry Entry { get; }

    internal CleanupIdentitySnapshot(AuthorizedCleanupPath authorization, ImmutableArray<CleanupAncestor> ancestors,
        FileSystemEntry entry)
    {
        Authorization = authorization;
        Ancestors = ancestors;
        Entry = entry;
    }
}

/// <summary>Reads physical paths and identities without traversing a known reparse point.</summary>
public sealed class CleanupIdentityValidator(ICleanupIdentityReader reader)
{
    public async ValueTask<Outcome<CleanupIdentitySnapshot>> CaptureAsync(AuthorizedCleanupPath authorization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        cancellationToken.ThrowIfCancellationRequested();
        var ancestors = ImmutableArray.CreateBuilder<CleanupAncestor>();
        var path = Path.GetPathRoot(authorization.Path)!;
        var segments = authorization.Path[path.Length..].Split(Path.DirectorySeparatorChar);
        string? canonicalRoot = null;
        string? canonicalParent = null;

        for (var index = 0; index <= segments.Length; index++)
        {
            var result = await reader.GetCanonicalEntryAsync(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.IsSuccess) return Outcome<CleanupIdentitySnapshot>.Failure(result.Error!.Code);
            var entry = result.Value!;
            if (entry.IsReparsePoint || entry.Fingerprint is not { } fingerprint ||
                !entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                (canonicalParent is not null &&
                    !string.Equals(Path.GetDirectoryName(entry.Path), canonicalParent, StringComparison.Ordinal)))
                return Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.SafetyBlocked);

            if (path.Equals(authorization.Root, StringComparison.OrdinalIgnoreCase))
                canonicalRoot = entry.Path;
            if (index == segments.Length)
            {
                if (canonicalRoot is null || !Enum.IsDefined(entry.Kind) ||
                    !entry.Path.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    return Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.SafetyBlocked);
                return Outcome<CleanupIdentitySnapshot>.Success(new CleanupIdentitySnapshot(
                    authorization, ancestors.ToImmutable(), entry));
            }
            if (entry.Kind != FileSystemEntryKind.Directory)
                return Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.SafetyBlocked);
            ancestors.Add(new CleanupAncestor(entry.Path, fingerprint.Identity));
            canonicalParent = entry.Path;
            path = Path.Combine(path, segments[index]);
        }

        return Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.Unavailable);
    }

    public async ValueTask<Outcome<CleanupIdentitySnapshot>> RevalidateAsync(CleanupIdentitySnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var result = await CaptureAsync(snapshot.Authorization, cancellationToken);
        if (!result.IsSuccess) return result;
        var current = result.Value!;
        return current.Entry.Path == snapshot.Entry.Path && current.Entry.Kind == snapshot.Entry.Kind &&
            current.Entry.Fingerprint == snapshot.Entry.Fingerprint && current.Ancestors.SequenceEqual(snapshot.Ancestors)
            ? result
            : Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.StaleState);
    }
}
