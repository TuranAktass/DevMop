namespace DevMop.Domain;

public sealed record ScanRoot
{
    public Guid Id { get; }
    public string Path { get; }
    public DateTimeOffset CreatedUtc { get; }
    public bool IsEnabled { get; }

    public ScanRoot(Guid id, string path, DateTimeOffset createdUtc, bool isEnabled = true)
    {
        Id = DomainGuard.Id(id, nameof(id));
        Path = DomainGuard.Required(path, nameof(path));
        CreatedUtc = DomainGuard.Utc(createdUtc);
        IsEnabled = isEnabled;
    }
}

public sealed record Workspace
{
    public Guid Id { get; }
    public Guid ScanRootId { get; }
    public string Path { get; }

    public Workspace(Guid id, Guid scanRootId, string path)
    {
        Id = DomainGuard.Id(id, nameof(id));
        ScanRootId = DomainGuard.Id(scanRootId, nameof(scanRootId));
        Path = DomainGuard.Required(path, nameof(path));
    }
}

public sealed class Project
{
    public Guid Id { get; }
    public Guid WorkspaceId { get; }
    public string Path { get; }
    public string DisplayName { get; }
    public ProjectLifecycleStatus LifecycleStatus { get; private set; }

    public Project(Guid id, Guid workspaceId, string path, string displayName)
    {
        Id = DomainGuard.Id(id, nameof(id));
        WorkspaceId = DomainGuard.Id(workspaceId, nameof(workspaceId));
        Path = DomainGuard.Required(path, nameof(path));
        DisplayName = DomainGuard.Required(displayName, nameof(displayName));
        LifecycleStatus = ProjectLifecycleStatus.Active;
    }

    public void TransitionTo(ProjectLifecycleStatus next)
    {
        bool allowed = (LifecycleStatus, next) switch
        {
            (ProjectLifecycleStatus.Active, ProjectLifecycleStatus.Hibernating) => true,
            (ProjectLifecycleStatus.Hibernating, ProjectLifecycleStatus.Hibernated or ProjectLifecycleStatus.Partial) => true,
            (ProjectLifecycleStatus.Hibernated, ProjectLifecycleStatus.Waking) => true,
            (ProjectLifecycleStatus.Waking, ProjectLifecycleStatus.Active or ProjectLifecycleStatus.Partial) => true,
            (ProjectLifecycleStatus.Partial, ProjectLifecycleStatus.Waking or ProjectLifecycleStatus.Hibernating) => true,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException($"Invalid project lifecycle transition: {LifecycleStatus} to {next}.");
        LifecycleStatus = next;
    }
}

public sealed record ProjectTechnology
{
    public Guid ProjectId { get; }
    public string Name { get; }
    public DetectionEvidence Evidence { get; }

    public ProjectTechnology(Guid projectId, string name, DetectionEvidence evidence)
    {
        ProjectId = DomainGuard.Id(projectId, nameof(projectId));
        Name = DomainGuard.Required(name, nameof(name));
        Evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
    }
}

public sealed class ScanSession
{
    public Guid Id { get; }
    public Guid ScanRootId { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset? FinishedUtc { get; private set; }
    public ScanStatus Status { get; private set; } = ScanStatus.Pending;

    public ScanSession(Guid id, Guid scanRootId, DateTimeOffset createdUtc)
    {
        Id = DomainGuard.Id(id, nameof(id));
        ScanRootId = DomainGuard.Id(scanRootId, nameof(scanRootId));
        CreatedUtc = DomainGuard.Utc(createdUtc);
    }

    public void TransitionTo(ScanStatus next, DateTimeOffset at)
    {
        bool allowed = (Status, next) switch
        {
            (ScanStatus.Pending, ScanStatus.Running or ScanStatus.Cancelled) => true,
            (ScanStatus.Running, ScanStatus.Completed or ScanStatus.Partial or ScanStatus.Failed or ScanStatus.Cancelled) => true,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException($"Invalid scan transition: {Status} to {next}.");
        var utc = DomainGuard.Utc(at);
        if (utc < CreatedUtc) throw new ArgumentOutOfRangeException(nameof(at));
        Status = next;
        if (next != ScanStatus.Running) FinishedUtc = utc;
    }
}

public sealed record StorageSnapshot
{
    public Guid Id { get; }
    public Guid ScanSessionId { get; }
    public string ScopePath { get; }
    public StorageSize Size { get; }
    public DateTimeOffset CapturedUtc { get; }

    public StorageSnapshot(Guid id, Guid scanSessionId, string scopePath, StorageSize size, DateTimeOffset capturedUtc)
    {
        Id = DomainGuard.Id(id, nameof(id));
        ScanSessionId = DomainGuard.Id(scanSessionId, nameof(scanSessionId));
        ScopePath = DomainGuard.Required(scopePath, nameof(scopePath));
        Size = size;
        CapturedUtc = DomainGuard.Utc(capturedUtc);
    }
}

public sealed record ArtifactCandidate
{
    public Guid Id { get; }
    public Guid? ProjectId { get; }
    public string Path { get; }
    public ArtifactKind Kind { get; }
    public Recoverability Recoverability { get; }
    public StorageSize Size { get; }
    public long? EstimatedReclaimableBytes { get; }
    public RiskLevel SuggestedRisk { get; }
    public RiskLevel EffectiveRisk => SuggestedRisk > Safety.MinimumRisk ? SuggestedRisk : Safety.MinimumRisk;
    public DetectionEvidence Evidence { get; }
    public SafetyAssessment Safety { get; }
    public FileFingerprint Fingerprint { get; }

    public ArtifactCandidate(Guid id, Guid? projectId, string path, ArtifactKind kind,
        Recoverability recoverability, StorageSize size, long? estimatedReclaimableBytes,
        RiskLevel suggestedRisk, DetectionEvidence evidence, SafetyAssessment safety, FileFingerprint fingerprint)
    {
        Id = DomainGuard.Id(id, nameof(id));
        if (projectId == Guid.Empty) throw new ArgumentException("Identifier cannot be empty.", nameof(projectId));
        ProjectId = projectId;
        Path = DomainGuard.Required(path, nameof(path));
        Kind = kind;
        Recoverability = recoverability;
        Size = size;
        EstimatedReclaimableBytes = estimatedReclaimableBytes is null ? null : DomainGuard.NonNegative(estimatedReclaimableBytes.Value, nameof(estimatedReclaimableBytes));
        SuggestedRisk = suggestedRisk;
        Evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        Safety = safety ?? throw new ArgumentNullException(nameof(safety));
        Fingerprint = fingerprint ?? throw new ArgumentNullException(nameof(fingerprint));
    }
}

public sealed record ExclusionRule
{
    public Guid Id { get; }
    public string Pattern { get; }
    public ExclusionScope Scope { get; }

    public ExclusionRule(Guid id, string pattern, ExclusionScope scope)
    {
        Id = DomainGuard.Id(id, nameof(id));
        Pattern = DomainGuard.Required(pattern, nameof(pattern));
        Scope = scope;
    }
}
