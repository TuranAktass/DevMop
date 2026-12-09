using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Cleanup;

public enum CleanupAction { Recycle, PermanentlyDelete }

public sealed record CleanupSelection(Guid CandidateId, ArtifactProposal Proposal);

public sealed record CleanupMember(string Path, FileSystemEntryKind Kind, FileFingerprint Fingerprint);

public sealed class PreparedCleanupTarget
{
    public Guid CandidateId { get; }
    public Guid ProjectId { get; }
    public ArtifactKind Kind { get; }
    public Recoverability Recoverability { get; }
    public RiskLevel SuggestedRisk { get; }
    public SafetyAssessment Safety { get; }
    public CleanupIdentitySnapshot Snapshot { get; }
    public ImmutableArray<CleanupMember> Descendants { get; }

    internal PreparedCleanupTarget(CleanupSelection selection, SafetyAssessment safety,
        CleanupIdentitySnapshot snapshot, ImmutableArray<CleanupMember> descendants)
    {
        CandidateId = selection.CandidateId;
        ProjectId = selection.Proposal.ProjectId;
        Kind = selection.Proposal.Kind;
        Recoverability = selection.Proposal.Recoverability;
        SuggestedRisk = selection.Proposal.SuggestedRisk;
        Safety = safety;
        Snapshot = snapshot;
        Descendants = descendants;
    }

    internal ArtifactProposal Describe()
    {
        var entry = Snapshot.Entry;
        return new ArtifactProposal(ProjectId, entry.Path, Kind, Recoverability, entry.Size, null, SuggestedRisk,
            new DetectionEvidence(entry.Path, "Reviewed cleanup selection"), entry.Fingerprint!);
    }
}

public sealed class PreparedCleanupPlan
{
    public Guid Id { get; }
    public string ContentHash { get; }
    public CleanupAction Action { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset ExpiresUtc { get; }
    public Guid? RecoveryManifestId { get; }
    public ImmutableArray<PreparedCleanupTarget> Targets { get; }

    internal PreparedCleanupPlan(Guid id, CleanupAction action, DateTimeOffset createdUtc, DateTimeOffset expiresUtc,
        ImmutableArray<PreparedCleanupTarget> targets, CancellationToken cancellationToken, Guid? recoveryManifestId = null)
    {
        Id = id;
        Action = action;
        CreatedUtc = createdUtc;
        ExpiresUtc = expiresUtc;
        Targets = targets;
        RecoveryManifestId = recoveryManifestId;
        ContentHash = CleanupPlanHash.Compute(this, cancellationToken);
    }
}
