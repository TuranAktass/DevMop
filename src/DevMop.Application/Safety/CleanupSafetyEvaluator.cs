using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using DevMop.Domain;

namespace DevMop.Application.Safety;

/// <summary>Combines independent safety checks before a proposal can enter a cleanup plan.</summary>
public sealed class CleanupSafetyEvaluator(CleanupPathBoundary boundary, CleanupIdentityValidator identities,
    GitIndexProtection git, ProtectedDescendantPolicy descendants) : ISafetyEvaluator
{
    public ValueTask<Outcome<SafetyAssessment>> AssessAsync(ArtifactProposal proposal,
        CancellationToken cancellationToken) => AssessCoreAsync(proposal, false, cancellationToken);

    internal ValueTask<Outcome<SafetyAssessment>> AssessVerifiedModelAsync(ArtifactProposal proposal,
        VerifiedModel model, DurableRecoveryManifest durable, CancellationToken cancellationToken)
    {
        bool verified = proposal.Kind == ArtifactKind.Model && proposal.Recoverability == Recoverability.VerifiedSource &&
            string.Equals(proposal.Path, model.Observation.Entry.Path, StringComparison.OrdinalIgnoreCase) &&
            proposal.Fingerprint == model.Observation.Entry.Fingerprint &&
            durable.Manifest.Artifacts.Any(artifact => artifact == model.Artifact);
        return AssessCoreAsync(proposal, verified, cancellationToken);
    }

    private async ValueTask<Outcome<SafetyAssessment>> AssessCoreAsync(ArtifactProposal proposal, bool verifiedModel,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (proposal is null || proposal.Fingerprint is null)
            return Outcome<SafetyAssessment>.Failure(ApplicationErrorCode.InvalidInput);

        var findings = new List<SafetyFinding>();
        if (proposal.Kind is ArtifactKind.Unknown or ArtifactKind.LargeFile ||
            (proposal.Kind == ArtifactKind.Model && !verifiedModel) ||
            !Enum.IsDefined(proposal.Kind))
            findings.Add(new SafetyFinding("requiresArtifactVerification", SafetyDisposition.ReportOnly, RiskLevel.High));
        if (proposal.Recoverability is not (Recoverability.Regenerable or Recoverability.VerifiedSource))
            findings.Add(new SafetyFinding("recoverabilityUnverified", SafetyDisposition.ReportOnly, RiskLevel.High));

        var authorization = boundary.Validate(proposal.Path, cancellationToken);
        if (!authorization.IsSuccess)
        {
            findings.Add(Blocked("cleanupBoundary", authorization.Error!.Code));
            return Complete(findings);
        }
        var capture = await identities.CaptureAsync(authorization.Value!, cancellationToken);
        if (!capture.IsSuccess)
        {
            findings.Add(Blocked("cleanupIdentity", capture.Error!.Code));
            return Complete(findings);
        }
        var snapshot = capture.Value!;
        if (snapshot.Entry.Fingerprint != proposal.Fingerprint)
        {
            findings.Add(Blocked("cleanupIdentity", ApplicationErrorCode.StaleState));
            return Complete(findings);
        }

        var gitStatus = await git.CheckAsync(snapshot, cancellationToken);
        if (!gitStatus.IsSuccess)
            findings.Add(Blocked("gitStatusUnknown", gitStatus.Error!.Code));
        else if (gitStatus.Value is GitPathStatus.Tracked or GitPathStatus.RepositoryRoot)
            findings.Add(new SafetyFinding(gitStatus.Value == GitPathStatus.Tracked ? "gitTracked" : "gitRepositoryRoot",
                SafetyDisposition.Blocked, RiskLevel.High));

        var contained = await descendants.CheckAsync(snapshot, cancellationToken);
        if (!contained.IsSuccess)
            findings.Add(Blocked("protectedScopeUnknown", contained.Error!.Code));
        else
            findings.AddRange(contained.Value);

        if (!findings.Any(finding => finding.Disposition == SafetyDisposition.Blocked))
        {
            var confirmed = await identities.RevalidateAsync(snapshot, cancellationToken);
            if (!confirmed.IsSuccess) findings.Add(Blocked("cleanupIdentity", confirmed.Error!.Code));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Complete(findings);
    }

    private static Outcome<SafetyAssessment> Complete(IEnumerable<SafetyFinding> findings) =>
        Outcome<SafetyAssessment>.Success(new SafetyAssessment(SafetyDisposition.Eligible, findings));

    private static SafetyFinding Blocked(string check, ApplicationErrorCode error) =>
        new($"{check}.{error}", SafetyDisposition.Blocked, RiskLevel.High);
}
