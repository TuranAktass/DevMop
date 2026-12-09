using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore : IScanRepository
{
    public ValueTask<Outcome<ScanRoot>> SaveRootAsync(ScanRoot root, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        return UseAsync(connection =>
        {
            var rows = Execute(connection, null, """
                INSERT INTO scan_roots (id,path,created,enabled) VALUES ($id,$path,$created,$enabled)
                ON CONFLICT(id) DO UPDATE SET enabled=excluded.enabled
                WHERE scan_roots.path=excluded.path AND scan_roots.created=excluded.created;
                """, ("$id", Key(root.Id)), ("$path", root.Path), ("$created", root.CreatedUtc.UtcTicks),
                ("$enabled", root.IsEnabled));
            return rows == 1 ? Outcome<ScanRoot>.Success(root) : Outcome<ScanRoot>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<ScanSession>> SaveSessionAsync(ScanSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return UseAsync(connection =>
        {
            var rows = Execute(connection, null, """
                INSERT INTO scan_sessions (id,root_id,created,status,finished) VALUES ($id,$root,$created,$status,$finished)
                ON CONFLICT(id) DO UPDATE SET status=excluded.status,finished=excluded.finished
                WHERE scan_sessions.root_id=excluded.root_id AND scan_sessions.created=excluded.created
                  AND (scan_sessions.status = $pending OR (scan_sessions.status = $running AND excluded.status <> $pending)
                    OR (scan_sessions.status=excluded.status AND scan_sessions.finished IS excluded.finished));
                """, ("$id", Key(session.Id)), ("$root", Key(session.ScanRootId)), ("$created", session.CreatedUtc.UtcTicks),
                ("$status", (int)session.Status), ("$finished", session.FinishedUtc?.UtcTicks),
                ("$pending", (int)ScanStatus.Pending), ("$running", (int)ScanStatus.Running));
            return rows == 1 ? Outcome<ScanSession>.Success(session)
                : Outcome<ScanSession>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<StorageSnapshot>> SaveSnapshotAsync(StorageSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return UseAsync(connection =>
        {
            Execute(connection, null, """
                INSERT INTO snapshots (id,session_id,scope,logical_bytes,allocated_bytes,captured)
                VALUES ($id,$session,$scope,$logical,$allocated,$captured);
                """, ("$id", Key(snapshot.Id)), ("$session", Key(snapshot.ScanSessionId)), ("$scope", snapshot.ScopePath),
                ("$logical", snapshot.Size.LogicalBytes), ("$allocated", snapshot.Size.AllocatedBytes),
                ("$captured", snapshot.CapturedUtc.UtcTicks));
            return Outcome<StorageSnapshot>.Success(snapshot);
        }, cancellationToken);
    }

    public ValueTask<Outcome<ScanRoot>> GetRootAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, "SELECT path,created,enabled FROM scan_roots WHERE id=$id;", ("$id", Key(id)));
            using var row = query.ExecuteReader();
            return row.Read()
                ? Outcome<ScanRoot>.Success(new ScanRoot(id, row.GetString(0), Utc(row.GetInt64(1)), row.GetBoolean(2)))
                : Outcome<ScanRoot>.Failure(ApplicationErrorCode.MissingPath);
        }, cancellationToken);

    public ValueTask<Outcome<ScanSession>> GetSessionAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, "SELECT root_id,created,status,finished FROM scan_sessions WHERE id=$id;",
                ("$id", Key(id)));
            using var row = query.ExecuteReader();
            if (!row.Read()) return Outcome<ScanSession>.Failure(ApplicationErrorCode.MissingPath);
            var session = new ScanSession(id, Guid.Parse(row.GetString(0)), Utc(row.GetInt64(1)));
            var status = (ScanStatus)row.GetInt32(2);
            if (!Enum.IsDefined(status) || (row.IsDBNull(3) != (status is ScanStatus.Pending or ScanStatus.Running)))
                return Outcome<ScanSession>.Failure(ApplicationErrorCode.InvalidInput);
            if (status != ScanStatus.Pending) session.TransitionTo(ScanStatus.Running, session.CreatedUtc);
            if (status is not (ScanStatus.Pending or ScanStatus.Running))
                session.TransitionTo(status, Utc(row.GetInt64(3)));
            return Outcome<ScanSession>.Success(session);
        }, cancellationToken);

    public ValueTask<Outcome<StorageSnapshot>> GetSnapshotAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null,
                "SELECT session_id,scope,logical_bytes,allocated_bytes,captured FROM snapshots WHERE id=$id;", ("$id", Key(id)));
            using var row = query.ExecuteReader();
            return row.Read()
                ? Outcome<StorageSnapshot>.Success(new StorageSnapshot(id, Guid.Parse(row.GetString(0)), row.GetString(1),
                    new StorageSize(row.GetInt64(2), row.IsDBNull(3) ? null : row.GetInt64(3)), Utc(row.GetInt64(4))))
                : Outcome<StorageSnapshot>.Failure(ApplicationErrorCode.MissingPath);
        }, cancellationToken);

    private static string Key(Guid value) => value.ToString("N");
    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);
}
