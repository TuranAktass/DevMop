using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public enum DiscoveryMode { SmartDiscovery, DirectChildFolders, GitRepositories, SingleProject }
public enum FolderClassification
{
    Unknown, ProjectRoot, ProjectContainer, SourceComponent, TestComponent, ToolComponent,
    DependencyDirectory, BuildOutput, GeneratedOutput, BenchmarkFixture, LinkedWorkingCopy, UserData
}

public enum DiscoveryCorrection { ProjectRoot, Container, GeneratedOutput, Ignore, Associate, RejectSuggestion, Merge }
public enum DiscoveryRelationship { SharedGitDirectory, SolutionMembership, ProjectReference, WorkspaceMembership, NativePlatform }
public enum ScanIssueKind { ExpectedSkip, UserExclusion, ProtectedEntry, UnsupportedEntry, PermissionDenied, MissingPath, Failure, CoverageIncomplete, MetadataInvalid }

public sealed record DiscoveryOverride(string Path, DiscoveryCorrection Correction, string? ProjectPath = null);

public sealed record DiscoveryOptions
{
    public DiscoveryMode DefaultMode { get; init; } = DiscoveryMode.SmartDiscovery;
    public ImmutableArray<DiscoveryRootMode> RootModes { get; init; } = [];
    public ImmutableArray<DiscoveryOverride> Overrides { get; init; } = [];
    public bool CollectFeatures { get; init; }
    public bool CollectReviewIndex { get; init; }
    public IFolderSuggestionEngine? SuggestionEngine { get; init; }
    public IRelationshipSuggestionEngine? RelationshipEngine { get; init; }
}

public sealed record DiscoveryRootMode(string Path, DiscoveryMode Mode);
public sealed record ScanIssue(string Path, ApplicationErrorCode? Code, ScanIssueKind Kind, string? Reason = null);
public sealed record FolderDecision(string Path, FolderClassification Classification, string Evidence, bool Ambiguous = false);
public sealed record ProjectComponent(string Path, string ManifestPath, string Technology, FolderClassification Classification)
{
    public Guid PhysicalProjectId => ProjectDiscovery.IdentityForPath(Path);
}
public sealed record WorkingCopy(string Path, bool Linked, long LogicalBytes, string Evidence);
public sealed record ProjectLink(string From, string To, DiscoveryRelationship Relationship);

public sealed record LogicalProject(Guid ProjectId, Guid ScanRootId, string? ContainerPath,
    ImmutableArray<WorkingCopy> WorkingCopies, ImmutableArray<ProjectComponent> Components,
    ImmutableArray<string> Evidence, bool Ambiguous, long LogicalBytes);

public sealed record ScanMetrics(double TotalMilliseconds, double EnumerationMilliseconds, double MetadataMilliseconds,
    double StorageAggregationMilliseconds, double TechnologyDetectionMilliseconds, double ProjectGroupingMilliseconds,
    double ArtifactAnalysisMilliseconds, long DirectoryCount, long FileCount, long MetadataCalls,
    long DirectoryEnumerations, int RepeatedRootTraversals, long ProcessPeakWorkingSetBytes, long ProcessAllocatedBytes)
{
    public double FilesPerSecond => TotalMilliseconds > 0 ? FileCount * 1000 / TotalMilliseconds : 0;
    public double DirectoriesPerSecond => TotalMilliseconds > 0 ? DirectoryCount * 1000 / TotalMilliseconds : 0;
}

public interface IFolderSuggestionEngine
{
    string ModelVersion { get; }
    FolderPrediction? Predict(ImmutableArray<float> features);
}

public sealed record FolderPrediction(FolderClassification Label, float Score, float Margin);
public interface IRelationshipSuggestionEngine
{
    float MinimumScore { get; }
    float? Score(RelationshipFeatures features);
}

public sealed record RelationshipFeatures(int SchemaVersion, int FolderDistance, bool SharedScanRoot,
    bool SharedTechnology, int ComponentCountDifference);

public sealed record RelationshipSuggestion(Guid ProjectId, Guid NearbyProjectId, float Score, string Evidence);
public sealed record FolderSuggestion(string SampleId, FolderClassification Baseline, FolderPrediction? Prediction)
{
    public bool Disagrees => Prediction is { } prediction && prediction.Label != Baseline;
}

public sealed record FolderSample(int FeatureSchemaVersion, string SampleId, string GroupId,
    ImmutableArray<float> Features, FolderClassification Baseline, FolderClassification? Label = null,
    string Provenance = "unlabeled", int DatasetVersion = 1, string LabelVerification = "unverified",
    bool LegacyProject = false);

/// <summary>Read-only discovery providers can identify bounded, explicit relationships from observed files.</summary>
internal interface IFolderEvidenceProvider
{
    bool Matches(string name);
    ValueTask InspectAsync(FolderEvidenceContext context, ManifestObservation manifest, CancellationToken token);
}

internal sealed record ManifestObservation(string Path, string Name, string Folder, long Length);
internal sealed record ComponentObservation(ManifestObservation Manifest, string Technology, bool IsBuildUnit);
internal sealed record WorkspacePattern(string Folder, string Pattern);
internal sealed class FolderFacts(string path, string name, FolderFacts? parent, ResolvedScanRoot root)
{
    internal string Path { get; } = path;
    internal string Name { get; } = name;
    internal FolderFacts? Parent { get; } = parent;
    internal ResolvedScanRoot Root { get; } = root;
    internal int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
    internal List<FolderFacts> Children { get; } = [];
    internal List<ManifestObservation> Markers { get; } = [];
    internal FileSystemEntry? GitMarker { get; set; }
    internal GitWorkingCopy? Git { get; set; }
    internal FolderFacts? Repository { get; set; }
    internal long FileCount { get; set; }
    internal long SourceFiles { get; set; }
    internal long DirectBytes { get; set; }
    internal long TotalBytes { get; set; }
    internal long TreeFiles { get; set; }
    internal int Descendants { get; set; }
    internal int TreeMarkers { get; set; }
    internal bool HasDistributionMarker { get; set; }
    internal bool HasBrowserMetadata { get; set; }
    internal bool FixtureContext { get; set; }
    internal FolderDecision? Decision { get; set; }
    internal DiscoveryOverride? Override { get; set; }
    internal bool SuggestionRejected { get; set; }
}

internal sealed record GitWorkingCopy(string? CommonDirectory, string? PrimaryPath, bool Linked, string Evidence, bool Ambiguous);
