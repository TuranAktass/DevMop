using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

internal sealed class FolderInventory
{
    internal Dictionary<string, FolderFacts> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal List<FolderFacts> Ordered { get; } = [];

    internal static bool IsGitMetadata(string path) => Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase);

    internal void AddRoot(ResolvedScanRoot root) => AddFolder(root.Path, Path.GetFileName(root.Path), null, root);

    internal void Observe(ResolvedScanRoot root, FileSystemEntry entry)
    {
        var name = Path.GetFileName(entry.Path);
        var parent = Folders[Path.GetDirectoryName(entry.Path)!];
        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            parent.GitMarker = entry;
            return;
        }
        if (entry.Kind == FileSystemEntryKind.Directory)
        {
            AddFolder(entry.Path, name, parent, root);
            return;
        }

        parent.FileCount++;
        parent.DirectBytes += entry.Size.LogicalBytes;
        var ext = Path.GetExtension(name);
        if (IsSource(ext)) parent.SourceFiles++;
        if (MarkerNames.Contains(name) || BuildMarkerExtensions.Contains(ext))
            parent.Markers.Add(new(entry.Path, name, parent.Path, entry.Size.LogicalBytes));
        if (name.Equals("browsers.json", StringComparison.OrdinalIgnoreCase)) parent.HasBrowserMetadata = true;
        if (name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("project.assets.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("cli.js", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("BUILD_ID", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("build-manifest.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("404.html", StringComparison.OrdinalIgnoreCase)) parent.HasDistributionMarker = true;
    }

    private void AddFolder(string path, string name, FolderFacts? parent, ResolvedScanRoot root)
    {
        var folder = new FolderFacts(path, name, parent, root);
        Folders.Add(path, folder);
        Ordered.Add(folder);
        parent?.Children.Add(folder);
    }

    internal void Summarize(CancellationToken token)
    {
        for (int i = Ordered.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var folder = Ordered[i];
            folder.TotalBytes += folder.DirectBytes;
            folder.TreeFiles += folder.FileCount;
            folder.TreeMarkers += folder.Markers.Count;
            if (folder.Parent is not { } parent) continue;
            parent.TotalBytes += folder.TotalBytes;
            parent.TreeFiles += folder.TreeFiles;
            parent.Descendants += folder.Descendants + 1;
            parent.TreeMarkers += folder.TreeMarkers;
        }
    }

    internal static bool LegacyProject(FolderFacts folder) => folder.Markers.Any(IsLegacyMarker) &&
        !Ancestors(folder).Any(ancestor => LegacyExcluded.Contains(ancestor.Name));

    private static bool IsLegacyMarker(ManifestObservation marker) => DotNetFolderEvidence.IsBuildUnit(marker.Name) ||
        marker.Name.ToLowerInvariant() is "pyproject.toml" or "requirements.txt" or "pipfile" or "package.json" or
        "pubspec.yaml" or "pom.xml" or "build.gradle" or "build.gradle.kts" or "settings.gradle" or "settings.gradle.kts";

    private static readonly HashSet<string> LegacyExcluded = new([
        "node_modules", ".venv", "venv", "site-packages", "__pypackages__", ".gradle", "__pycache__", ".pytest_cache",
        ".mypy_cache", ".ruff_cache", "target", "build", "bin", "obj", ".dart_tool", ".pub-cache", ".next"
    ], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> MarkerNames = new([
        "benchmark.json", "pyvenv.cfg", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
        "package.json", "pnpm-workspace.yaml", "lerna.json", "pubspec.yaml", "pyproject.toml", "requirements.txt",
        "setup.py", "setup.cfg", "Pipfile", "pom.xml", "settings.gradle", "settings.gradle.kts", "build.gradle",
        "build.gradle.kts", "project.pbxproj"
    ], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> BuildMarkerExtensions = new([".sln", ".slnx", ".csproj", ".fsproj", ".vbproj"],
        StringComparer.OrdinalIgnoreCase);

    internal static IEnumerable<FolderFacts> Ancestors(FolderFacts? folder)
    {
        while (folder is not null)
        {
            yield return folder;
            folder = folder.Parent;
        }
    }

    private static bool IsSource(string ext) => ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".ts", StringComparison.OrdinalIgnoreCase) || ext.Equals(".js", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".dart", StringComparison.OrdinalIgnoreCase) || ext.Equals(".py", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".java", StringComparison.OrdinalIgnoreCase) || ext.Equals(".kt", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".swift", StringComparison.OrdinalIgnoreCase);
}
