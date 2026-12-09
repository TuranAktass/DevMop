using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Enumeration;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

internal sealed class FolderDiscoveryEngine(IReadOnlyFileSystem files, ScanScope scope, FolderInventory inventory,
    DiscoveryOptions options, Action<ScanIssue> issue)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly FolderEvidenceContext _evidence = new(files, issue);
    internal double TechnologyMilliseconds { get; private set; }
    internal double GroupingMilliseconds { get; private set; }
    internal ImmutableArray<ArtifactProbe> Probes { get; private set; } = [];

    internal async ValueTask<DiscoveryResult> DiscoverAsync(CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        inventory.Summarize(token);
        var overrides = new Dictionary<string, DiscoveryOverride>(Paths);
        var rejected = new HashSet<string>(Paths);
        foreach (var correction in options.Overrides)
        {
            if (!ProjectPathResolver.TryNormalizeProjectPath(correction.Path, out var path)) continue;
            if (correction.Correction == DiscoveryCorrection.RejectSuggestion) rejected.Add(path);
            else overrides[path] = correction;
        }
        var fixtures = new HashSet<FolderFacts>();
        var git = new GitWorkingCopyDiscovery(files, scope);
        foreach (var folder in inventory.Ordered)
        {
            token.ThrowIfCancellationRequested();
            folder.Override = overrides.GetValueOrDefault(folder.Path);
            folder.SuggestionRejected = rejected.Contains(folder.Path);
            fixtures.UnionWith(GeneratedFolderEvidence.FindFixtures(folder));
            folder.Decision = GeneratedFolderEvidence.Classify(folder, fixtures);
            if (GeneratedFolderEvidence.IsSuppressed(folder.Decision)) continue;
            if (folder.GitMarker is { } marker)
            {
                folder.Git = await git.InspectAsync(marker, folder.Path, token);
                if (folder.Git.Ambiguous)
                    issue(new(folder.Path, null, ScanIssueKind.MetadataInvalid, folder.Git.Evidence));
            }
            folder.Repository = folder.Git is null ? folder.Parent?.Repository : folder;
            foreach (var observed in folder.Markers)
            {
                token.ThrowIfCancellationRequested();
                foreach (var provider in FolderEvidenceProviders.All)
                    if (provider.Matches(observed.Name)) await provider.InspectAsync(_evidence, observed, token);
            }
        }
        TechnologyMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = Stopwatch.GetTimestamp();
        var result = Group(token);
        GroupingMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return result;
    }

    private DiscoveryResult Group(CancellationToken token)
    {
        var components = _evidence.Components.GroupBy(component => component.Manifest.Folder, Paths)
            .ToDictionary(group => group.Key, group => group.ToArray(), Paths);
        var candidates = new Dictionary<string, Candidate>(Paths);
        var modes = options.RootModes.Where(mode => Enum.IsDefined(mode.Mode)).GroupBy(mode => mode.Path, Paths)
            .ToDictionary(group => group.Key, group => group.Last().Mode, Paths);
        var barriers = new Dictionary<FolderFacts, FolderFacts>();
        var rootEvidence = new Dictionary<FolderFacts, string>();
        foreach (var folder in inventory.Ordered)
        {
            token.ThrowIfCancellationRequested();
            if (GeneratedFolderEvidence.IsSuppressed(folder.Decision)) continue;
            var mode = modes.GetValueOrDefault(folder.Root.Path, options.DefaultMode);
            if (folder.Override?.Correction is DiscoveryCorrection.ProjectRoot or DiscoveryCorrection.Container)
            {
                barriers[folder] = folder;
                if (folder.Override.Correction == DiscoveryCorrection.ProjectRoot) rootEvidence[folder] = "User-defined project boundary";
                else folder.Decision = new(folder.Path, FolderClassification.ProjectContainer, "User-defined container");
            }
            else if (folder.Parent is null && mode == DiscoveryMode.SingleProject ||
                     folder.Depth == 1 && mode == DiscoveryMode.DirectChildFolders)
            {
                barriers[folder] = folder;
                rootEvidence[folder] = "Configured scan-root mode";
            }
            else if (folder.Parent is { } parent && barriers.TryGetValue(parent, out var inherited))
                barriers[folder] = inherited;

            var explicitBoundary = barriers.GetValueOrDefault(folder);
            var physical = rootEvidence.ContainsKey(folder) ? folder : folder.Repository;
            if (explicitBoundary is not null)
                physical = rootEvidence.ContainsKey(explicitBoundary) ? explicitBoundary :
                    physical is not null && physical.Depth >= explicitBoundary.Depth ? physical : null;

            bool hasEvidence = components.ContainsKey(folder.Path) || _evidence.Anchors.Contains(folder.Path);
            bool standaloneRepository = ReferenceEquals(folder.Repository, folder) && folder.Git?.Ambiguous == false;
            if (!hasEvidence && !rootEvidence.ContainsKey(folder) && !standaloneRepository) continue;
            if (mode == DiscoveryMode.GitRepositories && physical is null) continue;
            var anchor = physical ?? folder;
            candidates.Add(folder.Path, new(folder, anchor, explicitBoundary));
        }

        var owners = candidates.Values.GroupBy(candidate => candidate.Anchor).ToDictionary(group => group.Key,
            group => new GroupNode(group.Key));
        var links = new List<ProjectLink>();
        var manifests = _evidence.Components.Select(component => component.Manifest.Path).ToHashSet(Paths);
        foreach (var edge in _evidence.Links.OrderBy(edge => edge.Relationship).ThenBy(edge => edge.From, Paths).ThenBy(edge => edge.To, Paths))
        {
            token.ThrowIfCancellationRequested();
            var from = Path.GetDirectoryName(edge.From)!;
            var target = manifests.Contains(edge.To) ? Path.GetDirectoryName(edge.To)! : edge.To;
            if (edge.Relationship is DiscoveryRelationship.ProjectReference or DiscoveryRelationship.SolutionMembership &&
                !manifests.Contains(edge.To)) continue;
            Attach(from, target, edge);
        }

        var workspacePatterns = _evidence.WorkspacePatterns.ToLookup(pattern => pattern.Folder, pattern => pattern.Pattern, Paths);
        foreach (var candidate in candidates.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!components.TryGetValue(candidate.Folder.Path, out var observed)) continue;
            var isNode = observed.Any(unit => unit.Technology is "Node" or "Next.js");
            var isNative = observed.Any(unit => unit.Technology is "Gradle" or "Xcode");
            if (!isNode && !isNative) continue;
            foreach (var parent in FolderInventory.Ancestors(candidate.Folder.Parent))
            {
                if (!candidates.ContainsKey(parent.Path)) continue;
                var relative = Path.GetRelativePath(parent.Path, candidate.Folder.Path);
                if (isNode && IsWorkspaceMember(relative, workspacePatterns[parent.Path]))
                {
                    Attach(parent.Path, candidate.Folder.Path, new(parent.Path, candidate.Folder.Path, DiscoveryRelationship.WorkspaceMembership));
                    break;
                }
                if (isNative && components.TryGetValue(parent.Path, out var parentComponents) &&
                    parentComponents.Any(unit => unit.Technology == "Flutter") &&
                    relative.Split(Path.DirectorySeparatorChar)[0].ToLowerInvariant() is "android" or "ios")
                {
                    Attach(parent.Path, candidate.Folder.Path, new(parent.Path, candidate.Folder.Path, DiscoveryRelationship.NativePlatform));
                    break;
                }
            }
        }

        var gitCommon = new Dictionary<string, Candidate>(Paths);
        foreach (var candidate in candidates.Values.Where(candidate => ReferenceEquals(candidate.Anchor, candidate.Folder)))
        {
            token.ThrowIfCancellationRequested();
            if (candidate.Barrier is not null || candidate.Folder.Git?.CommonDirectory is not { } common) continue;
            if (gitCommon.TryGetValue(common, out var other))
            {
                GroupNode.Join(owners[other.Anchor], owners[candidate.Anchor]);
                links.Add(new(other.Folder.Path, candidate.Folder.Path, DiscoveryRelationship.SharedGitDirectory));
            }
            else gitCommon.Add(common, candidate);
        }

        var groups = new Dictionary<GroupNode, List<Candidate>>();
        foreach (var candidate in candidates.Values)
        {
            token.ThrowIfCancellationRequested();
            var owner = owners[candidate.Anchor].Root;
            var correction = candidate.Folder.Override is { Correction: DiscoveryCorrection.Associate }
                ? candidate.Folder.Override : owner.Anchor.Override is { Correction: DiscoveryCorrection.Merge } ? owner.Anchor.Override : null;
            if (correction?.ProjectPath is { } target &&
                ProjectPathResolver.TryNormalizeProjectPath(target, out var normalizedTarget) &&
                candidates.TryGetValue(normalizedTarget, out var destination) &&
                destination.Folder.Override?.Correction is not (DiscoveryCorrection.Associate or DiscoveryCorrection.Merge))
                owner = owners[destination.Anchor].Root;
            if (!groups.TryGetValue(owner, out var group)) groups.Add(owner, group = []);
            group.Add(candidate);
        }

        var projects = ImmutableArray.CreateBuilder<Project>();
        var logical = ImmutableArray.CreateBuilder<LogicalProject>();
        var technologies = ImmutableArray.CreateBuilder<ProjectTechnology>();
        var probes = ImmutableArray.CreateBuilder<ArtifactProbe>();
        var workspaces = new Dictionary<string, Workspace>(Paths);
        var resolvedGroups = new Dictionary<FolderFacts, ProjectProjection>();
        foreach (var (owner, members) in groups.OrderBy(pair => pair.Key.Anchor.Path, Paths))
        {
            token.ThrowIfCancellationRequested();
            var anchor = owner.Anchor;
            var linked = members.Select(member => member.Anchor.Git).FirstOrDefault(copy => copy?.Linked == true);
            if (linked is not null && owner.Anchor.Git is not null && linked.PrimaryPath is { } primary &&
                inventory.Folders.TryGetValue(primary, out var main) && members.Any(member => member.Anchor == main)) anchor = main;
            var primaryBelongsToAnotherGroup = linked?.PrimaryPath is { } mainPath &&
                candidates.ContainsKey(mainPath) && !members.Any(member => Paths.Equals(member.Anchor.Path, mainPath));
            var key = linked is not null && owner.Anchor.Git is not null && rootEvidence.GetValueOrDefault(anchor) is null &&
                !primaryBelongsToAnotherGroup ? linked.PrimaryPath ?? linked.CommonDirectory! : anchor.Path;
            var workspace = WorkspaceFor(anchor.Repository ?? inventory.Folders[anchor.Root.Path]);
            var project = new Project(ProjectDiscovery.IdentityForPath(key), workspace.Id, anchor.Path,
                anchor.Name.Length > 0 ? anchor.Name : "Scan root");
            projects.Add(project);
            var projection = new ProjectProjection(project, anchor, members, rootEvidence.GetValueOrDefault(anchor));
            foreach (var candidate in members) resolvedGroups[candidate.Folder] = projection;
            if (!resolvedGroups.ContainsKey(anchor)) resolvedGroups.Add(anchor, projection);
            foreach (var candidate in members)
            {
                if (!components.TryGetValue(candidate.Folder.Path, out var units)) continue;
                foreach (var unit in units.Where(unit => unit.IsBuildUnit)
                    .GroupBy(unit => unit.Technology == ".NET" ? unit.Manifest.Path : unit.Technology, Paths).Select(group => group.First()))
                {
                    var classification = ComponentKind(candidate.Folder, unit.Manifest.Name);
                    projection.Components.Add(new(candidate.Folder.Path, unit.Manifest.Path, unit.Technology, classification));
                }
                foreach (var unit in units.DistinctBy(unit => unit.Technology))
                {
                    if (projection.Technologies.Add(unit.Technology))
                        technologies.Add(new(project.Id, unit.Technology, new(unit.Manifest.Path, "Observed ecosystem manifest")));
                    if (unit.Technology == "Next.js" && projection.Technologies.Add("Node"))
                        technologies.Add(new(project.Id, "Node", new(unit.Manifest.Path, "Node manifest with Next.js dependency")));
                    probes.Add(new(project.Id, candidate.Folder.Path, unit.Technology));
                }
            }

            if (projection.Technologies.Count == 0 && anchor.Markers.Any(marker => DotNetFolderEvidence.IsSolution(marker.Name)))
                technologies.Add(new(project.Id, ".NET", new(anchor.Path, "Solution metadata")));
        }

        var activeGroups = new Dictionary<FolderFacts, ProjectProjection>();
        var containers = new HashSet<FolderFacts>();
        foreach (var (folder, projection) in resolvedGroups.Where(pair => pair.Key == pair.Value.Anchor))
            if (folder.Parent is { } parent && !resolvedGroups.ContainsKey(parent) && parent.TreeMarkers > folder.TreeMarkers)
                containers.Add(parent);

        foreach (var folder in inventory.Ordered)
        {
            token.ThrowIfCancellationRequested();
            var projection = resolvedGroups.GetValueOrDefault(folder);
            if (projection is null && folder.Parent is { } parent && folder.Git is null &&
                folder.Override?.Correction != DiscoveryCorrection.Container)
                projection = activeGroups.GetValueOrDefault(parent);
            if (projection is not null)
            {
                activeGroups[folder] = projection;
                projection.Bytes += folder.DirectBytes;
                var copy = folder.Repository is { } repo && projection.Repositories.Contains(repo)
                    ? repo : projection.Anchor.Root.Id == folder.Root.Id && ScanScope.IsSameOrDescendant(folder.Path, projection.Anchor.Path)
                        ? projection.Anchor : folder.Parent is { } copyParent && activeGroups.GetValueOrDefault(copyParent) == projection
                            ? projection.CopyFor(copyParent) : folder;
                projection.CopyPaths[folder] = copy;
                projection.CopyBytes[copy] = projection.CopyBytes.GetValueOrDefault(copy) + folder.DirectBytes;
            }
            if (folder.Decision is not null) continue;
            if (resolvedGroups.TryGetValue(folder, out var group))
            {
                var classification = ReferenceEquals(folder, group.Anchor) ? FolderClassification.ProjectRoot :
                    folder.Git?.Linked == true ? FolderClassification.LinkedWorkingCopy : ComponentKind(folder, "");
                bool ambiguous = folder.Git?.Ambiguous == true || folder.Repository is null && folder.Parent is { } ownerFolder &&
                    activeGroups.TryGetValue(ownerFolder, out var owner) && !ReferenceEquals(owner, group) && group.ExplicitEvidence is null;
                folder.Decision = new(folder.Path, classification, group.ExplicitEvidence ?? folder.Git?.Evidence ??
                    (ambiguous ? "Nested manifest without a verified relationship" : "Observed project boundary or component"), ambiguous);
            }
            else if (containers.Contains(folder))
                folder.Decision = new(folder.Path, FolderClassification.ProjectContainer, "Contains separately discovered projects");
        }

        foreach (var projection in resolvedGroups.Values.Distinct().OrderBy(group => group.Project.Path, Paths))
        {
            token.ThrowIfCancellationRequested();
            var anchor = projection.Anchor;
            var evidence = projection.Members.Select(member => member.Folder.Decision?.Evidence)
                .OfType<string>().Distinct(StringComparer.Ordinal).ToImmutableArray();
            var container = FolderInventory.Ancestors(anchor.Parent).FirstOrDefault(parent =>
                parent.Decision?.Classification == FolderClassification.ProjectContainer);
            logical.Add(new(projection.Project.Id, anchor.Root.Id, container?.Path,
                projection.CopyBytes.OrderBy(pair => pair.Key.Path, Paths).Select(pair => new WorkingCopy(pair.Key.Path,
                    pair.Key.Git?.Linked == true, pair.Value, pair.Key.Git?.Evidence ?? "Observed directory")).ToImmutableArray(),
                projection.Components.ToImmutableArray(), evidence,
                projection.Members.Any(member => member.Folder.Decision?.Ambiguous == true), projection.Bytes));
        }

        Probes = probes.ToImmutable();
        return new DiscoveryResult(workspaces.Values.ToImmutableArray(), projects.ToImmutable(), technologies.ToImmutable(), [])
        {
            LogicalProjects = logical.ToImmutable(),
            Relationships = links.Distinct().ToImmutableArray(),
            FolderDecisions = inventory.Ordered.Where(folder => folder.Decision is not null &&
                    (folder.Parent?.Decision?.Classification != folder.Decision.Classification ||
                        folder.Parent.Decision.Evidence != folder.Decision.Evidence || resolvedGroups.ContainsKey(folder)))
                .Select(folder => folder.Decision!).ToImmutableArray()
        };

        void Attach(string from, string to, ProjectLink edge)
        {
            if (!candidates.TryGetValue(from, out var left) || !candidates.TryGetValue(to, out var right) ||
                left.Folder.Root.Id != right.Folder.Root.Id || left.Barrier != right.Barrier ||
                left.Folder.Repository != right.Folder.Repository) return;
            GroupNode.Join(owners[left.Anchor], owners[right.Anchor], preferLeft: edge.Relationship != DiscoveryRelationship.ProjectReference);
            links.Add(edge);
        }

        Workspace WorkspaceFor(FolderFacts folder)
        {
            if (!workspaces.TryGetValue(folder.Path, out var workspace))
                workspaces.Add(folder.Path, workspace = new(ProjectDiscovery.IdentityForPath("workspace:" + folder.Path), folder.Root.Id, folder.Path));
            return workspace;
        }
    }

    private static FolderClassification ComponentKind(FolderFacts folder, string file) =>
        folder.Name.Equals("tests", StringComparison.OrdinalIgnoreCase) ||
        folder.Parent?.Name.Equals("tests", StringComparison.OrdinalIgnoreCase) == true ||
        Path.GetFileNameWithoutExtension(file).EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
            ? FolderClassification.TestComponent : folder.Parent?.Name.Equals("tools", StringComparison.OrdinalIgnoreCase) == true
                ? FolderClassification.ToolComponent : FolderClassification.SourceComponent;

    private static bool IsWorkspaceMember(string path, IEnumerable<string> patterns)
    {
        bool included = false;
        var segments = path.Split(Path.DirectorySeparatorChar);
        foreach (var pattern in patterns)
        {
            var exclude = pattern.StartsWith('!');
            var literal = exclude ? pattern[1..] : pattern;
            if (literal.StartsWith("./", StringComparison.Ordinal)) literal = literal[2..];
            var parts = literal.TrimEnd('/').Split('/');
            if (parts.Any(part => part is "" or "." or ".." || part.IndexOfAny(['\\', ':', '[', ']', '{', '}']) >= 0)) continue;
            var matches = new bool[segments.Length + 1];
            matches[0] = true;
            foreach (var part in parts)
            {
                if (part == "**")
                {
                    for (int i = 1; i < matches.Length; i++) matches[i] |= matches[i - 1];
                }
                else
                {
                    for (int i = segments.Length; i > 0; i--)
                        matches[i] = matches[i - 1] && FileSystemName.MatchesSimpleExpression(part, segments[i - 1], ignoreCase: false);
                    matches[0] = false;
                }
            }
            if (matches[^1]) included = !exclude;
        }
        return included;
    }

    private sealed record Candidate(FolderFacts Folder, FolderFacts Anchor, FolderFacts? Barrier);

    private sealed class GroupNode(FolderFacts anchor)
    {
        internal FolderFacts Anchor { get; } = anchor;
        private GroupNode? _parent;
        internal GroupNode Root
        {
            get
            {
                var current = this;
                while (current._parent is { } parent) current = parent;
                if (current != this) _parent = current;
                return current;
            }
        }

        internal static void Join(GroupNode left, GroupNode right, bool preferLeft = false)
        {
            left = left.Root;
            right = right.Root;
            if (left == right) return;
            if (preferLeft || left.Anchor.Depth < right.Anchor.Depth ||
                left.Anchor.Depth == right.Anchor.Depth && Paths.Compare(left.Anchor.Path, right.Anchor.Path) < 0)
                right._parent = left;
            else left._parent = right;
        }
    }

    private sealed class ProjectProjection(Project project, FolderFacts anchor, List<Candidate> members, string? explicitEvidence)
    {
        internal Project Project { get; } = project;
        internal FolderFacts Anchor { get; } = anchor;
        internal List<Candidate> Members { get; } = members;
        internal string? ExplicitEvidence { get; } = explicitEvidence;
        internal HashSet<string> Technologies { get; } = new(Paths);
        internal HashSet<FolderFacts> Repositories { get; } = members.Select(member => member.Folder.Repository)
            .OfType<FolderFacts>().Distinct().Where(repo => ScanScope.IsSameOrDescendant(repo.Path, anchor.Path) ||
                members.Any(member => member.Anchor == repo)).ToHashSet();
        internal List<ProjectComponent> Components { get; } = [];
        internal Dictionary<FolderFacts, FolderFacts> CopyPaths { get; } = [];
        internal Dictionary<FolderFacts, long> CopyBytes { get; } = [];
        internal long Bytes { get; set; }
        internal FolderFacts CopyFor(FolderFacts parent) => CopyPaths.GetValueOrDefault(parent, Anchor);
    }
}

internal sealed record ArtifactProbe(Guid ProjectId, string Path, string Technology);
