using DevMop.Domain;

namespace DevMop.Application.Discovery;

public sealed record DiagnosticArtifactAssessment(SafetyAssessment Safety, long? ObservedAllocatedBytes);

public static class ScanDiagnostics
{
    public static object Create(ScanScope scope, ScanRunResult scan, bool includeRelativePaths = false,
        IReadOnlyDictionary<string, DiagnosticArtifactAssessment>? assessments = null)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rootAliases = scope.Roots.Select((root, index) => (root, alias: $"root-{index + 1}"))
            .ToDictionary(pair => pair.root.Id, pair => pair.alias);
        var projectAliases = scan.Discovery.Projects.Select((project, index) => (project, alias: $"project-{index + 1}"))
            .ToDictionary(pair => pair.project.Id, pair => pair.alias);
        var technology = scan.Discovery.Technologies.ToLookup(entry => entry.ProjectId);
        var artifacts = scan.ArtifactStorage.ToDictionary(item => item.Path, item => item.ObservedLogicalBytes, StringComparer.OrdinalIgnoreCase);
        var references = scan.SampleReferences.ToDictionary(item => item.SampleId, item => item.Path, StringComparer.Ordinal);
        return new
        {
            schemaVersion = 2,
            pathPolicy = includeRelativePaths ? "root-relative" : "anonymous",
            scan.Status,
            storage = scan.Storage is { } storage ? new { storage.FileEntries, storage.LogicalBytes, storage.UniqueLogicalBytes,
                storage.AllocatedBytes, storage.UniqueFileIdentities } : null,
            scan.Metrics,
            roots = scope.Roots.Select(root => new { root = rootAliases[root.Id] }).ToArray(),
            projects = scan.Discovery.LogicalProjects.Select(group => new
            {
                project = projectAliases[group.ProjectId], root = rootAliases[group.ScanRootId],
                container = group.ContainerPath is null ? null : PathLabel(group.ContainerPath), group.Ambiguous, group.LogicalBytes,
                technologies = technology[group.ProjectId].Select(item => item.Name).ToArray(), group.Evidence,
                workingCopies = group.WorkingCopies.Select(copy => new { path = PathLabel(copy.Path), copy.Linked, copy.LogicalBytes, copy.Evidence }).ToArray(),
                components = group.Components.Select(component => new { path = PathLabel(component.Path), manifest = PathLabel(component.ManifestPath),
                    component.Technology, component.Classification }).ToArray()
            }).ToArray(),
            proposals = scan.Proposals.Select(proposal =>
            {
                var assessed = assessments?.GetValueOrDefault(proposal.Path);
                return new
                {
                    project = projectAliases.GetValueOrDefault(proposal.ProjectId), path = PathLabel(proposal.Path),
                    proposal.Kind, proposal.Recoverability, proposal.SuggestedRisk, proposal.EstimatedReclaimableBytes,
                    observedLogicalBytes = artifacts.TryGetValue(proposal.Path, out var bytes) ? (long?)bytes : null,
                    safetyReview = assessed is null ? "pending" : "assessed", safety = assessed?.Safety,
                    observedAllocatedBytes = assessed?.ObservedAllocatedBytes
                };
            }).ToArray(),
            issues = scan.Issues.Select(issue => new { path = PathLabel(issue.Path), issue.Code, issue.Kind, issue.Reason }).ToArray(),
            issueCounts = scan.Issues.GroupBy(issue => issue.Kind).Select(group => new { kind = group.Key, count = group.Count() }).ToArray(),
            warningCounts = scan.Warnings.GroupBy(warning => warning.Code).Select(group => new { code = group.Key, count = group.Count() }).ToArray(),
            classifications = scan.Discovery.FolderDecisions.Select(folder => new { path = PathLabel(folder.Path), folder.Classification,
                folder.Evidence, folder.Ambiguous }).ToArray(),
            relationships = scan.Discovery.Relationships.Select(link => new { from = PathLabel(link.From), to = PathLabel(link.To), link.Relationship }).ToArray(),
            scan.SuggestionModelVersion,
            scan.FeatureExtractionMilliseconds,
            scan.InferenceMilliseconds,
            suggestions = scan.Suggestions.Select(item => new { item.SampleId, item.Baseline, item.Prediction, item.Disagrees,
                path = references.TryGetValue(item.SampleId, out var path) ? PathLabel(path) : null }).ToArray(),
            relationshipSuggestions = scan.RelationshipSuggestions.Select(item => new { project = projectAliases[item.ProjectId],
                nearbyProject = projectAliases[item.NearbyProjectId], item.Score, item.Evidence }).ToArray()
        };

        string PathLabel(string path)
        {
            if (includeRelativePaths && scope.Roots.FirstOrDefault(root => ScanScope.IsSameOrDescendant(path, root.Path)) is { } owner)
                return rootAliases[owner.Id] + "/" + Path.GetRelativePath(owner.Path, path).Replace('\\', '/');
            if (!aliases.TryGetValue(path, out var alias)) aliases.Add(path, alias = $"entry-{aliases.Count + 1}");
            return alias;
        }
    }
}
