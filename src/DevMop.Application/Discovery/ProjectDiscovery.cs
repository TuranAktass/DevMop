using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public sealed record DiscoveryWarning(string Path, ApplicationErrorCode Code);

public sealed record DiscoveryResult(
    ImmutableArray<Workspace> Workspaces,
    ImmutableArray<Project> Projects,
    ImmutableArray<ProjectTechnology> Technologies,
    ImmutableArray<DiscoveryWarning> Warnings);

/// <summary>Read-only identification of Git workspaces and manifest-bearing projects.</summary>
public sealed class ProjectDiscovery(SafeDirectoryWalker walker)
{
    private static readonly IReadOnlyDictionary<string, string> Markers =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".csproj"] = ".NET", [".fsproj"] = ".NET",
            ["pyproject.toml"] = "Python", ["Pipfile"] = "Python",
            ["package.json"] = "Node", ["pubspec.yaml"] = "Flutter",
            ["pom.xml"] = "Maven", ["build.gradle"] = "Gradle",
            ["build.gradle.kts"] = "Gradle", ["settings.gradle"] = "Gradle",
            ["settings.gradle.kts"] = "Gradle"
        };

    private static readonly HashSet<string> DependencyDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".venv", "venv", "site-packages", "__pypackages__", ".gradle",
        "target", "build", "bin", "obj", ".dart_tool", ".pub-cache"
    };

    public async ValueTask<DiscoveryResult> DiscoverAsync(ScanScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var workspaces = ImmutableArray.CreateBuilder<Workspace>();
        var projects = ImmutableArray.CreateBuilder<Project>();
        var technologies = ImmutableArray.CreateBuilder<ProjectTechnology>();
        var warnings = ImmutableArray.CreateBuilder<DiscoveryWarning>();

        foreach (var root in scope.Roots)
        {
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

            await foreach (var record in walker.WalkAsync(root.Path, isExcluded: Excluded,
                cancellationToken: cancellationToken))
            {
                if (record.ErrorCode is { } error)
                {
                    warnings.Add(new DiscoveryWarning(record.Path, error));
                    continue;
                }
                var entry = record.Entry!;
                var name = Path.GetFileName(entry.Path);
                var parent = Path.GetDirectoryName(entry.Path)!;
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                {
                    gitDirectories.Add(parent);
                    continue;
                }
                if (entry.Kind != FileSystemEntryKind.File) continue;
                var technology = name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
                    ? ".NET"
                    : Markers.GetValueOrDefault(name);
                if (technology is null) continue;
                if (!projectMarkers.TryGetValue(parent, out var markers))
                    projectMarkers[parent] = markers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                markers.TryAdd(technology, entry.Path);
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
                var project = new Project(Guid.NewGuid(), workspaceByPath[ownerPath].Id,
                    path, Path.GetFileName(path) is { Length: > 0 } displayName ? displayName : path);
                projects.Add(project);
                foreach (var (technology, marker) in markers.OrderBy(pair => pair.Key,
                    StringComparer.OrdinalIgnoreCase))
                    technologies.Add(new ProjectTechnology(project.Id, technology,
                        new DetectionEvidence(marker, "Project manifest")));
            }
        }

        return new DiscoveryResult(workspaces.ToImmutable(), projects.ToImmutable(),
            technologies.ToImmutable(), warnings.ToImmutable());
    }
}
