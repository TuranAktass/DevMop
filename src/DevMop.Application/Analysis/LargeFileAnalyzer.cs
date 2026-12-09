using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Application.Analysis;

public enum LargeFileCategory { Unknown, Database, Backup, Model, Archive, Media }

public sealed record LargeFileObservation(string Path, StorageSize Size, LargeFileCategory Category,
    string? Identity, SafetyDisposition Disposition = SafetyDisposition.ReportOnly);

/// <summary>Streams large files outside cache trees as read-only observations.</summary>
public sealed class LargeFileAnalyzer(IReadOnlyFileSystem fileSystem)
{
    public async IAsyncEnumerable<Outcome<LargeFileObservation>> ScanAsync(ScanScope scope,
        IEnumerable<string> cacheLocations, long minimumBytes = AppSettings.DefaultLargeFileThresholdBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(cacheLocations);
        cancellationToken.ThrowIfCancellationRequested();
        if (minimumBytes <= 0)
        {
            yield return Outcome<LargeFileObservation>.Failure(ApplicationErrorCode.InvalidInput);
            yield break;
        }

        var caches = new List<string>();
        foreach (var path in cacheLocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ProjectPathResolver.TryNormalizeProjectPath(path, out var canonical))
            {
                yield return Outcome<LargeFileObservation>.Failure(ApplicationErrorCode.InvalidInput);
                yield break;
            }
            caches.Add(canonical);
        }
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var walker = new SafeDirectoryWalker(fileSystem);
        bool IsExcluded(string path) => scope.IsExcluded(path) ||
            Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            caches.Any(cache => ScanScope.IsSameOrDescendant(path, cache));

        foreach (var root in scope.Roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await foreach (var record in walker.WalkAsync(root.Path, isExcluded: IsExcluded,
                cancellationToken: cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record.ErrorCode is { } code)
                {
                    yield return Outcome<LargeFileObservation>.Failure(code);
                    continue;
                }
                var entry = record.Entry!;
                if (entry.Kind != FileSystemEntryKind.File || entry.Size.LogicalBytes < minimumBytes) continue;
                var identity = entry.Fingerprint?.Identity;
                if (identity is not null && !identities.Add(identity)) continue;
                yield return Outcome<LargeFileObservation>.Success(new LargeFileObservation(
                    entry.Path, entry.Size, Classify(entry.Path), identity));
            }
        }
    }

    private static LargeFileCategory Classify(string path)
    {
        var lower = path.ToLowerInvariant();
        if (lower.EndsWith(".db-wal", StringComparison.Ordinal) || lower.EndsWith(".sqlite-wal", StringComparison.Ordinal) ||
            lower.EndsWith(".sqlite3-wal", StringComparison.Ordinal))
            return LargeFileCategory.Database;
        return Path.GetExtension(lower) switch
        {
            ".db" or ".sqlite" or ".sqlite3" or ".mdb" or ".accdb" => LargeFileCategory.Database,
            ".bak" or ".backup" or ".bkp" => LargeFileCategory.Backup,
            ".safetensors" or ".gguf" or ".onnx" or ".pt" or ".pth" => LargeFileCategory.Model,
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => LargeFileCategory.Archive,
            ".mp4" or ".mov" or ".mkv" or ".wav" => LargeFileCategory.Media,
            _ => LargeFileCategory.Unknown
        };
    }
}
