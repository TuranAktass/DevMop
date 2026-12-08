using DevMop.Domain;

namespace DevMop.Application.Contracts;

public interface IScanRepository
{
    ValueTask<Outcome<ScanRoot>> SaveRootAsync(ScanRoot root, CancellationToken cancellationToken);
    ValueTask<Outcome<ScanSession>> SaveSessionAsync(ScanSession session, CancellationToken cancellationToken);
    ValueTask<Outcome<StorageSnapshot>> SaveSnapshotAsync(StorageSnapshot snapshot, CancellationToken cancellationToken);
}

public interface ICleanupPlanRepository
{
    ValueTask<Outcome<CleanupPlan>> SaveAsync(CleanupPlan plan, CancellationToken cancellationToken);
    ValueTask<Outcome<CleanupPlan>> GetAsync(Guid planId, CancellationToken cancellationToken);
}

public interface IOperationJournal
{
    ValueTask<Outcome<OperationExecution>> SaveAsync(OperationExecution operation, CancellationToken cancellationToken);
    ValueTask<Outcome<JournalIntent>> RecordIntentAsync(Guid operationId, Guid candidateId,
        CancellationToken cancellationToken);
    ValueTask<Outcome<OperationItemResult>> RecordResultAsync(Guid operationId, OperationItemResult result,
        CancellationToken cancellationToken);
}

public sealed record JournalIntent(Guid OperationId, Guid CandidateId, DateTimeOffset RecordedUtc);

public interface IRecoveryManifestRepository
{
    ValueTask<Outcome<RecoveryManifest>> SaveDurablyAsync(RecoveryManifest manifest,
        CancellationToken cancellationToken);
    ValueTask<Outcome<RecoveryManifest>> GetAsync(Guid manifestId, CancellationToken cancellationToken);
}
