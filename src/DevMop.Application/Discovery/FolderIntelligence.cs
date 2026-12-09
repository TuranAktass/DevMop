using System.Collections.Immutable;
using System.Diagnostics;

namespace DevMop.Application.Discovery;

public static class FolderFeatureSchema
{
    public const int Version = 1;
    public static ImmutableArray<string> Names { get; } = [
        "depthCapped", "logImmediateFolders", "logDescendantFolders", "logSubtreeFiles", "logDirectFiles",
        "logNestedMarkers", "logDirectMarkers", "directSourceFraction", "logLogicalBytes", "hasGitMarker",
        "inRepository", "verifiedLinkedCopy", "logSolutionCount", "logDotNetUnitCount", "hasNodeManifest",
        "hasPubspec", "hasPythonManifest", "hasJvmManifest", "dependencyToken", "outputToken", "fixtureToken",
        "numberedFolder", "logSameShapeSiblings", "hasDistributionMarker", "logParentDirectMarkers"
    ];
}

internal sealed record FolderIntelligenceResult(ImmutableArray<FolderSample> Samples,
    ImmutableArray<FolderSuggestion> Suggestions, ImmutableArray<FolderSampleReference> References,
    double FeatureMilliseconds, double InferenceMilliseconds);

public sealed record FolderSampleReference(string SampleId, string Path);

internal static class FolderIntelligence
{
    private static readonly HashSet<string> DependencyNames = new(["node_modules", "site-packages", ".venv", "venv", ".gradle", ".dart_tool"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> OutputNames = new(["bin", "obj", "target", "build", "dist", "output", "artifacts", ".next"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> FixtureNames = new(["fixtures", "benchmark", "benchmarks", "benchmarkdotnet.artifacts", "testdata"], StringComparer.OrdinalIgnoreCase);

    internal static FolderIntelligenceResult Run(FolderInventory inventory, DiscoveryOptions options, CancellationToken token)
    {
        var samples = ImmutableArray.CreateBuilder<FolderSample>();
        var suggestions = ImmutableArray.CreateBuilder<FolderSuggestion>();
        var references = ImmutableArray.CreateBuilder<FolderSampleReference>();
        var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var siblingShapes = new Dictionary<FolderFacts, Dictionary<(int, int), int>>();
        var started = Stopwatch.GetTimestamp();
        long inferenceTicks = 0;
        foreach (var folder in inventory.Ordered)
        {
            token.ThrowIfCancellationRequested();
            if (folder.Markers.Count == 0 && folder.Git is null && folder.Depth > 1 &&
                (folder.Decision is null || folder.Parent?.Decision?.Classification == folder.Decision.Classification)) continue;
            var features = Extract(folder, siblingShapes);
            var id = Guid.NewGuid().ToString("N");
            var groupKey = folder.Repository?.Git?.CommonDirectory ?? folder.Repository?.Path ??
                FolderInventory.Ancestors(folder).FirstOrDefault(ancestor => ancestor.Depth == 1)?.Path ?? folder.Root.Path;
            if (!groups.TryGetValue(groupKey, out var group)) groups.Add(groupKey, group = Guid.NewGuid().ToString("N"));
            var baseline = folder.Decision?.Classification ?? FolderClassification.Unknown;
            if (options.CollectFeatures)
            {
                var corrected = folder.Override?.Correction switch
                {
                    DiscoveryCorrection.ProjectRoot => FolderClassification.ProjectRoot,
                    DiscoveryCorrection.Container => FolderClassification.ProjectContainer,
                    DiscoveryCorrection.GeneratedOutput => FolderClassification.GeneratedOutput,
                    _ => (FolderClassification?)null
                };
                samples.Add(new(FolderFeatureSchema.Version, id, group, features, baseline, corrected,
                    corrected is null ? "unlabeled" : "humanVerified", LabelVerification: corrected is null ? "unverified" : "verified",
                    LegacyProject: FolderInventory.LegacyProject(folder)));
                if (options.CollectReviewIndex) references.Add(new(id, folder.Path));
            }
            if (options.SuggestionEngine is not { } engine || folder.Override?.Correction == DiscoveryCorrection.RejectSuggestion)
                continue;
            var beforeInference = Stopwatch.GetTimestamp();
            var prediction = engine.Predict(features);
            inferenceTicks += Stopwatch.GetTimestamp() - beforeInference;
            suggestions.Add(new(id, baseline, prediction));
            if (!options.CollectFeatures || !options.CollectReviewIndex) references.Add(new(id, folder.Path));
        }

        var inferenceTime = Stopwatch.GetElapsedTime(0, inferenceTicks).TotalMilliseconds;
        return new(samples.ToImmutable(), suggestions.ToImmutable(), references.ToImmutable(),
            Math.Max(0, Stopwatch.GetElapsedTime(started).TotalMilliseconds - inferenceTime), inferenceTime);
    }

    private static ImmutableArray<float> Extract(FolderFacts folder,
        Dictionary<FolderFacts, Dictionary<(int, int), int>> siblingShapes)
    {
        int similar = 0;
        if (folder.Parent is { } parent)
        {
            if (!siblingShapes.TryGetValue(parent, out var shapes))
            {
                shapes = new();
                foreach (var child in parent.Children)
                {
                    var shape = (child.Children.Count, child.Markers.Count);
                    shapes[shape] = shapes.GetValueOrDefault(shape) + 1;
                }
                siblingShapes.Add(parent, shapes);
            }
            similar = shapes.GetValueOrDefault((folder.Children.Count, folder.Markers.Count)) - 1;
        }

        return [Math.Min(32, folder.Depth), Log(folder.Children.Count), Log(folder.Descendants), Log(folder.TreeFiles),
            Log(folder.FileCount), Log(folder.TreeMarkers), Log(folder.Markers.Count),
            folder.FileCount == 0 ? 0 : (float)folder.SourceFiles / folder.FileCount, Log(folder.TotalBytes),
            Bit(folder.GitMarker is not null), Bit(folder.Repository is not null), Bit(folder.Git?.Linked == true),
            Log(folder.Markers.Count(marker => DotNetFolderEvidence.IsSolution(marker.Name))),
            Log(folder.Markers.Count(marker => DotNetFolderEvidence.IsBuildUnit(marker.Name))),
            Bit(GeneratedFolderEvidence.HasMarker(folder, "package.json")), Bit(GeneratedFolderEvidence.HasMarker(folder, "pubspec.yaml")),
            Bit(folder.Markers.Any(marker => FolderEvidenceProviders.All.OfType<PythonFolderEvidence>().Single().Matches(marker.Name))),
            Bit(folder.Markers.Any(marker => FolderEvidenceProviders.All.OfType<JvmFolderEvidence>().Single().Matches(marker.Name))),
            Bit(DependencyNames.Contains(folder.Name)), Bit(OutputNames.Contains(folder.Name)), Bit(FixtureNames.Contains(folder.Name)),
            Bit(folder.Name.Length > 0 && char.IsAsciiDigit(folder.Name[^1])), Log(Math.Max(0, similar)), Bit(folder.HasDistributionMarker),
            Log(folder.Parent?.Markers.Count ?? 0)];
    }

    private static float Log(long count) => (float)Math.Log2(1 + (double)count);
    private static float Bit(bool value) => value ? 1 : 0;
}
