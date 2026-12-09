using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public sealed record ResolvedScanRoot(Guid Id, string Path);

public sealed class ScanScope
{
    public ImmutableArray<ResolvedScanRoot> Roots { get; }
    public ImmutableArray<string> ExcludedPaths { get; }

    internal ScanScope(ImmutableArray<ResolvedScanRoot> roots, ImmutableArray<string> excludedPaths)
    {
        Roots = roots;
        ExcludedPaths = excludedPaths;
    }

    public bool IsExcluded(string path)
    {
        try
        {
            var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return ExcludedPaths.Any(excluded => IsSameOrDescendant(canonical, excluded));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return true;
        }
    }

    internal static bool IsSameOrDescendant(string candidate, string parent) =>
        candidate.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
}

public sealed class ScanRootResolver
{
    private readonly IReadOnlyFileSystem _fileSystem;

    public ScanRootResolver(IReadOnlyFileSystem fileSystem) =>
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public async ValueTask<Outcome<ScanScope>> ResolveAsync(IEnumerable<ScanRoot> roots,
        IEnumerable<ExclusionRule> exclusions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(exclusions);
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedRoots = new List<ResolvedScanRoot>();
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (root is null) return Outcome<ScanScope>.Failure(ApplicationErrorCode.InvalidInput);
            if (!root.IsEnabled) continue;
            if (!TryNormalize(root.Path, out var path))
                return Outcome<ScanScope>.Failure(ApplicationErrorCode.InvalidInput);
            var validation = await ValidateDirectoryPathAsync(_fileSystem, path, cancellationToken);
            if (validation is not null) return Outcome<ScanScope>.Failure(validation.Value);
            normalizedRoots.Add(new ResolvedScanRoot(root.Id, path));
        }

        var normalizedExclusions = new List<string>();
        foreach (var rule in exclusions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rule is null) return Outcome<ScanScope>.Failure(ApplicationErrorCode.InvalidInput);
            if (rule.Scope == ExclusionScope.Cleanup) continue;
            if (rule.Pattern.IndexOfAny(['*', '?']) >= 0 || !TryNormalize(rule.Pattern, out var path))
                return Outcome<ScanScope>.Failure(ApplicationErrorCode.InvalidInput);
            normalizedExclusions.Add(path);
        }

        var selectedRoots = SelectNonOverlapping(normalizedRoots
            .Where(root => !normalizedExclusions.Any(excluded => ScanScope.IsSameOrDescendant(root.Path, excluded)))
            .OrderBy(root => root.Path.Length).ThenBy(root => root.Path, StringComparer.OrdinalIgnoreCase));
        var selectedExclusions = SelectNonOverlapping(normalizedExclusions
            .OrderBy(path => path.Length).ThenBy(path => path, StringComparer.OrdinalIgnoreCase));
        return Outcome<ScanScope>.Success(new ScanScope(selectedRoots.ToImmutableArray(),
            selectedExclusions.ToImmutableArray()));
    }

    internal static async ValueTask<ApplicationErrorCode?> ValidateDirectoryPathAsync(
        IReadOnlyFileSystem fileSystem, string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pathRoot = Path.GetPathRoot(path)!;
        var current = pathRoot;
        var rootResult = await fileSystem.GetEntryAsync(current, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!rootResult.IsSuccess) return rootResult.Error!.Code;
        if (rootResult.Value!.Kind != FileSystemEntryKind.Directory || rootResult.Value.IsReparsePoint)
            return ApplicationErrorCode.SafetyBlocked;
        var relative = Path.GetRelativePath(pathRoot, path);
        if (relative == ".") return null;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0) continue;
            cancellationToken.ThrowIfCancellationRequested();
            current = Path.Combine(current, segment);
            var result = await fileSystem.GetEntryAsync(current, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.IsSuccess) return result.Error!.Code;
            if (result.Value!.Kind != FileSystemEntryKind.Directory || result.Value.IsReparsePoint)
                return ApplicationErrorCode.SafetyBlocked;
        }
        return null;
    }

    private static bool TryNormalize(string path, out string normalized)
    {
        normalized = string.Empty;
        if (!Path.IsPathFullyQualified(path)) return false;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return false;
        }
    }

    private static List<ResolvedScanRoot> SelectNonOverlapping(IEnumerable<ResolvedScanRoot> roots)
    {
        var selected = new List<ResolvedScanRoot>();
        foreach (var root in roots)
            if (!selected.Any(existing => ScanScope.IsSameOrDescendant(root.Path, existing.Path)))
                selected.Add(root);
        return selected;
    }

    private static List<string> SelectNonOverlapping(IEnumerable<string> paths)
    {
        var selected = new List<string>();
        foreach (var path in paths)
            if (!selected.Any(existing => ScanScope.IsSameOrDescendant(path, existing)))
                selected.Add(path);
        return selected;
    }
}
