using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Safety;

namespace DevMop.Application.Cleanup;

public sealed class CleanupMembershipReader(IReadOnlyFileSystem fileSystem)
{
    internal const int MaximumMembers = 250_000;
    private readonly SafeDirectoryWalker _walker = new(fileSystem);

    public async ValueTask<Outcome<ImmutableArray<CleanupMember>>> ReadAsync(CleanupIdentitySnapshot snapshot,
        int maximumMembers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        if (maximumMembers is < 0 or > MaximumMembers)
            return Outcome<ImmutableArray<CleanupMember>>.Failure(ApplicationErrorCode.InvalidInput);
        if (snapshot.Entry.Kind == FileSystemEntryKind.File)
            return Outcome<ImmutableArray<CleanupMember>>.Success([]);

        var members = ImmutableArray.CreateBuilder<CleanupMember>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await foreach (var record in _walker.WalkAsync(snapshot.Entry.Path, new WalkLimits(maxDirectories: MaximumMembers),
            cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.ErrorCode is { } error) return Outcome<ImmutableArray<CleanupMember>>.Failure(error);
            if (members.Count >= maximumMembers)
                return Outcome<ImmutableArray<CleanupMember>>.Failure(ApplicationErrorCode.Unavailable);
            var entry = record.Entry!;
            if (entry.Fingerprint is not { } fingerprint ||
                !CleanupPathBoundary.TryCanonicalize(entry.Path, out var path) ||
                !path.StartsWith(snapshot.Entry.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !seen.Add(path))
                return Outcome<ImmutableArray<CleanupMember>>.Failure(ApplicationErrorCode.SafetyBlocked);
            members.Add(new CleanupMember(path, entry.Kind, fingerprint));
        }
        return Outcome<ImmutableArray<CleanupMember>>.Success(
            members.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToImmutableArray());
    }
}
