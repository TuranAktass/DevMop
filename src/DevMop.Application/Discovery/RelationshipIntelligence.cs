using System.Collections.Immutable;

namespace DevMop.Application.Discovery;

internal static class RelationshipIntelligence
{
    internal static ImmutableArray<RelationshipSuggestion> Suggest(DiscoveryResult result, IRelationshipSuggestionEngine engine,
        FolderInventory inventory, CancellationToken token)
    {
        if (!float.IsFinite(engine.MinimumScore) || engine.MinimumScore is <= 0 or > 1) return [];
        var projects = result.DiscoveryPaths();
        var groups = result.LogicalProjects.ToDictionary(group => group.ProjectId);
        var technologies = result.Technologies.ToLookup(item => item.ProjectId, item => item.Name);
        var suggestions = ImmutableArray.CreateBuilder<RelationshipSuggestion>();
        foreach (var project in result.Projects)
        {
            token.ThrowIfCancellationRequested();
            if (!groups.TryGetValue(project.Id, out var group) || !group.Ambiguous ||
                inventory.Folders[project.Path].SuggestionRejected) continue;
            var parent = Path.GetDirectoryName(project.Path);
            for (int distance = 1; distance <= 4 && parent is not null; distance++, parent = Path.GetDirectoryName(parent))
            {
                if (!projects.TryGetValue(parent, out var parentId) || !groups.TryGetValue(parentId, out var neighbor)) continue;
                if (group.ScanRootId != neighbor.ScanRootId || inventory.Folders[parent].SuggestionRejected ||
                    group.Evidence.Contains("User-defined project boundary") ||
                    neighbor.Evidence.Contains("User-defined project boundary")) break;
                bool sharedTechnology = technologies[group.ProjectId].Intersect(technologies[neighbor.ProjectId], StringComparer.OrdinalIgnoreCase).Any();
                var features = new RelationshipFeatures(1, distance, true, sharedTechnology,
                    Math.Abs(group.Components.Length - neighbor.Components.Length));
                if (engine.Score(features) is { } score && float.IsFinite(score) && score >= engine.MinimumScore && score <= 1)
                    suggestions.Add(new(project.Id, neighbor.ProjectId, score, "Nearest ambiguous ancestor project"));
                break;
            }
        }
        return suggestions.ToImmutable();
    }

    private static Dictionary<string, Guid> DiscoveryPaths(this DiscoveryResult result) =>
        result.Projects.ToDictionary(project => project.Path, project => project.Id, StringComparer.OrdinalIgnoreCase);
}
