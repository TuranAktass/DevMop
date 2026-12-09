using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Cleanup;

/// <summary>Durable parameters for rebuilding and verifying an exact reviewed plan.</summary>
public sealed record CleanupPlanReceipt(Guid Id, string ContentHash, CleanupAction Action, DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc, ImmutableArray<string> Roots, ImmutableArray<string> Exclusions,
    ImmutableArray<CleanupReceiptSelection> Selections)
{
    public static CleanupPlanReceipt Create(PreparedCleanupPlan plan, ImmutableArray<string> roots,
        ImmutableArray<string> exclusions) => new(plan.Id, plan.ContentHash, plan.Action, plan.CreatedUtc, plan.ExpiresUtc,
            roots, exclusions, plan.Targets.Select(CleanupReceiptSelection.From).ToImmutableArray());
}

public sealed record CleanupReceiptSelection(Guid CandidateId, Guid ProjectId, string Path, ArtifactKind Kind,
    Recoverability Recoverability, RiskLevel Risk, FileFingerprint Fingerprint)
{
    internal static CleanupReceiptSelection From(PreparedCleanupTarget target) => new(target.CandidateId,
        target.ProjectId, target.Snapshot.Authorization.Path, target.Kind, target.Recoverability, target.SuggestedRisk,
        target.Snapshot.Entry.Fingerprint!);

    internal CleanupSelection AsSelection() => new(CandidateId, new ArtifactProposal(ProjectId, Path, Kind,
        Recoverability, new StorageSize(Fingerprint.LengthBytes, null), null, Risk,
        new DetectionEvidence(Path, "Persisted review"), Fingerprint));
}
