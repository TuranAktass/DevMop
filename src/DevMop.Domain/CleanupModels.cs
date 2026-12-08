using System.Collections.Immutable;

namespace DevMop.Domain;

public sealed record CleanupPlanItem
{
    public Guid CandidateId { get; }
    public string Path { get; }
    public ArtifactKind Kind { get; }
    public SafetyAssessment Safety { get; }
    public FileFingerprint Fingerprint { get; }
    public long? EstimatedReclaimableBytes { get; }

    public CleanupPlanItem(ArtifactCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        CandidateId = candidate.Id;
        Path = candidate.Path;
        Kind = candidate.Kind;
        Safety = candidate.Safety;
        Fingerprint = candidate.Fingerprint;
        EstimatedReclaimableBytes = candidate.EstimatedReclaimableBytes;
    }
}

public sealed record PlanApproval
{
    public Guid PlanId { get; }
    public string ContentHash { get; }
    public DateTimeOffset ApprovedUtc { get; }

    public PlanApproval(Guid planId, string contentHash, DateTimeOffset approvedUtc)
    {
        PlanId = DomainGuard.Id(planId, nameof(planId));
        ContentHash = DomainGuard.Required(contentHash, nameof(contentHash));
        ApprovedUtc = DomainGuard.Utc(approvedUtc);
    }
}

public sealed class CleanupPlan
{
    public Guid Id { get; }
    public string ContentHash { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset ExpiresUtc { get; }
    public ImmutableArray<CleanupPlanItem> Items { get; }
    public CleanupPlanStatus Status { get; private set; } = CleanupPlanStatus.Proposed;
    public PlanApproval? Approval { get; private set; }

    public CleanupPlan(Guid id, string contentHash, DateTimeOffset createdUtc,
        DateTimeOffset expiresUtc, IEnumerable<CleanupPlanItem> items)
    {
        Id = DomainGuard.Id(id, nameof(id));
        ContentHash = DomainGuard.Required(contentHash, nameof(contentHash));
        CreatedUtc = DomainGuard.Utc(createdUtc);
        ExpiresUtc = DomainGuard.Utc(expiresUtc);
        if (ExpiresUtc <= CreatedUtc) throw new ArgumentOutOfRangeException(nameof(expiresUtc));
        ArgumentNullException.ThrowIfNull(items);
        Items = items.ToImmutableArray();
        if (Items.IsEmpty || Items.Any(item => item is null))
            throw new ArgumentException("Plan requires non-null items.", nameof(items));
        if (Items.Select(item => item.CandidateId).Distinct().Count() != Items.Length)
            throw new ArgumentException("Plan cannot contain duplicate candidates.", nameof(items));
    }

    public void Approve(PlanApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (Status != CleanupPlanStatus.Proposed) throw new InvalidOperationException("Plan is not proposed.");
        if (approval.PlanId != Id || !StringComparer.Ordinal.Equals(approval.ContentHash, ContentHash))
            throw new InvalidOperationException("Approval does not match the exact plan.");
        if (approval.ApprovedUtc < CreatedUtc || approval.ApprovedUtc >= ExpiresUtc)
            throw new InvalidOperationException("Plan approval is outside its validity window.");
        if (Items.Any(item => item.Safety.Disposition != SafetyDisposition.Eligible ||
            item.Kind is ArtifactKind.Unknown or ArtifactKind.LargeFile))
            throw new InvalidOperationException("Plan contains an ineligible item.");
        Approval = approval;
        Status = CleanupPlanStatus.Approved;
    }

    public void Expire(DateTimeOffset at)
    {
        if (Status != CleanupPlanStatus.Proposed || DomainGuard.Utc(at) < ExpiresUtc)
            throw new InvalidOperationException("Plan cannot expire from its current state or before its deadline.");
        Status = CleanupPlanStatus.Expired;
    }

    public void Cancel()
    {
        if (Status is not (CleanupPlanStatus.Proposed or CleanupPlanStatus.Approved))
            throw new InvalidOperationException("Plan cannot be cancelled from its current state.");
        Status = CleanupPlanStatus.Cancelled;
    }
}

public sealed record OperationItemResult
{
    public Guid PlanItemCandidateId { get; }
    public OperationItemStatus Status { get; }
    public long? ActualReclaimedBytes { get; }
    public DateTimeOffset RecordedUtc { get; }

    public OperationItemResult(Guid planItemCandidateId, OperationItemStatus status,
        long? actualReclaimedBytes, DateTimeOffset recordedUtc)
    {
        PlanItemCandidateId = DomainGuard.Id(planItemCandidateId, nameof(planItemCandidateId));
        if (status == OperationItemStatus.Pending) throw new ArgumentException("Pending is not a result.", nameof(status));
        Status = status;
        ActualReclaimedBytes = actualReclaimedBytes is null ? null : DomainGuard.NonNegative(actualReclaimedBytes.Value, nameof(actualReclaimedBytes));
        RecordedUtc = DomainGuard.Utc(recordedUtc);
    }
}

public sealed class OperationExecution
{
    public Guid Id { get; }
    public Guid PlanId { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset? FinishedUtc { get; private set; }
    public OperationStatus Status { get; private set; } = OperationStatus.Pending;
    public ImmutableArray<OperationItemResult> ItemResults { get; private set; } = ImmutableArray<OperationItemResult>.Empty;

    public OperationExecution(Guid id, Guid planId, DateTimeOffset createdUtc)
    {
        Id = DomainGuard.Id(id, nameof(id));
        PlanId = DomainGuard.Id(planId, nameof(planId));
        CreatedUtc = DomainGuard.Utc(createdUtc);
    }

    public void AddResult(OperationItemResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (Status != OperationStatus.Running) throw new InvalidOperationException("Operation is not running.");
        if (ItemResults.Any(item => item.PlanItemCandidateId == result.PlanItemCandidateId))
            throw new InvalidOperationException("Item already has a result.");
        if (result.RecordedUtc < CreatedUtc) throw new ArgumentOutOfRangeException(nameof(result));
        ItemResults = ItemResults.Add(result);
    }

    public void TransitionTo(OperationStatus next, DateTimeOffset at)
    {
        bool allowed = (Status, next) switch
        {
            (OperationStatus.Pending, OperationStatus.Running or OperationStatus.Cancelled) => true,
            (OperationStatus.Running, OperationStatus.Completed or OperationStatus.Partial or OperationStatus.Failed or OperationStatus.Cancelled or OperationStatus.Interrupted) => true,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException($"Invalid operation transition: {Status} to {next}.");
        var utc = DomainGuard.Utc(at);
        if (utc < CreatedUtc) throw new ArgumentOutOfRangeException(nameof(at));
        Status = next;
        if (next != OperationStatus.Running) FinishedUtc = utc;
    }
}
