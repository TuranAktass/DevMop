using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Application.Safety;

public sealed class AuthorizedCleanupPath
{
    public string Root { get; }
    public string Path { get; }

    internal AuthorizedCleanupPath(string root, string path)
    {
        Root = root;
        Path = path;
    }
}

/// <summary>Checks that a literal path lies below an explicitly authorized local directory.</summary>
public sealed class CleanupPathBoundary
{
    private readonly ImmutableArray<string> _roots;

    private CleanupPathBoundary(ImmutableArray<string> roots) => _roots = roots;

    public static Outcome<CleanupPathBoundary> Create(IEnumerable<string> roots, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Outcome<CleanupPathBoundary>.Failure(ApplicationErrorCode.Unsupported);

        var canonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryCanonicalize(root, out var path))
                return Outcome<CleanupPathBoundary>.Failure(ApplicationErrorCode.InvalidInput);
            canonical.Add(path);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (canonical.Count == 0) return Outcome<CleanupPathBoundary>.Failure(ApplicationErrorCode.SafetyBlocked);
        return Outcome<CleanupPathBoundary>.Success(new CleanupPathBoundary(
            canonical.OrderByDescending(path => path.Length).ToImmutableArray()));
    }

    public Outcome<AuthorizedCleanupPath> Validate(string candidate, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCanonicalize(candidate, out var path))
            return Outcome<AuthorizedCleanupPath>.Failure(ApplicationErrorCode.InvalidInput);
        if (_roots.Any(root => root.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(path + '\\', StringComparison.OrdinalIgnoreCase)))
            return Outcome<AuthorizedCleanupPath>.Failure(ApplicationErrorCode.SafetyBlocked);
        var root = _roots.FirstOrDefault(allowed => path.StartsWith(allowed + '\\', StringComparison.OrdinalIgnoreCase));
        return root is null
            ? Outcome<AuthorizedCleanupPath>.Failure(ApplicationErrorCode.SafetyBlocked)
            : Outcome<AuthorizedCleanupPath>.Success(new AuthorizedCleanupPath(root, path));
    }

    internal static bool TryCanonicalize(string? path, out string canonical)
    {
        canonical = string.Empty;
        if (path is not { Length: > 3 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || !ProjectPathResolver.TryNormalizeProjectPath(path, out var normalized) ||
            normalized.Length <= 3)
            return false;

        canonical = char.ToUpperInvariant(normalized[0]) + normalized[1..];
        return true;
    }
}
