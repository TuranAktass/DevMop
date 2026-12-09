using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Application.Safety;

/// <summary>Checks literal exclusions and protected content using bounded read-only traversal.</summary>
public sealed class ProtectedDescendantPolicy
{
    private static readonly ImmutableHashSet<string> SensitiveNames = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, ".git", ".hg", ".svn", ".ssh", ".aws", ".gnupg", ".netrc",
        "id_rsa", "id_ed25519", "credentials", "credentials.json", "secrets.json", "backup", "backups");
    private static readonly ImmutableHashSet<string> SensitiveExtensions = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, ".key", ".pem", ".pfx", ".p12", ".kdbx",
        ".db", ".sqlite", ".sqlite3", ".mdb", ".accdb", ".bak", ".backup", ".bkp");
    private static readonly ImmutableHashSet<string> ProjectMarkers = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, "package.json", "pom.xml", "build.gradle", "build.gradle.kts",
        "settings.gradle", "settings.gradle.kts", "pyproject.toml", "requirements.txt", "Pipfile", "pubspec.yaml",
        "Cargo.toml", "go.mod", "composer.json", "setup.py", "setup.cfg", "pnpm-workspace.yaml",
        "lerna.json", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "project.pbxproj");
    private static readonly ImmutableHashSet<string> ProjectExtensions = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, ".csproj", ".fsproj", ".vbproj", ".sln", ".slnx");

    private const int MaximumEntries = 250_000;
    private readonly SafeDirectoryWalker _walker;
    private readonly ImmutableArray<string> _exclusions;

    private ProtectedDescendantPolicy(IReadOnlyFileSystem fileSystem, ImmutableArray<string> exclusions)
    {
        _walker = new SafeDirectoryWalker(fileSystem);
        _exclusions = exclusions;
    }

    public static Outcome<ProtectedDescendantPolicy> Create(IReadOnlyFileSystem fileSystem,
        IEnumerable<ExclusionRule> exclusions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(exclusions);
        cancellationToken.ThrowIfCancellationRequested();
        var paths = ImmutableArray.CreateBuilder<string>();
        foreach (var rule in exclusions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rule is null || !Enum.IsDefined(rule.Scope))
                return Outcome<ProtectedDescendantPolicy>.Failure(ApplicationErrorCode.InvalidInput);
            if (rule.Scope == ExclusionScope.Scan) continue;
            if (!CleanupPathBoundary.TryCanonicalize(rule.Pattern, out var path))
                return Outcome<ProtectedDescendantPolicy>.Failure(ApplicationErrorCode.InvalidInput);
            paths.Add(path);
        }
        return Outcome<ProtectedDescendantPolicy>.Success(new ProtectedDescendantPolicy(fileSystem, paths.ToImmutable()));
    }

    public async ValueTask<Outcome<ImmutableArray<SafetyFinding>>> CheckAsync(CleanupIdentitySnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        var target = snapshot.Entry.Path;
        if (IntersectsExclusions(target, cancellationToken)) return Blocked("cleanupExclusion");

        if (target.Split(Path.DirectorySeparatorChar).Any(IsSensitive))
            return Blocked("protectedPath");
        if (snapshot.Entry.Kind == FileSystemEntryKind.File)
            return IsProjectMarker(target) ? Blocked("projectMarker") : Clear();

        int entries = 0;
        await foreach (var record in _walker.WalkAsync(target, new WalkLimits(maxDirectories: MaximumEntries),
            cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.ErrorCode is { } code)
                return Outcome<ImmutableArray<SafetyFinding>>.Failure(code);
            if (++entries > MaximumEntries)
                return Outcome<ImmutableArray<SafetyFinding>>.Failure(ApplicationErrorCode.Unavailable);
            if (IsSensitive(Path.GetFileName(record.Path)))
                return Blocked("protectedDescendant");
            if (record.Entry!.Kind == FileSystemEntryKind.File && IsProjectMarker(record.Path))
                return Blocked("nestedProject");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Clear();
    }

    public bool IntersectsExclusions(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CleanupPathBoundary.TryCanonicalize(path, out var target)) return true;
        foreach (var exclusion in _exclusions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ScanScope.IsSameOrDescendant(target, exclusion) || ScanScope.IsSameOrDescendant(exclusion, target)) return true;
        }
        return false;
    }

    private static bool IsSensitive(string name)
    {
        if (SensitiveNames.Contains(name) || name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
            return true;
        var databaseBase = name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return SensitiveExtensions.Contains(Path.GetExtension(databaseBase));
    }

    private static bool IsProjectMarker(string path) =>
        ProjectMarkers.Contains(Path.GetFileName(path)) || ProjectExtensions.Contains(Path.GetExtension(path));

    internal static bool IsProtectedRestorePath(string path) => IsProjectMarker(path) ||
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IsSensitive);

    private static Outcome<ImmutableArray<SafetyFinding>> Blocked(string code) =>
        Outcome<ImmutableArray<SafetyFinding>>.Success([new SafetyFinding(code, SafetyDisposition.Blocked, RiskLevel.High)]);

    private static Outcome<ImmutableArray<SafetyFinding>> Clear() => Outcome<ImmutableArray<SafetyFinding>>.Success([]);
}
