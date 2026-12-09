namespace DevMop.Application.Discovery;

internal static class GeneratedFolderEvidence
{
    internal static bool IsSuppressed(FolderDecision? decision) => decision?.Classification is
        FolderClassification.DependencyDirectory or FolderClassification.BuildOutput or
        FolderClassification.GeneratedOutput or FolderClassification.BenchmarkFixture ||
        decision?.Evidence == "User excluded from discovery";

    internal static FolderDecision? Classify(FolderFacts folder, IReadOnlySet<FolderFacts> fixtures)
    {
        var manual = folder.Override?.Correction;
        if (manual == DiscoveryCorrection.Ignore) return Decision(FolderClassification.UserData, "User excluded from discovery");
        if (manual == DiscoveryCorrection.GeneratedOutput) return Decision(FolderClassification.GeneratedOutput, "User classified generated output");
        if (manual is DiscoveryCorrection.ProjectRoot or DiscoveryCorrection.Container) return null;
        if (IsSuppressed(folder.Parent?.Decision))
            return Decision(folder.Parent!.Decision!.Classification, folder.Parent.Decision.Evidence);
        if (folder.GitMarker is not null || folder.Parent is not { } parent) return null;
        if (fixtures.Contains(folder)) return Decision(FolderClassification.BenchmarkFixture, "Repeated numbered manifest fixtures in a benchmark layout");

        var name = folder.Name.ToLowerInvariant();
        bool node = parent.Markers.Any(marker => marker.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase));
        bool dotnet = parent.Markers.Any(marker => DotNetFolderEvidence.IsBuildUnit(marker.Name));
        bool flutterOrDart = parent.Markers.Any(marker => marker.Name.Equals("pubspec.yaml", StringComparison.OrdinalIgnoreCase));
        if (name == "node_modules" && (node || folder.Children.Any(child => child.Markers.Any(marker =>
            marker.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase)))))
            return Decision(FolderClassification.DependencyDirectory, "Node dependency layout");
        if (HasMarker(folder, "pyvenv.cfg") && folder.Children.Any(child =>
            child.Name.Equals("Lib", StringComparison.OrdinalIgnoreCase) && child.Children.Any(nested =>
                nested.Name.Equals("site-packages", StringComparison.OrdinalIgnoreCase))))
            return Decision(FolderClassification.DependencyDirectory, "Python virtual environment layout");
        if (folder.HasBrowserMetadata && folder.HasDistributionMarker &&
            (name == "package" && parent.Name.Equals(".playwright", StringComparison.OrdinalIgnoreCase) || name == "playwright-core"))
            return Decision(FolderClassification.GeneratedOutput, "Playwright distribution metadata and layout");
        if (dotnet && name is "bin" or "obj" && (folder.HasDistributionMarker || folder.Children.Any(child =>
            (child.Name.Equals("Debug", StringComparison.OrdinalIgnoreCase) || child.Name.Equals("Release", StringComparison.OrdinalIgnoreCase)) &&
            (child.HasDistributionMarker || child.Children.Any(framework => framework.HasDistributionMarker)))))
            return Decision(FolderClassification.BuildOutput, ".NET build directory with generated markers or configuration layout");
        if (node && (name == ".next" && folder.HasDistributionMarker || name == "out" && folder.HasDistributionMarker &&
            folder.Children.Any(child => child.Name.Equals("_next", StringComparison.OrdinalIgnoreCase))))
            return Decision(FolderClassification.BuildOutput, "Next.js output layout");
        if (flutterOrDart && name == ".dart_tool") return Decision(FolderClassification.GeneratedOutput, "Dart tool directory beside pubspec");
        if (flutterOrDart && name == "build" && folder.Markers.Count == 0 && folder.SourceFiles == 0 &&
            folder.Children.Any(child => child.Name is "flutter_assets" or "app" &&
                child.Children.Any(nested => nested.Name is "intermediates" or "outputs" or "flutter_assets")))
            return Decision(FolderClassification.BuildOutput, "Flutter generated assets or native output layout");
        if (name is "__pycache__" or ".pytest_cache" or ".mypy_cache" or ".ruff_cache" &&
            (parent.SourceFiles > 0 || parent.Markers.Any(marker => new PythonFolderEvidence().Matches(marker.Name))))
            return Decision(FolderClassification.GeneratedOutput, "Python tool cache beside source or a manifest");
        if (name == "target" && HasMarker(parent, "pom.xml") && folder.Children.Any(child => child.Name is "maven-archiver" or "maven-status"))
            return Decision(FolderClassification.BuildOutput, "Maven compiler or archiver output");
        if (name == "build" && parent.Markers.Any(marker => marker.Name.StartsWith("build.gradle", StringComparison.OrdinalIgnoreCase)) &&
            folder.Children.Any(child => child.Name is "intermediates" or "generated") && folder.SourceFiles == 0 && folder.Markers.Count == 0)
            return Decision(FolderClassification.BuildOutput, "Gradle intermediates layout");
        return null;

        FolderDecision Decision(FolderClassification classification, string evidence) => new(folder.Path, classification, evidence);
    }

    internal static bool HasMarker(FolderFacts folder, string name) => folder.Markers.Any(marker =>
        marker.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static IEnumerable<FolderFacts> FindFixtures(FolderFacts folder)
    {
        folder.FixtureContext = folder.Parent?.FixtureContext == true || HasMarker(folder, "benchmark.json") ||
            folder.Name.Equals("benchmarks", StringComparison.OrdinalIgnoreCase) ||
            folder.Name.Equals("BenchmarkDotNet.Artifacts", StringComparison.OrdinalIgnoreCase);
        if (!folder.FixtureContext || folder.Children.Count < 8) yield break;
        foreach (var group in folder.Children.Where(child => child.TreeMarkers > 0 && child.GitMarker is null)
            .GroupBy(child => child.Name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'), StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key.Length > 0 && group.Count() >= 8 && group.All(child => child.Name.Length > group.Key.Length))
                foreach (var child in group) yield return child;
        }
    }
}
