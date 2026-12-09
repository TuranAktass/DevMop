using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

public sealed record WalkLimits
{
    public int MaxDepth { get; }
    public int MaxDirectories { get; }

    public WalkLimits(int maxDepth = 128, int maxDirectories = 1_000_000)
    {
        if (maxDepth <= 0) throw new ArgumentOutOfRangeException(nameof(maxDepth));
        if (maxDirectories <= 0) throw new ArgumentOutOfRangeException(nameof(maxDirectories));
        MaxDepth = maxDepth;
        MaxDirectories = maxDirectories;
    }
}

public sealed record WalkRecord(FileSystemEntry? Entry, ApplicationErrorCode? ErrorCode, string Path)
{
    public bool IsReparseSkip { get; init; }
    public bool IsEntry => Entry is not null;
    public static WalkRecord Found(FileSystemEntry entry) => new(entry, null, entry.Path);
    public static WalkRecord Warning(string path, ApplicationErrorCode code) => new(null, code, path);
}

/// <summary>Sequential, bounded-depth, read-only traversal. It never authorizes cleanup.</summary>
public sealed class SafeDirectoryWalker
{
    private readonly IReadOnlyFileSystem _fileSystem;

    public SafeDirectoryWalker(IReadOnlyFileSystem fileSystem) =>
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public async IAsyncEnumerable<WalkRecord> WalkAsync(string rootPath, WalkLimits? limits = null,
        Func<string, bool>? isExcluded = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        Func<string, bool>? shouldDescend = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCanonicalize(rootPath, out var root))
        {
            yield return WalkRecord.Warning(rootPath ?? string.Empty, ApplicationErrorCode.InvalidInput);
            yield break;
        }
        root = Path.TrimEndingDirectorySeparator(root);
        if (isExcluded?.Invoke(root) == true) yield break;
        var rootOutcome = await _fileSystem.GetEntryAsync(root, cancellationToken);
        if (!rootOutcome.IsSuccess)
        {
            yield return WalkRecord.Warning(root, rootOutcome.Error!.Code);
            yield break;
        }
        var rootEntry = rootOutcome.Value!;
        if (rootEntry.Kind != FileSystemEntryKind.Directory || rootEntry.IsReparsePoint ||
            string.IsNullOrWhiteSpace(rootEntry.Fingerprint?.Identity))
        {
            yield return WalkRecord.Warning(root, ApplicationErrorCode.SafetyBlocked);
            yield break;
        }

        var effectiveLimits = limits ?? new WalkLimits();
        var visitedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            rootEntry.Fingerprint.Identity
        };
        var boundary = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        await foreach (var record in WalkDirectoryAsync(root, boundary, 1, effectiveLimits,
            visitedDirectories, isExcluded, shouldDescend, cancellationToken))
            yield return record;
    }

    private async IAsyncEnumerable<WalkRecord> WalkDirectoryAsync(string directoryPath, string boundary,
        int depth, WalkLimits limits, HashSet<string> visitedDirectories,
        Func<string, bool>? isExcluded, Func<string, bool>? shouldDescend,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var outcome in _fileSystem.EnumerateChildrenAsync(directoryPath, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!outcome.IsSuccess)
            {
                yield return WalkRecord.Warning(directoryPath, outcome.Error!.Code);
                continue;
            }
            var entry = outcome.Value!;
            if (!TryCanonicalize(entry.Path, out var canonical))
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.InvalidInput);
                continue;
            }
            if (!canonical.StartsWith(boundary, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetDirectoryName(canonical), directoryPath, StringComparison.OrdinalIgnoreCase))
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.SafetyBlocked);
                continue;
            }
            if (isExcluded?.Invoke(canonical) == true) continue;
            if (entry.IsReparsePoint)
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.SafetyBlocked) with { IsReparseSkip = true };
                continue;
            }
            if (entry.Kind == FileSystemEntryKind.File)
            {
                yield return WalkRecord.Found(entry);
                continue;
            }
            if (entry.Kind != FileSystemEntryKind.Directory)
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.Unsupported);
                continue;
            }
            if (entry.Fingerprint is null || string.IsNullOrWhiteSpace(entry.Fingerprint.Identity))
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.Unavailable);
                continue;
            }
            if (depth >= limits.MaxDepth || visitedDirectories.Count >= limits.MaxDirectories)
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.Unavailable);
                continue;
            }
            if (!visitedDirectories.Add(entry.Fingerprint.Identity))
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.Conflict);
                continue;
            }
            var confirmed = await _fileSystem.GetEntryAsync(canonical, cancellationToken);
            if (!confirmed.IsSuccess)
            {
                yield return WalkRecord.Warning(entry.Path, confirmed.Error!.Code);
                continue;
            }
            if (confirmed.Value!.Kind != FileSystemEntryKind.Directory || confirmed.Value.IsReparsePoint ||
                confirmed.Value.Fingerprint?.Identity != entry.Fingerprint.Identity)
            {
                yield return WalkRecord.Warning(entry.Path, ApplicationErrorCode.StaleState);
                continue;
            }
            yield return WalkRecord.Found(confirmed.Value);
            if (shouldDescend?.Invoke(canonical) == false) continue;
            await foreach (var descendant in WalkDirectoryAsync(canonical, boundary, depth + 1,
                limits, visitedDirectories, isExcluded, shouldDescend, cancellationToken))
                yield return descendant;
        }
    }

    private static bool TryCanonicalize(string? path, out string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(path!);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            fullPath = string.Empty;
            return false;
        }
    }
}
