using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore : IOperationJournal
{
    public ValueTask<Outcome<OperationExecution>> SaveAsync(OperationExecution operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return UseAsync(connection =>
        {
            var rows = Execute(connection, null, """
                INSERT INTO operations (id,plan_id,created,status,finished)
                SELECT $id,$plan,$created,$status,$finished
                WHERE $status IN ($pending,$running) OR EXISTS (SELECT 1 FROM operations WHERE id=$id)
                ON CONFLICT(id) DO UPDATE SET status=excluded.status,finished=excluded.finished
                WHERE operations.plan_id=excluded.plan_id AND operations.created=excluded.created
                  AND ((operations.status=excluded.status AND operations.finished IS excluded.finished)
                    OR (operations.status=$pending AND excluded.status IN ($running,$cancelled))
                    OR (operations.status=$running AND excluded.status <> $pending))
                  AND (excluded.status IN ($pending,$running,$interrupted)
                       OR NOT EXISTS (SELECT 1 FROM operation_items WHERE operation_id=$id AND status IS NULL))
                  AND (excluded.status <> $completed OR
                       (EXISTS (SELECT 1 FROM operation_items WHERE operation_id=$id)
                        AND NOT EXISTS (SELECT 1 FROM operation_items WHERE operation_id=$id AND status <> $succeeded)));
                """, ("$id", Key(operation.Id)), ("$plan", Key(operation.PlanId)), ("$created", operation.CreatedUtc.UtcTicks),
                ("$status", (int)operation.Status), ("$finished", operation.FinishedUtc?.UtcTicks),
                ("$pending", (int)OperationStatus.Pending), ("$running", (int)OperationStatus.Running),
                ("$cancelled", (int)OperationStatus.Cancelled), ("$interrupted", (int)OperationStatus.Interrupted),
                ("$completed", (int)OperationStatus.Completed), ("$succeeded", (int)OperationItemStatus.Succeeded));
            return rows == 1 ? Outcome<OperationExecution>.Success(operation)
                : Outcome<OperationExecution>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<JournalIntent>> RecordIntentAsync(Guid operationId, Guid candidateId,
        CancellationToken cancellationToken) => UseAsync(connection =>
    {
        if (operationId == Guid.Empty || candidateId == Guid.Empty)
            return Outcome<JournalIntent>.Failure(ApplicationErrorCode.InvalidInput);
        var recorded = DateTimeOffset.UtcNow;
        var rows = Execute(connection, null, """
            INSERT INTO operation_items (operation_id,candidate_id,intent)
            SELECT id,$candidate,$now FROM operations WHERE id=$operation AND status=$running AND created <= $now
            ON CONFLICT(operation_id,candidate_id) DO NOTHING;
            """, ("$candidate", Key(candidateId)), ("$now", recorded.UtcTicks), ("$operation", Key(operationId)),
            ("$running", (int)OperationStatus.Running));
        return rows == 1 ? Outcome<JournalIntent>.Success(new JournalIntent(operationId, candidateId, recorded))
            : Outcome<JournalIntent>.Failure(ApplicationErrorCode.Conflict);
    }, cancellationToken);

    public ValueTask<Outcome<OperationItemResult>> RecordResultAsync(Guid operationId, OperationItemResult result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        return UseAsync(connection =>
        {
            if (operationId == Guid.Empty || !Enum.IsDefined(result.Status))
                return Outcome<OperationItemResult>.Failure(ApplicationErrorCode.InvalidInput);
            var rows = Execute(connection, null, """
                UPDATE operation_items SET status=$status,reclaimed=$reclaimed,recorded=$recorded
                WHERE operation_id=$operation AND candidate_id=$candidate AND status IS NULL
                  AND intent IS NOT NULL AND intent <= $recorded
                  AND EXISTS (SELECT 1 FROM operations WHERE id=$operation AND status=$running);
                """, ("$status", (int)result.Status), ("$reclaimed", result.ActualReclaimedBytes),
                ("$recorded", result.RecordedUtc.UtcTicks), ("$operation", Key(operationId)),
                ("$candidate", Key(result.PlanItemCandidateId)), ("$running", (int)OperationStatus.Running));
            return rows == 1 ? Outcome<OperationItemResult>.Success(result)
                : Outcome<OperationItemResult>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public async ValueTask<Outcome<int>> ReconcileInterruptedAsync(IMutationLock mutationLock,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutationLock);
        var acquired = await mutationLock.AcquireAsync(cancellationToken);
        if (!acquired.IsSuccess) return Outcome<int>.Failure(acquired.Error!.Code);
        await using var lease = acquired.Value!;
        return await UseAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(deferred: false);
            var now = DateTimeOffset.UtcNow.UtcTicks;
            var pending = (int)OperationStatus.Pending;
            var running = (int)OperationStatus.Running;
            Execute(connection, transaction, """
                UPDATE operation_items SET status=$unknown,recorded=MAX(intent,$now)
                WHERE intent IS NOT NULL AND status IS NULL AND operation_id IN
                  (SELECT id FROM operations WHERE status IN ($pending,$running,$interrupted));
                """, ("$unknown", (int)OperationItemStatus.Unknown), ("$now", now), ("$pending", pending), ("$running", running),
                ("$interrupted", (int)OperationStatus.Interrupted));
            var rows = Execute(connection, transaction, """
                UPDATE operations SET status=$interrupted,finished=MAX(created,$now)
                WHERE status IN ($pending,$running);
                """, ("$interrupted", (int)OperationStatus.Interrupted), ("$now", now), ("$pending", pending), ("$running", running));
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return Outcome<int>.Success(rows);
        }, cancellationToken);
    }

    public ValueTask<Outcome<OperationExecution>> GetOperationAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(deferred: true);
            OperationExecution operation;
            OperationStatus status;
            DateTimeOffset? finished;
            using (var query = Command(connection, transaction,
                "SELECT plan_id,created,status,finished FROM operations WHERE id=$id;", ("$id", Key(id))))
            using (var row = query.ExecuteReader())
            {
                if (!row.Read()) return Outcome<OperationExecution>.Failure(ApplicationErrorCode.MissingPath);
                operation = new OperationExecution(id, Guid.Parse(row.GetString(0)), Utc(row.GetInt64(1)));
                status = (OperationStatus)row.GetInt32(2);
                finished = row.IsDBNull(3) ? null : Utc(row.GetInt64(3));
            }
            if (!Enum.IsDefined(status) || (finished is null) != (status is OperationStatus.Pending or OperationStatus.Running))
                return Outcome<OperationExecution>.Failure(ApplicationErrorCode.InvalidInput);

            if (status != OperationStatus.Pending)
                operation.TransitionTo(OperationStatus.Running, operation.CreatedUtc);
            using (var items = Command(connection, transaction, """
                SELECT candidate_id,status,reclaimed,recorded FROM operation_items
                WHERE operation_id=$id AND status IS NOT NULL ORDER BY recorded,candidate_id;
                """, ("$id", Key(id))))
            using (var row = items.ExecuteReader())
            {
                while (row.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var itemStatus = (OperationItemStatus)row.GetInt32(1);
                    if (status == OperationStatus.Pending || !Enum.IsDefined(itemStatus) || row.IsDBNull(3))
                        return Outcome<OperationExecution>.Failure(ApplicationErrorCode.InvalidInput);
                    operation.AddResult(new OperationItemResult(Guid.Parse(row.GetString(0)), itemStatus,
                        row.IsDBNull(2) ? null : row.GetInt64(2), Utc(row.GetInt64(3))));
                }
            }
            if (finished is { } done) operation.TransitionTo(status, done);
            return Outcome<OperationExecution>.Success(operation);
        }, cancellationToken);
}
