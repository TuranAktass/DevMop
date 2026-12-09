using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public sealed record DiscoveryWarning(string Path, ApplicationErrorCode Code);
public sealed record ProjectDiscoveryProgress(long EntriesVisited, DiscoveryWarning? Warning);

public sealed record DiscoveryResult(
    ImmutableArray<Workspace> Workspaces,
    ImmutableArray<Project> Projects,
    ImmutableArray<ProjectTechnology> Technologies,
    ImmutableArray<DiscoveryWarning> Warnings)
{
    public ImmutableArray<LogicalProject> LogicalProjects { get; init; } = [];
    public ImmutableArray<ProjectLink> Relationships { get; init; } = [];
    public ImmutableArray<FolderDecision> FolderDecisions { get; init; } = [];
}

/// <summary>Read-only identification of Git workspaces and manifest-bearing projects.</summary>
public sealed class ProjectDiscovery(SafeDirectoryWalker walker)
{
    private static readonly IReadOnlyDictionary<string, string> Markers =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".csproj"] = ".NET", [".fsproj"] = ".NET", [".vbproj"] = ".NET",
            ["pyproject.toml"] = "Python", ["requirements.txt"] = "Python", ["Pipfile"] = "Python",
            ["package.json"] = "Node", ["pubspec.yaml"] = "Dart",
            ["pom.xml"] = "Maven", ["build.gradle"] = "Gradle",
            ["build.gradle.kts"] = "Gradle", ["settings.gradle"] = "Gradle",
            ["settings.gradle.kts"] = "Gradle"
        };

    private static readonly HashSet<string> DependencyDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".venv", "venv", "site-packages", "__pypackages__", ".gradle",
        "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache",
        "target", "build", "bin", "obj", ".dart_tool", ".pub-cache", ".next"
    };

    public ValueTask<DiscoveryResult> DiscoverAsync(ScanScope scope,
        CancellationToken cancellationToken = default) => DiscoverCoreAsync(scope, null, false, cancellationToken);

    public ValueTask<DiscoveryResult> DiscoverPartialAsync(ScanScope scope,
        Action<ProjectDiscoveryProgress>? onProgress, CancellationToken cancellationToken) =>
        DiscoverCoreAsync(scope, onProgress, true, cancellationToken);

    private async ValueTask<DiscoveryResult> DiscoverCoreAsync(ScanScope scope,
        Action<ProjectDiscoveryProgress>? onProgress, bool preservePartial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var workspaces = ImmutableArray.CreateBuilder<Workspace>();
        var projects = ImmutableArray.CreateBuilder<Project>();
        var technologies = ImmutableArray.CreateBuilder<ProjectTechnology>();
        var warnings = ImmutableArray.CreateBuilder<DiscoveryWarning>();
        long entriesVisited = 0;

        foreach (var root in scope.Roots)
        {
            if (preservePartial && cancellationToken.IsCancellationRequested) break;
            cancellationToken.ThrowIfCancellationRequested();
            var gitDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var projectMarkers = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            bool Excluded(string path)
            {
                if (scope.IsExcluded(path)) return true;
                var name = Path.GetFileName(path);
                if (DependencyDirectories.Contains(name)) return true;
                // Keep the .git marker itself, while avoiding traversal into repository metadata.
                var relative = Path.GetRelativePath(root.Path, path);
                return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .SkipLast(1).Any(segment => segment.Equals(".git", StringComparison.OrdinalIgnoreCase));
            }

            try
            {
                await foreach (var record in walker.WalkAsync(root.Path, isExcluded: Excluded,
                    cancellationToken: cancellationToken))
                {
                    if (record.ErrorCode is { } error)
                    {
                        var warning = new DiscoveryWarning(record.Path, error);
                        warnings.Add(warning);
                        onProgress?.Invoke(new ProjectDiscoveryProgress(entriesVisited, warning));
                        continue;
                    }
                    var entry = record.Entry!;
                    var name = Path.GetFileName(entry.Path);
                    var parent = Path.GetDirectoryName(entry.Path)!;
                    entriesVisited++;
                    if (entriesVisited % 128 == 0)
                        onProgress?.Invoke(new ProjectDiscoveryProgress(entriesVisited, null));
                    if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        gitDirectories.Add(parent);
                        continue;
                    }
                    if (entry.Kind != FileSystemEntryKind.File) continue;
                    var technology = Markers.GetValueOrDefault(name) ??
                        Markers.GetValueOrDefault(Path.GetExtension(name));
                    if (technology is null) continue;
                    if (!projectMarkers.TryGetValue(parent, out var markers))
                        projectMarkers[parent] = markers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    markers.TryAdd(technology, entry.Path);
                }
            }
            catch (OperationCanceledException) when (preservePartial && cancellationToken.IsCancellationRequested)
            {
                // Finalize markers already observed in this root before returning the partial scan.
            }

            if (gitDirectories.Count == 0) gitDirectories.Add(root.Path);
            var workspaceByPath = new Dictionary<string, Workspace>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in gitDirectories.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var workspace = new Workspace(Guid.NewGuid(), root.Id, path);
                workspaceByPath.Add(path, workspace);
                workspaces.Add(workspace);
            }
            foreach (var (path, markers) in projectMarkers.OrderBy(pair => pair.Key,
                StringComparer.OrdinalIgnoreCase))
            {
                var ownerPath = workspaceByPath.Keys
                    .Where(workspacePath => ScanScope.IsSameOrDescendant(path, workspacePath))
                    .OrderByDescending(workspacePath => workspacePath.Length).FirstOrDefault();
                if (ownerPath is null)
                {
                    ownerPath = root.Path;
                    if (!workspaceByPath.TryGetValue(ownerPath, out _))
                    {
                        var fallback = new Workspace(Guid.NewGuid(), root.Id, ownerPath);
                        workspaceByPath.Add(ownerPath, fallback);
                        workspaces.Add(fallback);
                    }
                }
                var project = new Project(IdentityForPath(path), workspaceByPath[ownerPath].Id,
                    path, Path.GetFileName(path) is { Length: > 0 } displayName ? displayName : path);
                projects.Add(project);
                foreach (var (technology, marker) in markers.OrderBy(pair => pair.Key,
                    StringComparer.OrdinalIgnoreCase))
                    technologies.Add(new ProjectTechnology(project.Id, technology,
                        new DetectionEvidence(marker, "Project manifest")));
            }
        }

        onProgress?.Invoke(new ProjectDiscoveryProgress(entriesVisited, null));
        return new DiscoveryResult(workspaces.ToImmutable(), projects.ToImmutable(),
            technologies.ToImmutable(), warnings.ToImmutable());
    }

    public static Guid IdentityForPath(string path)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
        return new Guid(hash.AsSpan(0, 16));
    }
}
