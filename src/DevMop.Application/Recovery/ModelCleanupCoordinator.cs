using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public sealed class ModelCleanupReview
{
    public PreparedCleanupPlan Plan { get; }
    public RecoveryManifest Manifest { get; }
    internal DurableRecoveryManifest Durable { get; }
    internal string ProjectRoot { get; }
    internal ModelSourceReference Source { get; }

    internal ModelCleanupReview(PreparedCleanupPlan plan, DurableRecoveryManifest durable, string projectRoot,
        ModelSourceReference source)
    {
        Plan = plan;
        Manifest = durable.Manifest;
        Durable = durable;
        ProjectRoot = projectRoot;
        Source = source;
    }
}

public sealed record ModelCleanupReceipt(Guid ManifestId, CleanupPlanReceipt Cleanup)
{
    public static ModelCleanupReceipt Create(ModelCleanupReview review) => new(review.Manifest.Id,
        CleanupPlanReceipt.Create(review.Plan, [review.ProjectRoot], []));
}

/// <summary>Builds separate model cleanup reviews only after verified content has a durable manifest.</summary>
public sealed class ModelCleanupCoordinator(CleanupPathBoundary boundary, CleanupIdentityValidator identities,
    CleanupMembershipReader membership, CleanupSafetyEvaluator safety, ModelVerifier verification, DurableRecoveryStore storage,
    IMutationLock mutationLock, IOperationJournal journal, GitIndexProtection git, IApprovedEntryRemover permanent,
    TimeProvider clock)
{
    public async ValueTask<Outcome<ModelCleanupReview>> PrepareAsync(Guid projectId, string projectRoot,
        ModelSourceReference reference, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty) return Outcome<ModelCleanupReview>.Failure(ApplicationErrorCode.InvalidInput);
        var verified = await verification.VerifyAsync(projectRoot, reference, cancellationToken);
        if (!verified.IsSuccess) return Outcome<ModelCleanupReview>.Failure(verified.Error!.Code);
        var model = verified.Value!;
        var manifest = new RecoveryManifest(Guid.NewGuid(), projectId, clock.GetUtcNow(), [model.Artifact]);
        var durable = await storage.SaveAsync(manifest, [projectRoot], cancellationToken);
        if (!durable.IsSuccess) return Outcome<ModelCleanupReview>.Failure(durable.Error!.Code);

        var entry = model.Observation.Entry;
        var source = new ModelSourceReference(model.Artifact.RelativeDestination, model.Artifact.Repository,
            model.Artifact.ImmutableRevision, model.Artifact.RemoteFileName);
        var gate = new RecheckingEvaluator(verification, safety, durable.Value!, projectRoot, source);
        var builder = new CleanupPlanBuilder(boundary, identities, membership, gate, clock);
        var proposal = new ArtifactProposal(projectId, entry.Path, ArtifactKind.Model, Recoverability.VerifiedSource,
            entry.Size, null, RiskLevel.High, new DetectionEvidence(entry.Path, "Verified remote source and durable manifest"),
            entry.Fingerprint!);
        var prepared = await builder.PrepareModelAsync(new CleanupSelection(Guid.NewGuid(), proposal),
            durable.Value!.Manifest.Id, cancellationToken);
        return prepared.IsSuccess
            ? Outcome<ModelCleanupReview>.Success(new ModelCleanupReview(prepared.Value!, durable.Value!, projectRoot, source))
            : Outcome<ModelCleanupReview>.Failure(prepared.Error!.Code);
    }

    public async ValueTask<Outcome<ModelCleanupReview>> RebuildAsync(ModelCleanupReceipt receipt,
        DurableRecoveryManifest durable, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (receipt.ManifestId != durable.Manifest.Id || durable.Manifest.Artifacts.Length != 1 ||
            receipt.Cleanup.Roots.Length != 1 || receipt.Cleanup.Selections.Length != 1 ||
            receipt.Cleanup.Action != CleanupAction.PermanentlyDelete ||
            receipt.Cleanup.Selections[0].Kind != ArtifactKind.Model ||
            receipt.Cleanup.Selections[0].ProjectId != durable.Manifest.ProjectId)
            return Outcome<ModelCleanupReview>.Failure(ApplicationErrorCode.InvalidInput);

        var artifact = durable.Manifest.Artifacts[0];
        var source = new ModelSourceReference(artifact.RelativeDestination, artifact.Repository,
            artifact.ImmutableRevision, artifact.RemoteFileName);
        var root = receipt.Cleanup.Roots[0];
        var gate = new RecheckingEvaluator(verification, safety, durable, root, source);
        var builder = new CleanupPlanBuilder(boundary, identities, membership, gate, clock);
        var prepared = await builder.RebuildModelAsync(receipt.Cleanup, receipt.ManifestId, cancellationToken);
        return prepared.IsSuccess
            ? Outcome<ModelCleanupReview>.Success(new ModelCleanupReview(prepared.Value!, durable, root, source))
            : Outcome<ModelCleanupReview>.Failure(prepared.Error!.Code);
    }

    public async ValueTask<Outcome<OperationExecution>> ExecuteAsync(ModelCleanupReview review, Guid approvedId,
        string approvedHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        cancellationToken.ThrowIfCancellationRequested();
        var gate = new RecheckingEvaluator(verification, safety, review.Durable, review.ProjectRoot, review.Source);
        var approval = new CleanupPlanApprovalService(boundary, identities, membership, gate, clock);
        var approved = approval.Approve(review.Plan, approvedId, approvedHash, cancellationToken);
        if (!approved.IsSuccess) return Outcome<OperationExecution>.Failure(approved.Error!.Code);
        var executor = new CleanupExecutor(mutationLock, journal, approval, boundary, identities, git, permanent, clock);
        return await executor.ExecuteAsync(approved.Value!, cancellationToken);
    }

    private sealed class RecheckingEvaluator(ModelVerifier verifier, CleanupSafetyEvaluator safety,
        DurableRecoveryManifest durable, string projectRoot, ModelSourceReference source) : ISafetyEvaluator
    {
        public async ValueTask<Outcome<SafetyAssessment>> AssessAsync(ArtifactProposal proposal, CancellationToken cancellationToken)
        {
            var current = await verifier.VerifyAsync(projectRoot, source, cancellationToken);
            if (!current.IsSuccess) return Outcome<SafetyAssessment>.Failure(current.Error!.Code);
            return await safety.AssessVerifiedModelAsync(proposal, current.Value!, durable, cancellationToken);
        }
    }
}
