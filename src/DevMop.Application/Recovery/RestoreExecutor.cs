using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public sealed class RestoreExecutor(IMutationLock mutationLock, IOperationJournal journal, RestorePlanBuilder planBuilder,
    IModelRepositoryClient repository, IRestoreStager stager, TimeProvider clock)
{
    public async ValueTask<Outcome<OperationExecution>> ExecuteAsync(RestorePlan plan, Guid reviewedId,
        string reviewedHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.Id != reviewedId || plan.ContentHash != reviewedHash || plan.CalculateHash() != reviewedHash)
            return Outcome<OperationExecution>.Failure(ApplicationErrorCode.Conflict);
        if (!IsCurrent(plan)) return Outcome<OperationExecution>.Failure(ApplicationErrorCode.StaleState);
        var acquired = await mutationLock.AcquireAsync(cancellationToken);
        if (!acquired.IsSuccess) return Outcome<OperationExecution>.Failure(acquired.Error!.Code);
        await using var lease = acquired.Value!;
        foreach (var target in plan.Targets)
        {
            var checkedPath = await planBuilder.CheckAsync(target, cancellationToken);
            if (!checkedPath.IsSuccess) return Outcome<OperationExecution>.Failure(checkedPath.Error!.Code);
        }
        if (!IsCurrent(plan)) return Outcome<OperationExecution>.Failure(ApplicationErrorCode.StaleState);

        var operation = new OperationExecution(Guid.NewGuid(), plan.Id, clock.GetUtcNow());
        operation.TransitionTo(OperationStatus.Running, operation.CreatedUtc);
        var saved = await journal.SaveAsync(operation, cancellationToken);
        if (!saved.IsSuccess) return Outcome<OperationExecution>.Failure(saved.Error!.Code);
        var finalStatus = OperationStatus.Completed;
        int succeeded = 0;
        foreach (var target in plan.Targets)
        {
            if (cancellationToken.IsCancellationRequested) { finalStatus = OperationStatus.Cancelled; break; }
            var intent = await journal.RecordIntentAsync(operation.Id, target.Id, CancellationToken.None);
            if (!intent.IsSuccess) { finalStatus = OperationStatus.Interrupted; break; }
            OperationItemStatus status;
            try
            {
                var restored = await RestoreAsync(plan, target, cancellationToken);
                status = restored.IsSuccess
                    ? restored.Value ? OperationItemStatus.Succeeded : OperationItemStatus.Unknown
                    : OperationItemStatus.Failed;
                if (restored.Error is { } error && journal is IOperationDiagnostics diagnostics)
                    await diagnostics.RecordIssueAsync(operation.Id, target.Id, error.Code, CancellationToken.None);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                status = OperationItemStatus.Cancelled;
            }
            var completed = clock.GetUtcNow();
            var item = new OperationItemResult(target.Id, status, null,
                completed >= intent.Value!.RecordedUtc ? completed : intent.Value.RecordedUtc);
            var recorded = await journal.RecordResultAsync(operation.Id, item, CancellationToken.None);
            if (!recorded.IsSuccess) { finalStatus = OperationStatus.Interrupted; break; }
            operation.AddResult(item);
            if (status == OperationItemStatus.Succeeded) { succeeded++; continue; }
            finalStatus = status switch
            {
                OperationItemStatus.Unknown => OperationStatus.Interrupted,
                OperationItemStatus.Cancelled => OperationStatus.Cancelled,
                _ => succeeded > 0 ? OperationStatus.Partial : OperationStatus.Failed
            };
            break;
        }
        operation.TransitionTo(finalStatus, clock.GetUtcNow());
        return await journal.SaveAsync(operation, CancellationToken.None);
    }

    private async ValueTask<Outcome<bool>> RestoreAsync(RestorePlan plan, RestoreTarget target,
        CancellationToken cancellationToken)
    {
        if (!IsCurrent(plan)) return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
        var checkedPath = await planBuilder.CheckAsync(target, cancellationToken);
        if (!checkedPath.IsSuccess) return checkedPath;
        var artifact = target.Artifact;
        var source = new ModelSourceReference(artifact.RelativeDestination, artifact.Repository,
            artifact.ImmutableRevision, artifact.RemoteFileName);
        var download = await repository.OpenDownloadAsync(source, cancellationToken);
        if (!download.IsSuccess) return Outcome<bool>.Failure(download.Error!.Code);
        await using var remote = download.Value!;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var remaining = plan.ExpiresUtc - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero) return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
        budget.CancelAfter(remaining);
        try
        {
            var opened = await stager.OpenAsync(target, budget.Token);
            if (!opened.IsSuccess) return Outcome<bool>.Failure(opened.Error!.Code);
            await using var stage = opened.Value!;
            var measured = await RecoveryHash.CopyAsync(remote, stage.Content, artifact.SizeBytes, budget.Token);
            if (!measured.IsSuccess) return Outcome<bool>.Failure(measured.Error!.Code);
            if (!RecoveryHash.Equal(measured.Value!, artifact.Sha256) || !IsCurrent(plan))
                return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
            return await stage.CommitAsync(budget.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
        }
    }

    private bool IsCurrent(RestorePlan plan)
    {
        var now = clock.GetUtcNow();
        return plan.CreatedUtc <= now && now < plan.ExpiresUtc;
    }
}
