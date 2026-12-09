using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

/// <summary>Checks read-only project paths against the scan scope before accessing metadata.</summary>
public sealed class ProjectPathResolver(ScanScope scope, IReadOnlyFileSystem fileSystem)
{
    public async ValueTask<Outcome<string>> OpenProjectAsync(ProjectDescriptor project, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (project is null || project.Id == Guid.Empty || !TryNormalizeProjectPath(project.Path, out var path))
            return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
        if (!IsProjectInScope(path)) return Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);

        var error = await ScanRootResolver.ValidateDirectoryPathAsync(fileSystem, path, cancellationToken);
        return error is { } code ? Outcome<string>.Failure(code) : Outcome<string>.Success(path);
    }

    public ValueTask<Outcome<FileSystemEntry>> ResolveAsync(ProjectDescriptor project, string relativePath,
        FileSystemEntryKind kind, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (project is null || project.Id == Guid.Empty || !TryNormalizeProjectPath(project.Path, out var path) ||
            !TryNormalizeRelativePath(relativePath, out var relative) || !Enum.IsDefined(kind))
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput));
        return ResolveAsync(path, relative, kind, cancellationToken);
    }

    private bool IsProjectInScope(string path) =>
        scope.Roots.Any(root => ScanScope.IsSameOrDescendant(path, root.Path)) && !scope.IsExcluded(path);

    internal async ValueTask<Outcome<FileSystemEntry>> ResolveAsync(string projectPath, string relativePath,
        FileSystemEntryKind kind, CancellationToken cancellationToken)
    {
        string candidate;
        try
        {
            candidate = Path.GetFullPath(relativePath, projectPath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput);
        }

        if (candidate.Equals(projectPath, StringComparison.OrdinalIgnoreCase) ||
            !ScanScope.IsSameOrDescendant(candidate, projectPath) ||
            !IsProjectInScope(projectPath) ||
            scope.IsExcluded(candidate) ||
            scope.ExcludedPaths.Any(excluded => ScanScope.IsSameOrDescendant(excluded, candidate)))
            return Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.SafetyBlocked);

        var error = await ScanRootResolver.ValidateDirectoryPathAsync(fileSystem,
            Path.GetDirectoryName(candidate)!, cancellationToken);
        if (error is not null) return Outcome<FileSystemEntry>.Failure(error.Value);

        var result = await fileSystem.GetEntryAsync(candidate, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.IsSuccess) return result;
        var entry = result.Value!;
        return entry.IsReparsePoint || entry.Kind != kind ||
            !candidate.Equals(entry.Path, StringComparison.OrdinalIgnoreCase)
            ? Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.SafetyBlocked)
            : result;
    }

    internal static bool TryNormalizeRelativePath(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(path)) return false;
        var segments = path.Split('/', '\\');
        if (!segments.All(IsLiteralSegment)) return false;
        normalized = string.Join(Path.DirectorySeparatorChar, segments);
        return true;
    }

    internal static bool TryNormalizeProjectPath(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            var root = Path.GetPathRoot(path)!;
            if (OperatingSystem.IsWindows())
            {
                // Discovery uses ordinary drive and UNC paths. Device namespaces bypass Win32 normalization.
                var windowsRoot = root.Replace('/', '\\');
                if (windowsRoot.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                    windowsRoot.StartsWith(@"\\.\", StringComparison.Ordinal))
                    return false;
            }
            var relative = path[root.Length..];
            if (relative.Length > 0 &&
                !TryNormalizeRelativePath(Path.TrimEndingDirectorySeparator(relative), out _))
                return false;
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return false;
        }
    }

    private static bool IsLiteralSegment(string segment)
    {
        if (segment.Length == 0 || char.IsWhiteSpace(segment[0]) || char.IsWhiteSpace(segment[^1]) ||
            segment.EndsWith('.') || segment.IndexOfAny([':', '*', '?', '"', '<', '>', '|', '~']) >= 0 ||
            segment.Any(char.IsControl) || segment.Equals(".git", StringComparison.OrdinalIgnoreCase))
            return false;

        // DOS device names can also be special when followed by an extension.
        var dot = segment.IndexOf('.');
        var stem = (dot < 0 ? segment : segment[..dot]).TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]));
    }
}
