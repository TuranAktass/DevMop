using DevMop.Domain;

namespace DevMop.Application.Contracts;

public interface ISafetyEvaluator
{
    ValueTask<Outcome<SafetyAssessment>> AssessAsync(ArtifactProposal proposal,
        CancellationToken cancellationToken);
}
