using System.Collections.Immutable;

namespace DevMop.Domain;

public readonly record struct StorageSize
{
    public long LogicalBytes { get; }
    public long? AllocatedBytes { get; }

    public StorageSize(long logicalBytes, long? allocatedBytes)
    {
        LogicalBytes = DomainGuard.NonNegative(logicalBytes, nameof(logicalBytes));
        AllocatedBytes = allocatedBytes is null ? null : DomainGuard.NonNegative(allocatedBytes.Value, nameof(allocatedBytes));
    }
}

public sealed record FileFingerprint
{
    public string Identity { get; }
    public long LengthBytes { get; }
    public DateTimeOffset LastWriteUtc { get; }

    public FileFingerprint(string identity, long lengthBytes, DateTimeOffset lastWriteUtc)
    {
        Identity = DomainGuard.Required(identity, nameof(identity));
        LengthBytes = DomainGuard.NonNegative(lengthBytes, nameof(lengthBytes));
        LastWriteUtc = DomainGuard.Utc(lastWriteUtc);
    }
}

public sealed record DetectionEvidence
{
    public string Source { get; }
    public string Description { get; }

    public DetectionEvidence(string source, string description)
    {
        Source = DomainGuard.Required(source, nameof(source));
        Description = DomainGuard.Required(description, nameof(description));
    }
}

public sealed record SafetyFinding
{
    public string Code { get; }
    public SafetyDisposition Disposition { get; }
    public RiskLevel MinimumRisk { get; }

    public SafetyFinding(string code, SafetyDisposition disposition, RiskLevel minimumRisk)
    {
        Code = DomainGuard.Required(code, nameof(code));
        Disposition = disposition;
        MinimumRisk = minimumRisk;
    }
}

public sealed class SafetyAssessment
{
    public SafetyDisposition Disposition { get; }
    public RiskLevel MinimumRisk { get; }
    public ImmutableArray<SafetyFinding> Findings { get; }

    public SafetyAssessment(SafetyDisposition disposition, IEnumerable<SafetyFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        Findings = findings.ToImmutableArray();
        if (Findings.Any(f => f is null)) throw new ArgumentException("Findings cannot contain null.", nameof(findings));

        Disposition = Findings.Any(f => f.Disposition == SafetyDisposition.Blocked)
            ? SafetyDisposition.Blocked
            : Findings.Any(f => f.Disposition == SafetyDisposition.ReportOnly) && disposition == SafetyDisposition.Eligible
                ? SafetyDisposition.ReportOnly
                : disposition;
        MinimumRisk = Findings.IsEmpty ? RiskLevel.Low : Findings.Max(f => f.MinimumRisk);
        if (Disposition == SafetyDisposition.Blocked && MinimumRisk < RiskLevel.High)
            MinimumRisk = RiskLevel.High;
    }
}
