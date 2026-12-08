namespace DevMop.Domain;

public sealed class LifecycleOperation
{
    public Guid Id { get; }
    public Guid ProjectId { get; }
    public LifecycleOperationKind Kind { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset? FinishedUtc { get; private set; }
    public OperationStatus Status { get; private set; } = OperationStatus.Pending;

    public LifecycleOperation(Guid id, Guid projectId, LifecycleOperationKind kind, DateTimeOffset createdUtc)
    {
        Id = DomainGuard.Id(id, nameof(id));
        ProjectId = DomainGuard.Id(projectId, nameof(projectId));
        Kind = kind;
        CreatedUtc = DomainGuard.Utc(createdUtc);
    }

    public void TransitionTo(OperationStatus next, DateTimeOffset at)
    {
        bool allowed = (Status, next) switch
        {
            (OperationStatus.Pending, OperationStatus.Running or OperationStatus.Cancelled) => true,
            (OperationStatus.Running, OperationStatus.Completed or OperationStatus.Partial or OperationStatus.Failed or OperationStatus.Cancelled or OperationStatus.Interrupted) => true,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException($"Invalid lifecycle operation transition: {Status} to {next}.");
        var utc = DomainGuard.Utc(at);
        if (utc < CreatedUtc) throw new ArgumentOutOfRangeException(nameof(at));
        Status = next;
        if (next != OperationStatus.Running) FinishedUtc = utc;
    }
}
