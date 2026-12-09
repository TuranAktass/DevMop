using System.Collections.Immutable;
using DevMop.Application.Analysis;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Safety;
using DevMop.Domain;
using DevMop.Infrastructure.LocalData;
using DevMop.Infrastructure.Intelligence;
using DevMop.Infrastructure.Persistence;
using DevMop.Infrastructure.Processes;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Providers.GlobalCaches;

namespace DevMop.Desktop;

public sealed record WorkspaceSettings(ImmutableArray<ScanRoot> Roots, ImmutableArray<ExclusionRule> Exclusions,
    AppSettings AppSettings);
public sealed record DesktopScan(ScanScope Scope, ScanRunResult Result, ApplicationErrorCode? HistoryError)
{
    public ApplicationErrorCode? ModelError { get; init; }
    public ImmutableDictionary<string, DiagnosticArtifactAssessment> ArtifactAssessments { get; init; } =
        ImmutableDictionary.Create<string, DiagnosticArtifactAssessment>(StringComparer.OrdinalIgnoreCase);
}
public sealed record CandidateDetail(ArtifactProposal Proposal, SafetyAssessment Safety, StorageAggregation? Storage);
public sealed record ProjectDetail(StorageAggregation? Storage, ImmutableArray<CandidateDetail> Candidates);

/// <summary>Composes the shared application services for the desktop host.</summary>
public sealed partial class DesktopWorkspace
{
    private readonly WindowsFileSystemReader _fileSystem = new();
    private readonly string _stateDirectory;
    private readonly SqliteStore _store;
    private readonly LocalSettingsStore _settings;
    private readonly GlobalCacheEnvironment _cacheEnvironment;

    public DesktopWorkspace(string stateDirectory, GlobalCacheEnvironment? cacheEnvironment = null)
    {
        _stateDirectory = Path.GetFullPath(stateDirectory);
        _store = new SqliteStore(_stateDirectory);
        _settings = new LocalSettingsStore(_stateDirectory);
        _cacheEnvironment = cacheEnvironment ?? GlobalCacheEnvironmentReader.Read();
    }

