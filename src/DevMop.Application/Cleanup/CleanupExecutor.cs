using System.Security.Cryptography;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Cleanup;

public interface IApprovedEntryRemover
{
    ValueTask<Outcome<bool>> RemoveAsync(ApprovedEntryRemoval removal, CancellationToken cancellationToken);
}

public interface IOperationDiagnostics
{
    ValueTask<Outcome<bool>> RecordIssueAsync(Guid operationId, Guid? memberId, ApplicationErrorCode code,
        CancellationToken cancellationToken);
}

public sealed record CleanupExecutionProgress(int Finished, int Total, int Confirmed,
    OperationItemStatus? LastStatus, ApplicationErrorCode? Issue);

public sealed class ApprovedEntryRemoval
{
    public CleanupIdentitySnapshot Observation { get; }
    public CleanupAction Action { get; }
    public DateTimeOffset ExpiresUtc { get; }

    internal ApprovedEntryRemoval(CleanupIdentitySnapshot observation, CleanupAction action, DateTimeOffset expiresUtc)
    {
        Observation = observation;
        Action = action;
        ExpiresUtc = expiresUtc;
    }
}

/// <summary>Executes only the entries and action frozen in an explicitly approved cleanup plan.</summary>
public sealed class CleanupExecutor(IMutationLock mutationLock, IOperationJournal journal,
    CleanupPlanApprovalService approval, CleanupPathBoundary boundary, CleanupIdentityValidator identities,
    GitIndexProtection git, IApprovedEntryRemover permanent, TimeProvider clock,
    IApprovedEntryRemover? recycle = null)
{
    public async ValueTask<Outcome<OperationExecution>> ExecuteAsync(ApprovedCleanupPlan reviewed,
        CancellationToken cancellationToken = default, IProgress<CleanupExecutionProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = reviewed.Plan;
        var remover = plan.Action switch
        {
            CleanupAction.PermanentlyDelete => permanent,
            CleanupAction.Recycle => recycle,
            _ => null
        };
        if (remover is null) return Outcome<OperationExecution>.Failure(ApplicationErrorCode.Unsupported);
        if (plan.Action == CleanupAction.Recycle &&
            plan.Targets.Any(target => target.Snapshot.Entry.Kind != FileSystemEntryKind.File || !target.Descendants.IsEmpty))
            return Outcome<OperationExecution>.Failure(ApplicationErrorCode.Unsupported);
        var acquired = await mutationLock.AcquireAsync(cancellationToken);
        if (!acquired.IsSuccess) return Outcome<OperationExecution>.Failure(acquired.Error!.Code);
        await using var lease = acquired.Value!;

        var validated = await approval.RevalidateAsync(reviewed, cancellationToken);
        if (!validated.IsSuccess) return Outcome<OperationExecution>.Failure(validated.Error!.Code);
        var started = clock.GetUtcNow();
        var operation = new OperationExecution(Guid.NewGuid(), plan.Id, started);
        operation.TransitionTo(OperationStatus.Running, started);
        var saved = await journal.SaveAsync(operation, cancellationToken);
        if (!saved.IsSuccess) return Outcome<OperationExecution>.Failure(saved.Error!.Code);

        var finalStatus = OperationStatus.Completed;
        int succeeded = 0;
        int finished = 0;
        int total = plan.Targets.Sum(target => target.Descendants.Length + 1);
        progress?.Report(new CleanupExecutionProgress(finished, total, succeeded, null, null));
        try
        {
            foreach (var target in plan.Targets)
            {
                var fresh = await approval.RevalidateTargetAsync(target, cancellationToken);
                if (!fresh.IsSuccess)
                {
                    await ReportIssueAsync(target.CandidateId, fresh.Error!.Code);
                    finalStatus = FailureStatus(succeeded);
                    break;
                }

                var expectedDirectories = target.Descendants
                    .Where(entry => entry.Kind == FileSystemEntryKind.Directory)
                    .ToDictionary(entry => entry.Path, entry => entry.Fingerprint.Identity, StringComparer.Ordinal);
                var root = target.Snapshot.Entry;
                if (root.Kind == FileSystemEntryKind.Directory)
                    expectedDirectories.Add(root.Path, root.Fingerprint!.Identity);
                foreach (var ancestor in target.Snapshot.Ancestors)
                    expectedDirectories.Add(ancestor.Path, ancestor.Identity);

                var entries = target.Descendants.OrderByDescending(entry => entry.Path.Length)
                    .Append(new CleanupMember(root.Path, root.Kind, root.Fingerprint!));
                foreach (var entry in entries)
                {
                    var id = entry.Path == root.Path ? target.CandidateId : MemberId(target.CandidateId, entry.Path);
                    var observation = await ObserveMemberAsync(entry, expectedDirectories, cancellationToken);
                    if (!observation.IsSuccess || clock.GetUtcNow() >= plan.ExpiresUtc)
                    {
                        await ReportIssueAsync(id, observation.Error?.Code ?? ApplicationErrorCode.StaleState);
                        finalStatus = FailureStatus(succeeded);
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var intent = await journal.RecordIntentAsync(operation.Id, id, CancellationToken.None);
                    if (!intent.IsSuccess)
                    {
                        await ReportIssueAsync(id, intent.Error!.Code);
                        finalStatus = OperationStatus.Interrupted;
                        break;
                    }

                    OperationItemStatus status;
                    ApplicationErrorCode? issue = null;
                    try
                    {
                        var attempted = await remover.RemoveAsync(new ApprovedEntryRemoval(observation.Value!, plan.Action, plan.ExpiresUtc),
                            cancellationToken);
                        status = attempted.IsSuccess
                            ? attempted.Value ? OperationItemStatus.Succeeded : OperationItemStatus.Unknown
                            : OperationItemStatus.Failed;
                        issue = attempted.Error?.Code;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        status = OperationItemStatus.Cancelled;
                    }
                    var result = new OperationItemResult(id, status, null, Latest(clock.GetUtcNow(), intent.Value!.RecordedUtc));
                    var recorded = await journal.RecordResultAsync(operation.Id, result, CancellationToken.None);
                    if (!recorded.IsSuccess)
                    {
                        await ReportIssueAsync(id, recorded.Error!.Code);
                        finalStatus = OperationStatus.Interrupted;
                        break;
                    }
                    operation.AddResult(result);
                    finished++;
                    if (issue is { } code) await ReportIssueAsync(id, code);
                    if (status == OperationItemStatus.Succeeded)
                    {
                        succeeded++;
                        progress?.Report(new CleanupExecutionProgress(finished, total, succeeded, status, null));
                        continue;
                    }
                    progress?.Report(new CleanupExecutionProgress(finished, total, succeeded, status, issue));
                    finalStatus = status switch
                    {
                        OperationItemStatus.Cancelled => OperationStatus.Cancelled,
                        OperationItemStatus.Unknown => OperationStatus.Interrupted,
                        _ => FailureStatus(succeeded)
                    };
                    break;
                }
                if (finalStatus != OperationStatus.Completed) break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            finalStatus = OperationStatus.Cancelled;
        }

        operation.TransitionTo(finalStatus, Latest(clock.GetUtcNow(), started));
        var completed = await journal.SaveAsync(operation, CancellationToken.None);
        return completed.IsSuccess ? Outcome<OperationExecution>.Success(operation) : completed;

        async ValueTask ReportIssueAsync(Guid memberId, ApplicationErrorCode code)
        {
            progress?.Report(new CleanupExecutionProgress(finished, total, succeeded, null, code));
            if (journal is IOperationDiagnostics diagnostic)
                await diagnostic.RecordIssueAsync(operation.Id, memberId, code, CancellationToken.None);
        }
    }

    private async ValueTask<Outcome<CleanupIdentitySnapshot>> ObserveMemberAsync(CleanupMember entry,
        Dictionary<string, string> expectedDirectories, CancellationToken cancellationToken)
    {
        var authorization = boundary.Validate(entry.Path, cancellationToken);
        if (!authorization.IsSuccess) return Outcome<CleanupIdentitySnapshot>.Failure(authorization.Error!.Code);
        var result = await identities.CaptureAsync(authorization.Value!, cancellationToken);
        if (!result.IsSuccess) return result;
        var current = result.Value!;
        if (current.Entry.Path != entry.Path || current.Entry.Kind != entry.Kind ||
            current.Entry.Fingerprint?.Identity != entry.Fingerprint.Identity ||
            (entry.Kind == FileSystemEntryKind.File && current.Entry.Fingerprint != entry.Fingerprint) ||
            current.Ancestors.Any(ancestor => !expectedDirectories.TryGetValue(ancestor.Path, out var identity) ||
                identity != ancestor.Identity))
            return Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.StaleState);

        var tracked = await git.CheckAsync(current, cancellationToken);
        if (!tracked.IsSuccess || tracked.Value is GitPathStatus.Tracked or GitPathStatus.RepositoryRoot)
            return Outcome<CleanupIdentitySnapshot>.Failure(ApplicationErrorCode.SafetyBlocked);
        return result;
    }

    internal static Guid MemberId(Guid candidate, string path)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate.ToString("N") + path));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static OperationStatus FailureStatus(int succeeded) =>
        succeeded > 0 ? OperationStatus.Partial : OperationStatus.Failed;

    private static DateTimeOffset Latest(DateTimeOffset first, DateTimeOffset second) => first >= second ? first : second;
}
