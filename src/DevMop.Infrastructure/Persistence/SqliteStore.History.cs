using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Infrastructure.Persistence;

public sealed record ScanHistoryEntry(Guid Id, DateTimeOffset CapturedUtc, ScanStatus Status, int Roots, int Projects,
    int Proposals, int Warnings, long? LogicalBytes, long? AllocatedBytes);

public sealed record OperationHistoryEntry(Guid Id, Guid PlanId, DateTimeOffset CreatedUtc, OperationStatus Status,
    int Confirmed, int Unresolved, int Other);

public sealed record WorkspaceHistory(ImmutableArray<ScanHistoryEntry> Scans, ImmutableArray<OperationHistoryEntry> Operations);

public sealed partial class SqliteStore
{
    public ValueTask<Outcome<ImmutableArray<ScanRoot>>> ListRootsAsync(CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, "SELECT id,path,created,enabled FROM scan_roots ORDER BY path,id;");
            using var row = query.ExecuteReader();
            var roots = ImmutableArray.CreateBuilder<ScanRoot>();
            while (row.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                roots.Add(new ScanRoot(Guid.Parse(row.GetString(0)), row.GetString(1), Utc(row.GetInt64(2)), row.GetBoolean(3)));
            }
            return Outcome<ImmutableArray<ScanRoot>>.Success(roots.ToImmutable());
        }, cancellationToken);

    public ValueTask<Outcome<ImmutableArray<ExclusionRule>>> ListExclusionsAsync(CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, "SELECT id,path,scope FROM exclusion_rules ORDER BY path,id;");
            using var row = query.ExecuteReader();
            var rules = ImmutableArray.CreateBuilder<ExclusionRule>();
            while (row.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var scope = (ExclusionScope)row.GetInt32(2);
                if (!Enum.IsDefined(scope)) return Outcome<ImmutableArray<ExclusionRule>>.Failure(ApplicationErrorCode.InvalidInput);
                rules.Add(new ExclusionRule(Guid.Parse(row.GetString(0)), row.GetString(1), scope));
            }
            return Outcome<ImmutableArray<ExclusionRule>>.Success(rules.ToImmutable());
        }, cancellationToken);

    public ValueTask<Outcome<bool>> ReplaceExclusionsAsync(ImmutableArray<ExclusionRule> exclusions,
        CancellationToken cancellationToken = default) => UseAsync(connection =>
    {
        if (exclusions.IsDefault || exclusions.Length > 1024)
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        using var transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, "DELETE FROM exclusion_rules;");
        foreach (var rule in exclusions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rule is null || !Enum.IsDefined(rule.Scope)) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            Execute(connection, transaction, "INSERT INTO exclusion_rules (id,path,scope) VALUES ($id,$path,$scope);",
                ("$id", Key(rule.Id)), ("$path", rule.Pattern), ("$scope", (int)rule.Scope));
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return Outcome<bool>.Success(true);
    }, cancellationToken);

    public ValueTask<Outcome<ScanHistoryEntry>> SaveScanSummaryAsync(ScanRunResult scan, int roots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return UseAsync(connection =>
        {
            if (roots < 0 || scan.Status is not (ScanStatus.Completed or ScanStatus.Partial or ScanStatus.Cancelled or ScanStatus.Failed))
                return Outcome<ScanHistoryEntry>.Failure(ApplicationErrorCode.InvalidInput);
            var observed = new ScanHistoryEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, scan.Status, roots,
                scan.Discovery.Projects.Length, scan.Proposals.Length, scan.Warnings.Length,
                scan.Storage?.LogicalBytes, scan.Storage?.AllocatedBytes);
            Execute(connection, null, """
                INSERT INTO scan_summaries (id,captured,status,roots,projects,proposals,warnings,logical_bytes,allocated_bytes)
                VALUES ($id,$captured,$status,$roots,$projects,$proposals,$warnings,$logical,$allocated);
                """, ("$id", Key(observed.Id)), ("$captured", observed.CapturedUtc.UtcTicks), ("$status", (int)observed.Status),
                ("$roots", observed.Roots), ("$projects", observed.Projects), ("$proposals", observed.Proposals),
                ("$warnings", observed.Warnings), ("$logical", observed.LogicalBytes), ("$allocated", observed.AllocatedBytes));
            return Outcome<ScanHistoryEntry>.Success(observed);
        }, cancellationToken);
    }

    public ValueTask<Outcome<WorkspaceHistory>> ReadHistoryAsync(int limit = 50, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            if (limit is < 1 or > 500) return Outcome<WorkspaceHistory>.Failure(ApplicationErrorCode.InvalidInput);
            using var transaction = connection.BeginTransaction(deferred: true);
            var scans = ImmutableArray.CreateBuilder<ScanHistoryEntry>();
            using (var query = Command(connection, transaction, """
                SELECT id,captured,status,roots,projects,proposals,warnings,logical_bytes,allocated_bytes
                FROM scan_summaries ORDER BY captured DESC,id LIMIT $limit;
                """, ("$limit", limit)))
            using (var row = query.ExecuteReader())
            {
                while (row.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    scans.Add(new ScanHistoryEntry(Guid.Parse(row.GetString(0)), Utc(row.GetInt64(1)),
                        (ScanStatus)row.GetInt32(2), row.GetInt32(3), row.GetInt32(4), row.GetInt32(5), row.GetInt32(6),
                        row.IsDBNull(7) ? null : row.GetInt64(7), row.IsDBNull(8) ? null : row.GetInt64(8)));
                }
            }
            var operations = ImmutableArray.CreateBuilder<OperationHistoryEntry>();
            using (var query = Command(connection, transaction, """
                WITH recent AS (SELECT id,plan_id,created,status FROM operations ORDER BY created DESC,id LIMIT $limit)
                SELECT recent.id,recent.plan_id,recent.created,recent.status,
                       SUM(CASE WHEN items.status=$confirmed THEN 1 ELSE 0 END),
                       SUM(CASE WHEN items.candidate_id IS NOT NULL AND (items.status IS NULL OR items.status=$unknown)
                                    THEN 1 ELSE 0 END),
                       SUM(CASE WHEN items.status IS NOT NULL AND items.status NOT IN ($confirmed,$unknown) THEN 1 ELSE 0 END)
                FROM recent LEFT JOIN operation_items items ON recent.id=items.operation_id
                GROUP BY recent.id,recent.plan_id,recent.created,recent.status ORDER BY recent.created DESC,recent.id;
                """, ("$limit", limit), ("$confirmed", (int)OperationItemStatus.Succeeded),
                ("$unknown", (int)OperationItemStatus.Unknown)))
            using (var row = query.ExecuteReader())
            {
                while (row.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    operations.Add(new OperationHistoryEntry(Guid.Parse(row.GetString(0)), Guid.Parse(row.GetString(1)),
                        Utc(row.GetInt64(2)), (OperationStatus)row.GetInt32(3), row.GetInt32(4), row.GetInt32(5), row.GetInt32(6)));
                }
            }
            return Outcome<WorkspaceHistory>.Success(new WorkspaceHistory(scans.ToImmutable(), operations.ToImmutable()));
        }, cancellationToken);
}
