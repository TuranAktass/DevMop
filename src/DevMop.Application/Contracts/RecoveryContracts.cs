using DevMop.Domain;

namespace DevMop.Application.Contracts;

// Metadata and verification only. Download and restore execution have separate later tasks.
public interface IRecoveryProvider
{
    ValueTask<Outcome<RecoveryArtifact>> ResolveSourceAsync(RecoveryArtifact artifact,
        CancellationToken cancellationToken);

    ValueTask<Outcome<RecoveryVerificationStatus>> VerifySourceAsync(RecoveryArtifact artifact,
        CancellationToken cancellationToken);

    ValueTask<Outcome<RestoreRecipeProposal>> CreateRecipeAsync(RecoveryArtifact artifact,
        CancellationToken cancellationToken);
}
