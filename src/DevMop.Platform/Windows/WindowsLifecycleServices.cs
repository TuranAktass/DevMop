using System.Collections.Immutable;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Lifecycle;
using DevMop.Application.Recovery;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Platform.Windows;

public sealed class WindowsLifecycleServices(string stateDirectory, ILifecycleStore store, IOperationJournal journal,
    WindowsRecoveryServices recovery, Func<ScanScope, CancellationToken, Outcome<ProviderRegistry>> providers,
    Func<CancellationToken, ValueTask<Outcome<ImmutableArray<ExclusionRule>>>> exclusions)
{
    private readonly WindowsFileSystemReader _files = new();

    public async ValueTask<Outcome<LifecycleReview>> PlanHibernateAsync(Guid projectId, string root,
        ModelSourceReference? source = null, CancellationToken cancellationToken = default)
    {
        var scope = await OpenScopeAsync(root, cancellationToken);
        if (!scope.IsSuccess) return Fail<LifecycleReview>(scope.Error!);
        var context = scope.Value!;
        root = context.Scope.Roots[0].Path;
        if (ProjectDiscovery.IdentityForPath(root) != projectId) return Invalid<LifecycleReview>();
        var prior = await ReadStateAsync(projectId, cancellationToken);
        if (!prior.IsSuccess) return Fail<LifecycleReview>(prior.Error!);
        if (prior.Value!.Status != ProjectLifecycleStatus.Active)
            return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.Conflict);
        var match = await ScanProjectAsync(context.Scope, projectId, cancellationToken);
        if (!match.IsSuccess) return Fail<LifecycleReview>(match.Error!);

        PreparedCleanupPlan cleanup;
        Guid? manifestId = null;
        if (source is not null)
        {
            var service = recovery.CreateModelCleanup(root, context.Exclusions, cancellationToken);
            if (!service.IsSuccess) return Fail<LifecycleReview>(service.Error!);
            var model = await service.Value!.PrepareAsync(projectId, root, source, cancellationToken);
            if (!model.IsSuccess) return Fail<LifecycleReview>(model.Error!);
            cleanup = model.Value!.Plan;
            manifestId = model.Value.Manifest.Id;
        }
        else
        {
            if (match.Value!.Recipes.IsEmpty) return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.Unsupported);
            var service = CreateCleanup(root, context.Exclusions, cancellationToken);
            if (!service.IsSuccess) return Fail<LifecycleReview>(service.Error!);
            var selections = new List<CleanupSelection>();
            foreach (var proposal in match.Value.Proposals)
            {
                var assessment = await service.Value!.Safety.AssessAsync(proposal, cancellationToken);
                if (assessment.IsSuccess && assessment.Value!.Disposition == SafetyDisposition.Eligible)
                    selections.Add(new CleanupSelection(Guid.NewGuid(), proposal));
            }
            if (selections.Count == 0) return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.SafetyBlocked);
            var plan = await service.Value!.Builder.PrepareAsync(selections, CleanupAction.PermanentlyDelete, cancellationToken);
            if (!plan.IsSuccess) return Fail<LifecycleReview>(plan.Error!);
            cleanup = plan.Value!;
        }

        var review = new LifecycleReview(projectId, root, LifecycleOperationKind.Hibernate, match.Value!.Recipes,
            cleanup.Targets.Select(target => new LifecycleArtifact(target.Snapshot.Entry.Path, target.Snapshot.Entry.Kind)).ToImmutableArray(),
            cleanup.Targets.SelectMany(target => target.Descendants.Select(member => member.Path).Prepend(target.Snapshot.Entry.Path)).ToImmutableArray(),
            CleanupPlanReceipt.Create(cleanup, [root], []), manifestId, null, null);
        return await SaveReviewAsync(review, cancellationToken);
    }

    public async ValueTask<Outcome<LifecycleReview>> PlanWakeUpAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var state = await ReadStateAsync(projectId, cancellationToken);
        if (!state.IsSuccess) return Fail<LifecycleReview>(state.Error!);
        if (state.Value!.Status is not (ProjectLifecycleStatus.Hibernated or ProjectLifecycleStatus.Partial) ||
            state.Value.LastHibernate?.Review is not { ManifestId: { } manifestId } review)
            return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.Unsupported);
        var scope = await OpenScopeAsync(review.ProjectRoot, cancellationToken);
        if (!scope.IsSuccess) return Fail<LifecycleReview>(scope.Error!);
        if (review.Artifacts.Any(artifact => scope.Value!.Policy.IntersectsExclusions(artifact.Destination, cancellationToken)))
            return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.SafetyBlocked);
        var manifest = await recovery.ReadForRestoreAsync(manifestId, review.ProjectRoot, cancellationToken);
        if (!manifest.IsSuccess) return Fail<LifecycleReview>(manifest.Error!);
        var restore = await recovery.CreateRestorePlanner().PrepareAsync(manifest.Value!, review.ProjectRoot, cancellationToken);
        if (!restore.IsSuccess) return Fail<LifecycleReview>(restore.Error!);
        return await SaveReviewAsync(new LifecycleReview(projectId, review.ProjectRoot, LifecycleOperationKind.WakeUp,
            review.Recipes, review.Artifacts, restore.Value!.Targets.Select(target => target.Destination).ToImmutableArray(),
            null, manifestId, RestorePlanReceipt.Create(restore.Value, review.ProjectRoot), review.Id),
            cancellationToken);
    }

    public async ValueTask<Outcome<OperationExecution>> ApplyAsync(Guid id, string hash, LifecycleOperationKind kind,
        CancellationToken cancellationToken = default)
    {
        var stored = await store.GetLifecycleReviewAsync(id, cancellationToken);
        if (!stored.IsSuccess) return Fail<OperationExecution>(stored.Error!);
        var review = stored.Value!;
        if (review.Kind != kind || !review.ContentHash.Equals(hash, StringComparison.OrdinalIgnoreCase))
            return Outcome<OperationExecution>.Failure(ApplicationErrorCode.Conflict);
        if (DateTimeOffset.UtcNow >= review.ExpiresUtc) return Outcome<OperationExecution>.Failure(ApplicationErrorCode.StaleState);
        var scope = await OpenScopeAsync(review.ProjectRoot, cancellationToken);
        if (!scope.IsSuccess) return Fail<OperationExecution>(scope.Error!);
        var currentExclusions = scope.Value!.Exclusions;
        if (review.Artifacts.Any(artifact => scope.Value.Policy.IntersectsExclusions(artifact.Destination, cancellationToken)))
            return Outcome<OperationExecution>.Failure(ApplicationErrorCode.SafetyBlocked);
        var current = await ReadStateAsync(review.ProjectId, cancellationToken);
        if (!current.IsSuccess) return Fail<OperationExecution>(current.Error!);
        var guarded = new LifecycleLock(new WindowsOperationLock(stateDirectory), this, review.ProjectId,
            current.Value!.LastHibernate?.Review.Id, current.Value.LastRestore?.Review.Id);

        if (kind == LifecycleOperationKind.WakeUp)
        {
            if (current.Value!.LastHibernate?.Review.Id != review.HibernateId ||
                current.Value.Status is not (ProjectLifecycleStatus.Hibernated or ProjectLifecycleStatus.Partial))
                return Outcome<OperationExecution>.Failure(ApplicationErrorCode.StaleState);
            var manifest = await recovery.ReadForRestoreAsync(review.ManifestId!.Value, review.ProjectRoot, cancellationToken);
            if (!manifest.IsSuccess) return Fail<OperationExecution>(manifest.Error!);
            var rebuilt = await recovery.CreateRestorePlanner().RebuildAsync(manifest.Value!, review.Restore!, cancellationToken);
            if (!rebuilt.IsSuccess) return Fail<OperationExecution>(rebuilt.Error!);
            return await recovery.CreateRestoreExecutor(guarded).ExecuteAsync(rebuilt.Value!, id, rebuilt.Value!.ContentHash, cancellationToken);
        }

        if (current.Value!.Status != ProjectLifecycleStatus.Active) return Outcome<OperationExecution>.Failure(ApplicationErrorCode.StaleState);
        var recipes = await new DependencyRecipePlanner(scope.Value.Scope, _files).PrepareAsync(
            new ProjectDescriptor(review.ProjectId, review.ProjectRoot), review.Recipes.Select(recipe => recipe.Technology), cancellationToken);
        if (!recipes.IsSuccess) return Fail<OperationExecution>(recipes.Error!);
        if (!recipes.Value.SelectMany(recipe => recipe.Inputs).SequenceEqual(review.Recipes.SelectMany(recipe => recipe.Inputs)))
            return Outcome<OperationExecution>.Failure(ApplicationErrorCode.StaleState);
        if (review.ManifestId is { } manifestId)
        {
            var manifest = await recovery.ReadForRestoreAsync(manifestId, review.ProjectRoot, cancellationToken);
            if (!manifest.IsSuccess) return Fail<OperationExecution>(manifest.Error!);
            var service = recovery.CreateModelCleanup(review.ProjectRoot, currentExclusions, cancellationToken, guarded);
            if (!service.IsSuccess) return Fail<OperationExecution>(service.Error!);
            var rebuilt = await service.Value!.RebuildAsync(new ModelCleanupReceipt(manifestId, review.Cleanup!), manifest.Value!, cancellationToken);
            if (!rebuilt.IsSuccess) return Fail<OperationExecution>(rebuilt.Error!);
            return await service.Value.ExecuteAsync(rebuilt.Value!, id, rebuilt.Value!.Plan.ContentHash, cancellationToken);
        }
        var cleanup = CreateCleanup(review.ProjectRoot, currentExclusions, cancellationToken, guarded);
        if (!cleanup.IsSuccess) return Fail<OperationExecution>(cleanup.Error!);
        var plan = await cleanup.Value!.Builder.RebuildAsync(review.Cleanup!, cancellationToken);
        if (!plan.IsSuccess) return Fail<OperationExecution>(plan.Error!);
        var approved = cleanup.Value.Approval.Approve(plan.Value!, id, plan.Value!.ContentHash, cancellationToken);
        return approved.IsSuccess ? await cleanup.Value.Executor.ExecuteAsync(approved.Value!, cancellationToken)
            : Fail<OperationExecution>(approved.Error!);
    }

    public async ValueTask<Outcome<LifecycleState>> ReadStateAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty) return Invalid<LifecycleState>();
        var hibernate = await store.FindLifecycleRecordAsync(projectId, LifecycleOperationKind.Hibernate, null, cancellationToken);
        if (hibernate.Error?.Code == ApplicationErrorCode.MissingPath)
            return Outcome<LifecycleState>.Success(new(projectId, ProjectLifecycleStatus.Active, null, null, [], []));
        if (!hibernate.IsSuccess) return Fail<LifecycleState>(hibernate.Error!);
        var last = hibernate.Value!;
        var review = last.Review;
        var restore = await store.FindLifecycleRecordAsync(projectId, LifecycleOperationKind.WakeUp, review.Id, cancellationToken);
        if (!restore.IsSuccess && restore.Error!.Code != ApplicationErrorCode.MissingPath) return Fail<LifecycleState>(restore.Error);
        var missing = ImmutableArray.CreateBuilder<LifecycleArtifact>();
        var unverified = ImmutableArray.CreateBuilder<LifecycleArtifact>();
        var boundary = CleanupPathBoundary.Create([review.ProjectRoot], cancellationToken);
        if (!boundary.IsSuccess) return Fail<LifecycleState>(boundary.Error!);
        var identities = new CleanupIdentityValidator(_files);
        foreach (var artifact in review.Artifacts)
        {
            var allowed = boundary.Value!.Validate(artifact.Destination, cancellationToken);
            if (!allowed.IsSuccess) return Fail<LifecycleState>(allowed.Error!);
            var entry = await identities.CaptureAsync(allowed.Value!, cancellationToken);
            if (entry.Error?.Code == ApplicationErrorCode.MissingPath) missing.Add(artifact);
            else if (!entry.IsSuccess || entry.Value!.Entry.Kind != artifact.EntryKind) unverified.Add(artifact);
            else if (review.ManifestId is { } manifestId && !await MatchesModelAsync(manifestId, review.ProjectRoot, entry.Value, cancellationToken))
                unverified.Add(artifact);
        }
        var operationStatus = restore.Value?.OperationStatus ?? last.OperationStatus;
        var status = operationStatus switch
        {
            OperationStatus.Pending or OperationStatus.Running => restore.IsSuccess ? ProjectLifecycleStatus.Waking : ProjectLifecycleStatus.Hibernating,
            OperationStatus.Completed when missing.Count == 0 && unverified.Count == 0 => ProjectLifecycleStatus.Active,
            OperationStatus.Completed when !restore.IsSuccess && missing.Count == review.Artifacts.Length => ProjectLifecycleStatus.Hibernated,
            _ => ProjectLifecycleStatus.Partial
        };
        return Outcome<LifecycleState>.Success(new(projectId, status, last, restore.Value, missing.ToImmutable(), unverified.ToImmutable()));
    }

    private async ValueTask<bool> MatchesModelAsync(Guid id, string root, CleanupIdentitySnapshot entry, CancellationToken token)
    {
        var durable = await recovery.ReadForRestoreAsync(id, root, token);
        if (!durable.IsSuccess) return false;
        if (durable.Value!.Manifest.Artifacts.Length != 1) return false;
        var artifact = durable.Value.Manifest.Artifacts[0];
        if (entry.Entry.Size.LogicalBytes != artifact.SizeBytes) return false;
        var opened = await new WindowsVerifiedFileReader().OpenAsync(entry, token);
        if (!opened.IsSuccess) return false;
        using var stream = opened.Value!;
        var measured = await RecoveryHash.MeasureAsync(stream, artifact.SizeBytes, token);
        return measured.IsSuccess && RecoveryHash.Equal(measured.Value!, artifact.Sha256);
    }

    private async ValueTask<Outcome<ScanContext>> OpenScopeAsync(string root, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) return Invalid<ScanContext>();
        var current = await exclusions(cancellationToken);
        if (!current.IsSuccess) return Fail<ScanContext>(current.Error!);
        var all = current.Value.Add(new ExclusionRule(Guid.NewGuid(), stateDirectory, ExclusionScope.Both));
        var scope = await new ScanRootResolver(_files).ResolveAsync([new ScanRoot(Guid.NewGuid(), root, DateTimeOffset.UtcNow)], all,
            cancellationToken);
        if (!scope.IsSuccess) return Fail<ScanContext>(scope.Error!);
        if (scope.Value!.Roots.Length != 1) return Outcome<ScanContext>.Failure(ApplicationErrorCode.SafetyBlocked);
        var policy = ProtectedDescendantPolicy.Create(_files, all, cancellationToken);
        if (!policy.IsSuccess) return Fail<ScanContext>(policy.Error!);
        var durable = await DurableRecoveryStore.ValidateLocationAsync(_files, stateDirectory, [scope.Value.Roots[0].Path], cancellationToken);
        return durable.IsSuccess ? Outcome<ScanContext>.Success(new(scope.Value, all, policy.Value!)) : Fail<ScanContext>(durable.Error!);
    }

    private async ValueTask<Outcome<ProjectScan>> ScanProjectAsync(ScanScope scope, Guid projectId, CancellationToken cancellationToken)
    {
        var registry = providers(scope, cancellationToken);
        if (!registry.IsSuccess) return Fail<ProjectScan>(registry.Error!);
        var scan = await new ScanSessionRunner(_files).RunLegacyAsync(scope, registry.Value!, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (scan.Status != ScanStatus.Completed) return Outcome<ProjectScan>.Failure(ApplicationErrorCode.Unavailable);
        var project = scan.Discovery.Projects.SingleOrDefault(item => item.Id == projectId);
        if (project is null) return Outcome<ProjectScan>.Failure(ApplicationErrorCode.MissingPath);
        var recipes = await new DependencyRecipePlanner(scope, _files).PrepareAsync(new ProjectDescriptor(projectId, project.Path),
            scan.Discovery.Technologies.Where(item => item.ProjectId == projectId).Select(item => item.Name), cancellationToken);
        if (!recipes.IsSuccess) return Fail<ProjectScan>(recipes.Error!);
        return Outcome<ProjectScan>.Success(new(recipes.Value, scan.Proposals.Where(proposal => proposal.ProjectId == projectId &&
            proposal.Kind == ArtifactKind.BuildOutput && proposal.Recoverability == Recoverability.Regenerable).ToImmutableArray()));
    }

    private Outcome<CleanupServices> CreateCleanup(string root, ImmutableArray<ExclusionRule> rules, CancellationToken cancellationToken,
        IMutationLock? mutationLock = null)
    {
        var boundary = CleanupPathBoundary.Create([root], cancellationToken);
        if (!boundary.IsSuccess) return Fail<CleanupServices>(boundary.Error!);
        var policy = ProtectedDescendantPolicy.Create(_files, rules, cancellationToken);
        if (!policy.IsSuccess) return Fail<CleanupServices>(policy.Error!);
        var identities = new CleanupIdentityValidator(_files);
        var membership = new CleanupMembershipReader(_files);
        var git = new GitIndexProtection(_files, _files);
        var safety = new CleanupSafetyEvaluator(boundary.Value!, identities, git, policy.Value!);
        var clock = TimeProvider.System;
        var approval = new CleanupPlanApprovalService(boundary.Value!, identities, membership, safety, clock);
        return Outcome<CleanupServices>.Success(new(safety, new(boundary.Value!, identities, membership, safety, clock), approval,
            new(mutationLock ?? new WindowsOperationLock(stateDirectory), journal, approval, boundary.Value!, identities, git,
                new WindowsApprovedEntryRemover(), clock)));
    }

    private async ValueTask<Outcome<LifecycleReview>> SaveReviewAsync(LifecycleReview review, CancellationToken cancellationToken)
    {
        var saved = await store.SaveLifecycleReviewAsync(review, cancellationToken);
        if (!saved.IsSuccess) return saved;
        var read = await store.GetLifecycleReviewAsync(review.Id, cancellationToken);
        return read.IsSuccess && read.Value!.ContentHash == review.ContentHash ? read
            : Outcome<LifecycleReview>.Failure(ApplicationErrorCode.StaleState);
    }

    private static Outcome<T> Invalid<T>() => Outcome<T>.Failure(ApplicationErrorCode.InvalidInput);
    private static Outcome<T> Fail<T>(ApplicationError error) => Outcome<T>.Failure(error.Code);

    private sealed record ScanContext(ScanScope Scope, ImmutableArray<ExclusionRule> Exclusions, ProtectedDescendantPolicy Policy);
    private sealed record ProjectScan(ImmutableArray<DependencyRecipe> Recipes, ImmutableArray<ArtifactProposal> Proposals);
    private sealed record CleanupServices(CleanupSafetyEvaluator Safety, CleanupPlanBuilder Builder,
        CleanupPlanApprovalService Approval, CleanupExecutor Executor);

    private sealed class LifecycleLock(IMutationLock inner, WindowsLifecycleServices services, Guid projectId,
        Guid? hibernation, Guid? restore) : IMutationLock
    {
        public async ValueTask<Outcome<IAsyncDisposable>> AcquireAsync(CancellationToken cancellationToken)
        {
            var locked = await inner.AcquireAsync(cancellationToken);
            if (!locked.IsSuccess) return locked;
            bool keep = false;
            try
            {
                var state = await services.ReadStateAsync(projectId, cancellationToken);
                if (!state.IsSuccess) return Fail<IAsyncDisposable>(state.Error!);
                keep = state.Value!.LastHibernate?.Review.Id == hibernation && state.Value.LastRestore?.Review.Id == restore;
                return keep ? locked : Outcome<IAsyncDisposable>.Failure(ApplicationErrorCode.StaleState);
            }
            finally { if (!keep) await locked.Value!.DisposeAsync(); }
        }
    }
}