    public async Task<Outcome<WorkspaceSettings>> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        var roots = await _store.ListRootsAsync(cancellationToken);
        if (!roots.IsSuccess) return Outcome<WorkspaceSettings>.Failure(roots.Error!.Code);
        var exclusions = await _store.ListExclusionsAsync(cancellationToken);
        if (!exclusions.IsSuccess) return Outcome<WorkspaceSettings>.Failure(exclusions.Error!.Code);
        var local = await _settings.LoadAsync(cancellationToken);
        return local.IsSuccess ? Outcome<WorkspaceSettings>.Success(new(roots.Value, exclusions.Value, local.Value!))
            : Outcome<WorkspaceSettings>.Failure(local.Error!.Code);
    }

    public async Task<Outcome<ScanRoot>> AddRootAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return Outcome<ScanRoot>.Failure(ApplicationErrorCode.InvalidInput);
        var root = new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow);
        var scope = await Task.Run(async () => await new ScanRootResolver(_fileSystem).ResolveAsync(
            [root], [StateExclusion()], cancellationToken), cancellationToken);
        if (!scope.IsSuccess) return Outcome<ScanRoot>.Failure(scope.Error!.Code);
        if (scope.Value!.Roots.Length == 0) return Outcome<ScanRoot>.Failure(ApplicationErrorCode.SafetyBlocked);
        var canonical = scope.Value.Roots[0].Path;
        var roots = await _store.ListRootsAsync(cancellationToken);
        if (!roots.IsSuccess) return Outcome<ScanRoot>.Failure(roots.Error!.Code);
        var prior = roots.Value.FirstOrDefault(entry => entry.Path.Equals(canonical, StringComparison.OrdinalIgnoreCase));
        root = prior is null ? new ScanRoot(root.Id, canonical, root.CreatedUtc)
            : new ScanRoot(prior.Id, prior.Path, prior.CreatedUtc);
        return await _store.SaveRootAsync(root, cancellationToken);
    }

    public ValueTask<Outcome<ScanRoot>> RemoveRootAsync(ScanRoot root, CancellationToken cancellationToken = default) =>
        _store.SaveRootAsync(new ScanRoot(root.Id, root.Path, root.CreatedUtc, isEnabled: false), cancellationToken);

    public async Task<Outcome<bool>> SaveSettingsAsync(long minimumBytes, IEnumerable<string> exclusionPaths,
        CancellationToken cancellationToken = default)
    {
        if (minimumBytes <= 0) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        var exclusions = exclusionPaths.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => new ExclusionRule(Guid.NewGuid(), path, ExclusionScope.Both)).ToImmutableArray();
        if (!ProtectedDescendantPolicy.Create(_fileSystem, exclusions, cancellationToken).IsSuccess)
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        var resolved = await new ScanRootResolver(_fileSystem).ResolveAsync([], exclusions, cancellationToken);
        if (!resolved.IsSuccess) return Outcome<bool>.Failure(resolved.Error!.Code);
        var saved = await _store.ReplaceExclusionsAsync(exclusions, cancellationToken);
        if (!saved.IsSuccess) return saved;
        var settings = await _settings.SaveAsync(new AppSettings(minimumBytes), cancellationToken);
        return settings.IsSuccess ? Outcome<bool>.Success(true) : Outcome<bool>.Failure(settings.Error!.Code);
    }

    public async Task<Outcome<DesktopScan>> ScanAsync(IProgress<ScanProgress> progress, CancellationToken cancellationToken,
        string? suggestionModelPath = null)
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        if (!settings.IsSuccess) return Outcome<DesktopScan>.Failure(settings.Error!.Code);
        var scope = await Task.Run(async () => await new ScanRootResolver(_fileSystem).ResolveForScanAsync(
            settings.Value!.Roots, settings.Value.Exclusions.Add(StateExclusion()), cancellationToken), cancellationToken);
        if (!scope.IsSuccess) return Outcome<DesktopScan>.Failure(scope.Error!.Code);
        if (scope.Value!.Roots.IsEmpty && scope.Value.RootIssues.IsEmpty) return Outcome<DesktopScan>.Failure(ApplicationErrorCode.MissingPath);
        var providers = EcosystemProviderCatalog.Create(scope.Value, cancellationToken);
        if (!providers.IsSuccess) return Outcome<DesktopScan>.Failure(providers.Error!.Code);
        var options = await _store.ReadDiscoveryPreferencesAsync(cancellationToken);
        if (!options.IsSuccess) return Outcome<DesktopScan>.Failure(options.Error!.Code);
        var loaded = string.IsNullOrWhiteSpace(suggestionModelPath) ? null :
            await LinearFolderModel.LoadAsync(suggestionModelPath, cancellationToken);
        var result = await new ScanSessionRunner(_fileSystem).RunWithDiscoveryAsync(scope.Value, providers.Value!,
            options.Value! with { SuggestionEngine = loaded?.Value }, progress, cancellationToken);
        var saved = await _store.SaveScanSummaryAsync(result, scope.Value.Roots.Length + scope.Value.RootIssues.Length, CancellationToken.None);
        return Outcome<DesktopScan>.Success(new(scope.Value, result, saved.Error?.Code) { ModelError = loaded?.Error?.Code });
    }

    public ValueTask<Outcome<DiscoveryOptions>> ReadDiscoveryPreferencesAsync(CancellationToken token) => _store.ReadDiscoveryPreferencesAsync(token);
    public ValueTask<Outcome<bool>> SaveDiscoveryModeAsync(string path, DiscoveryMode mode, CancellationToken token) =>
        _store.SaveDiscoveryModeAsync(path, mode, token);
    public ValueTask<Outcome<bool>> SaveDiscoveryOverrideAsync(DiscoveryOverride correction, CancellationToken token) =>
        _store.SaveDiscoveryOverrideAsync(correction, token);

    public Task<Outcome<ProjectDetail>> InspectProjectAsync(DesktopScan scan, Project project,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        if (!settings.IsSuccess) return Outcome<ProjectDetail>.Failure(settings.Error!.Code);
        var safety = BuildCleanupServices(settings.Value!, cancellationToken);
        if (!safety.IsSuccess) return Outcome<ProjectDetail>.Failure(safety.Error!.Code);
        var logical = scan.Result.Discovery.LogicalProjects.FirstOrDefault(group => group.ProjectId == project.Id);
        var metrics = logical is null ? await MeasureAsync(project.Path, scan.Scope, cancellationToken) : null;
        var candidates = ImmutableArray.CreateBuilder<CandidateDetail>();
        foreach (var proposal in scan.Result.Proposals.Where(proposal => proposal.ProjectId == project.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var assessment = await safety.Value!.Evaluator.AssessAsync(proposal, cancellationToken);
            var disposition = assessment.IsSuccess ? assessment.Value! : new SafetyAssessment(SafetyDisposition.Blocked,
                [new SafetyFinding(assessment.Error!.Code.ToString(), SafetyDisposition.Blocked, RiskLevel.High)]);
            var measured = await MeasureAsync(proposal.Path, scan.Scope, cancellationToken);
            candidates.Add(new CandidateDetail(proposal, disposition, measured.Value));
        }
        return Outcome<ProjectDetail>.Success(new ProjectDetail(metrics?.Value, candidates.ToImmutable()));
    }, cancellationToken);

    public Task<Outcome<PreparedCleanupPlan>> ReviewAsync(ImmutableArray<CleanupSelection> selections,
        CleanupAction action, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        if (!settings.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(settings.Error!.Code);
        var services = BuildCleanupServices(settings.Value!, cancellationToken);
        if (!services.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(services.Error!.Code);
        var prepared = await services.Value!.Builder.PrepareAsync(selections, action, cancellationToken);
        if (!prepared.IsSuccess) return prepared;
        var plan = prepared.Value!;
        if (plan.Action == CleanupAction.Recycle && plan.Targets.Any(target => target.Snapshot.Entry.Kind != FileSystemEntryKind.File))
            return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.Unsupported);
        var receipt = CleanupPlanReceipt.Create(plan, ActivePaths(settings.Value!), CleanupExclusions(settings.Value!)
            .Select(rule => rule.Pattern).ToImmutableArray());
        var saved = await _store.SaveReceiptAsync(receipt, cancellationToken);
        return saved.IsSuccess ? prepared : Outcome<PreparedCleanupPlan>.Failure(saved.Error!.Code);
    }, cancellationToken);

    public Task<Outcome<OperationExecution>> ApplyAsync(PreparedCleanupPlan plan, string acknowledgedHash,
        CancellationToken cancellationToken, IProgress<CleanupExecutionProgress>? progress = null) => Task.Run(async () =>
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        if (!settings.IsSuccess) return Outcome<OperationExecution>.Failure(settings.Error!.Code);
        var services = BuildCleanupServices(settings.Value!, cancellationToken);
        if (!services.IsSuccess) return Outcome<OperationExecution>.Failure(services.Error!.Code);
        var reviewed = services.Value!.Approvals.Approve(plan, plan.Id, acknowledgedHash, cancellationToken);
        if (!reviewed.IsSuccess) return Outcome<OperationExecution>.Failure(reviewed.Error!.Code);
        var reconciled = await _store.ReconcileInterruptedAsync(services.Value.Lock, cancellationToken);
        if (!reconciled.IsSuccess) return Outcome<OperationExecution>.Failure(reconciled.Error!.Code);
        return await services.Value.Executor.ExecuteAsync(reviewed.Value!, cancellationToken, progress);
    }, cancellationToken);

    public ValueTask<Outcome<int>> ReconcileAsync(CancellationToken cancellationToken = default) =>
        _store.ReconcileInterruptedAsync(new WindowsOperationLock(_stateDirectory), cancellationToken);

    public ValueTask<Outcome<WorkspaceHistory>> ReadHistoryAsync(CancellationToken cancellationToken = default) =>
        _store.ReadHistoryAsync(cancellationToken: cancellationToken);

    public ValueTask<Outcome<OperationExecution>> ReadOperationAsync(Guid id, CancellationToken cancellationToken = default) =>
        _store.GetOperationAsync(id, cancellationToken);

    public ValueTask<Outcome<ImmutableArray<OperationIssue>>> ReadOperationIssuesAsync(Guid id,
        CancellationToken cancellationToken = default) => _store.ReadOperationIssuesAsync(id, cancellationToken);

    public Task<CacheDiscoveryResult> DiscoverCachesAsync(CancellationToken cancellationToken) => Task.Run(async () =>
        await new GlobalCacheDiscovery(_fileSystem).DiscoverAsync(GlobalCacheCatalog.Create(), _cacheEnvironment, cancellationToken),
        cancellationToken);

    public Task<Outcome<GlobalCacheAnalysis>> InspectCacheAsync(GlobalCacheLocation cache,
        CancellationToken cancellationToken) => Task.Run(async () =>
        await new GlobalCacheAnalyzer(_fileSystem).AnalyzeAsync(cache, cancellationToken), cancellationToken);

    public Task<ImmutableArray<LargeFileObservation>> FindLargeAsync(DesktopScan scan, CacheDiscoveryResult caches,
        long threshold, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var paths = caches.Locations.Select(location => location.Path).Concat(scan.Result.Proposals
            .Where(proposal => proposal.Kind is ArtifactKind.DependencyCache or ArtifactKind.ToolCache).Select(proposal => proposal.Path));
        var result = ImmutableArray.CreateBuilder<LargeFileObservation>();
        await foreach (var item in new LargeFileAnalyzer(_fileSystem).ScanAsync(scan.Scope, paths, threshold, cancellationToken))
        {
            if (item.IsSuccess) result.Add(item.Value!);
            if (result.Count >= 2000) break;
        }
        return result.OrderByDescending(item => item.Size.LogicalBytes).ToImmutableArray();
    }, cancellationToken);

    private ValueTask<Outcome<StorageAggregation>> MeasureAsync(string path, ScanScope scope,
        CancellationToken cancellationToken) => StorageAggregator.AggregateAsync(
            new SafeDirectoryWalker(_fileSystem).WalkAsync(path, isExcluded: entry => scope.IsExcluded(entry) ||
                Path.GetFileName(entry).Equals(".git", StringComparison.OrdinalIgnoreCase),
                cancellationToken: cancellationToken), cancellationToken);

    private Outcome<CleanupServices> BuildCleanupServices(WorkspaceSettings settings, CancellationToken cancellationToken)
    {
        var boundary = CleanupPathBoundary.Create(ActivePaths(settings), cancellationToken);
        if (!boundary.IsSuccess) return Outcome<CleanupServices>.Failure(boundary.Error!.Code);
        var paths = boundary.Value!;
        var policy = ProtectedDescendantPolicy.Create(_fileSystem, CleanupExclusions(settings), cancellationToken);
        if (!policy.IsSuccess) return Outcome<CleanupServices>.Failure(policy.Error!.Code);
        var identities = new CleanupIdentityValidator(_fileSystem);
        var git = new GitIndexProtection(_fileSystem, _fileSystem);
        var evaluator = new CleanupSafetyEvaluator(paths, identities, git, policy.Value!);
        var members = new CleanupMembershipReader(_fileSystem);
        var clock = TimeProvider.System;
        var builder = new CleanupPlanBuilder(paths, identities, members, evaluator, clock);
        var approvals = new CleanupPlanApprovalService(paths, identities, members, evaluator, clock);
        var mutationLock = new WindowsOperationLock(_stateDirectory);
        var executor = new CleanupExecutor(mutationLock, _store, approvals, paths, identities, git,
            new WindowsApprovedEntryRemover(), clock, new WindowsRecycleBinRemover());
        return Outcome<CleanupServices>.Success(new(builder, approvals, evaluator, mutationLock, executor));
    }

    private ExclusionRule StateExclusion() => new(Guid.NewGuid(), _stateDirectory, ExclusionScope.Both);
    private ImmutableArray<ExclusionRule> CleanupExclusions(WorkspaceSettings settings) => settings.Exclusions.Add(StateExclusion());
    private static ImmutableArray<string> ActivePaths(WorkspaceSettings settings) =>
        settings.Roots.Where(root => root.IsEnabled).Select(root => root.Path).ToImmutableArray();

    private sealed record CleanupServices(CleanupPlanBuilder Builder, CleanupPlanApprovalService Approvals,
        CleanupSafetyEvaluator Evaluator, WindowsOperationLock Lock, CleanupExecutor Executor);
}
