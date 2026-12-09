using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Cleanup;

public sealed class ApprovedCleanupPlan
{
    public PreparedCleanupPlan Plan { get; }
    public PlanApproval Approval { get; }

    internal ApprovedCleanupPlan(PreparedCleanupPlan plan, PlanApproval approval)
    {
        Plan = plan;
        Approval = approval;
    }
}

public sealed class CleanupPlanApprovalService(CleanupPathBoundary boundary, CleanupIdentityValidator identities,
    CleanupMembershipReader membership, ISafetyEvaluator evaluator, TimeProvider clock)
{
    public Outcome<ApprovedCleanupPlan> Approve(PreparedCleanupPlan plan, Guid reviewedId, string reviewedHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        if (reviewedId != plan.Id || !string.Equals(reviewedHash, plan.ContentHash, StringComparison.Ordinal) ||
            !HasValidHash(plan, cancellationToken))
            return Outcome<ApprovedCleanupPlan>.Failure(ApplicationErrorCode.Conflict);

        var now = clock.GetUtcNow().ToUniversalTime();
        if (now < plan.CreatedUtc || now >= plan.ExpiresUtc)
            return Outcome<ApprovedCleanupPlan>.Failure(ApplicationErrorCode.StaleState);
        return Outcome<ApprovedCleanupPlan>.Success(
            new ApprovedCleanupPlan(plan, new PlanApproval(reviewedId, reviewedHash, now)));
    }

    public async ValueTask<Outcome<ApprovedCleanupPlan>> RevalidateAsync(ApprovedCleanupPlan approved,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approved);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = approved.Plan;
        var approval = approved.Approval;
        if (approval.PlanId != plan.Id || !string.Equals(approval.ContentHash, plan.ContentHash, StringComparison.Ordinal) ||
            !HasValidHash(plan, cancellationToken))
            return Outcome<ApprovedCleanupPlan>.Failure(ApplicationErrorCode.Conflict);
        if (!IsCurrent(approval, plan)) return Outcome<ApprovedCleanupPlan>.Failure(ApplicationErrorCode.StaleState);

        foreach (var target in plan.Targets)
        {
            var result = await RevalidateTargetAsync(target, cancellationToken);
            if (!result.IsSuccess) return Outcome<ApprovedCleanupPlan>.Failure(result.Error!.Code);
            if (!IsCurrent(approval, plan)) return Outcome<ApprovedCleanupPlan>.Failure(ApplicationErrorCode.StaleState);
        }
        return Outcome<ApprovedCleanupPlan>.Success(approved);
    }

    internal async ValueTask<Outcome<PreparedCleanupTarget>> RevalidateTargetAsync(PreparedCleanupTarget target,
        CancellationToken cancellationToken)
    {
        var snapshot = target.Snapshot;
        var authorized = boundary.Validate(snapshot.Entry.Path, cancellationToken);
        if (!authorized.IsSuccess) return Outcome<PreparedCleanupTarget>.Failure(authorized.Error!.Code);
        if (!string.Equals(authorized.Value!.Root, snapshot.Authorization.Root, StringComparison.OrdinalIgnoreCase))
            return Outcome<PreparedCleanupTarget>.Failure(ApplicationErrorCode.SafetyBlocked);
        var checkedIdentity = await identities.RevalidateAsync(snapshot, cancellationToken);
        if (!checkedIdentity.IsSuccess) return Outcome<PreparedCleanupTarget>.Failure(checkedIdentity.Error!.Code);

        var checkedSafety = await evaluator.AssessAsync(target.Describe(), cancellationToken);
        if (!checkedSafety.IsSuccess) return Outcome<PreparedCleanupTarget>.Failure(checkedSafety.Error!.Code);
        if (checkedSafety.Value!.Disposition != SafetyDisposition.Eligible)
            return Outcome<PreparedCleanupTarget>.Failure(ApplicationErrorCode.SafetyBlocked);

        var currentMembers = await membership.ReadAsync(snapshot, target.Descendants.Length, cancellationToken);
        if (!currentMembers.IsSuccess)
            return Outcome<PreparedCleanupTarget>.Failure(currentMembers.Error!.Code == ApplicationErrorCode.Unavailable
                ? ApplicationErrorCode.StaleState : currentMembers.Error.Code);
        if (!currentMembers.Value.SequenceEqual(target.Descendants))
            return Outcome<PreparedCleanupTarget>.Failure(ApplicationErrorCode.StaleState);
        var confirmed = await identities.RevalidateAsync(snapshot, cancellationToken);
        return confirmed.IsSuccess ? Outcome<PreparedCleanupTarget>.Success(target)
            : Outcome<PreparedCleanupTarget>.Failure(confirmed.Error!.Code);
    }

    private bool IsCurrent(PlanApproval approval, PreparedCleanupPlan plan)
    {
        var now = clock.GetUtcNow();
        return approval.ApprovedUtc >= plan.CreatedUtc && approval.ApprovedUtc <= now && now < plan.ExpiresUtc;
    }

    private static bool HasValidHash(PreparedCleanupPlan plan, CancellationToken cancellationToken) =>
        string.Equals(plan.ContentHash, CleanupPlanHash.Compute(plan, cancellationToken), StringComparison.Ordinal);
}
