using System.Text.Json;
using DevMop.Application.Contracts;
using Microsoft.Data.Sqlite;

namespace DevMop.Infrastructure.Persistence;

/// <summary>Owns the local SQLite schema and connection settings for DevMop state.</summary>
public sealed partial class SqliteStore
{
    private const int SchemaVersion = 7;
    private const int BusyTimeoutSeconds = 3;
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly string _connectionString;

    public SqliteStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("A fully qualified state directory is required.", nameof(directory));
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _databasePath = Path.Combine(_directory, "devmop.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = BusyTimeoutSeconds,
            Pooling = false
        }.ToString();
    }

    public ValueTask<Outcome<bool>> InitializeAsync(CancellationToken cancellationToken = default) =>
        UseAsync(connection => Outcome<bool>.Success(true), cancellationToken);

    private ValueTask<Outcome<T>> UseAsync<T>(Func<SqliteConnection, Outcome<T>> operation,
        CancellationToken cancellationToken) => new(Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!PrepareDirectory(cancellationToken)) return Outcome<T>.Failure(ApplicationErrorCode.SafetyBlocked);
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            cancellationToken.ThrowIfCancellationRequested();
            Execute(connection, null, "PRAGMA busy_timeout = 3000; PRAGMA synchronous = FULL; PRAGMA trusted_schema = OFF;");
            var migration = Migrate(connection, cancellationToken);
            if (migration is { } error) return Outcome<T>.Failure(error);
            cancellationToken.ThrowIfCancellationRequested();
            return operation(connection);
        }
        catch (SqliteException error) { return Outcome<T>.Failure(Map(error.SqliteErrorCode)); }
        catch (UnauthorizedAccessException) { return Outcome<T>.Failure(ApplicationErrorCode.AccessDenied); }
        catch (IOException) { return Outcome<T>.Failure(ApplicationErrorCode.IoFailure); }
        catch (JsonException) { return Outcome<T>.Failure(ApplicationErrorCode.InvalidInput); }
        catch (ArgumentException) { return Outcome<T>.Failure(ApplicationErrorCode.InvalidInput); }
        catch (FormatException) { return Outcome<T>.Failure(ApplicationErrorCode.InvalidInput); }
    }));

    private bool PrepareDirectory(CancellationToken cancellationToken)
    {
        var current = Path.GetPathRoot(_directory)!;
        if (OperatingSystem.IsWindows() && (current.Length != 3 || !char.IsAsciiLetter(current[0]) || current[1] != ':'))
            return false;
        if (!Directory.Exists(current) || (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            return false;
        foreach (var part in _directory[current.Length..].Split(Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            cancellationToken.ThrowIfCancellationRequested();
            current = Path.Combine(current, part);
            var attributes = AttributesIfPresent(current);
            if (attributes is null)
            {
                Directory.CreateDirectory(current);
                attributes = File.GetAttributes(current);
            }
            if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return false;
        }
        foreach (var file in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm", _databasePath + "-journal" })
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (AttributesIfPresent(file) is { } attributes &&
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return false;
        }
        return true;
    }

    private static FileAttributes? AttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static ApplicationErrorCode? Migrate(SqliteConnection connection, CancellationToken cancellationToken)
    {
        int version = GetVersion(null);
        if (version is < 0 or > SchemaVersion) return ApplicationErrorCode.Unsupported;
        using (var mode = Command(connection, null, "PRAGMA journal_mode;"))
        {
            if (!string.Equals((string?)mode.ExecuteScalar(), "wal", StringComparison.OrdinalIgnoreCase))
            {
                using var enable = Command(connection, null, "PRAGMA journal_mode = WAL;");
                if (!string.Equals((string?)enable.ExecuteScalar(), "wal", StringComparison.OrdinalIgnoreCase))
                    return ApplicationErrorCode.Unavailable;
            }
        }

        if (version == SchemaVersion) return null;

        using var transaction = connection.BeginTransaction(deferred: false);
        version = GetVersion(transaction);
        cancellationToken.ThrowIfCancellationRequested();
        if (version == SchemaVersion) return null;
        if (version is < 0 or > SchemaVersion) return ApplicationErrorCode.Unsupported;
        if (version == 0) Execute(connection, transaction, InitialSchema);
        if (version < 2) Execute(connection, transaction,
            "CREATE TABLE prepared_plan_receipts (id TEXT PRIMARY KEY, review TEXT NOT NULL);");
        if (version < 3) Execute(connection, transaction, """
            CREATE TABLE scan_summaries (
                id TEXT PRIMARY KEY, captured INTEGER NOT NULL, status INTEGER NOT NULL, roots INTEGER NOT NULL,
                projects INTEGER NOT NULL, proposals INTEGER NOT NULL, warnings INTEGER NOT NULL,
                logical_bytes INTEGER, allocated_bytes INTEGER);
            CREATE INDEX scan_summary_recent ON scan_summaries(captured DESC);
            CREATE TABLE exclusion_rules (id TEXT PRIMARY KEY, path TEXT NOT NULL, scope INTEGER NOT NULL);
            """);
        if (version < 4) Execute(connection, transaction, """
            CREATE TABLE operation_issues (
                row_id INTEGER PRIMARY KEY, operation_id TEXT NOT NULL REFERENCES operations(id),
                candidate_id TEXT, code INTEGER NOT NULL, recorded INTEGER NOT NULL);
            CREATE INDEX operation_issues_by_operation ON operation_issues(operation_id,row_id);
            """);
        if (version < 5) Execute(connection, transaction,
            "CREATE TABLE restore_plan_receipts (id TEXT PRIMARY KEY, review TEXT NOT NULL);");
        if (version < 6) Execute(connection, transaction, """
            CREATE TABLE lifecycle_reviews (
                id TEXT PRIMARY KEY, project_id TEXT NOT NULL, kind INTEGER NOT NULL,
                hibernate_id TEXT REFERENCES lifecycle_reviews(id), review TEXT NOT NULL);
            CREATE INDEX lifecycle_reviews_by_project ON lifecycle_reviews(project_id,kind,hibernate_id);
            """);
        if (version < 7) Execute(connection, transaction, """
            CREATE TABLE discovery_roots (path_key TEXT PRIMARY KEY, path TEXT NOT NULL, mode INTEGER NOT NULL);
            CREATE TABLE discovery_overrides (path_key TEXT PRIMARY KEY, path TEXT NOT NULL,
                correction INTEGER NOT NULL, project_path TEXT);
            """);
        Execute(connection, transaction, "PRAGMA user_version = 7;");
        transaction.Commit();
        return null;

        int GetVersion(SqliteTransaction? current)
        {
            using var query = Command(connection, current, "PRAGMA user_version;");
            return Convert.ToInt32(query.ExecuteScalar());
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static ApplicationErrorCode Map(int error) => error switch
    {
        5 or 6 or 19 => ApplicationErrorCode.Conflict,
        8 or 23 => ApplicationErrorCode.AccessDenied,
        11 or 26 => ApplicationErrorCode.InvalidInput,
        _ => ApplicationErrorCode.IoFailure
    };

    private const string InitialSchema = """
        CREATE TABLE scan_roots (
            id TEXT PRIMARY KEY, path TEXT NOT NULL, created INTEGER NOT NULL, enabled INTEGER NOT NULL);
        CREATE TABLE scan_sessions (
            id TEXT PRIMARY KEY, root_id TEXT NOT NULL REFERENCES scan_roots(id),
            created INTEGER NOT NULL, status INTEGER NOT NULL, finished INTEGER);
        CREATE TABLE snapshots (
            id TEXT PRIMARY KEY, session_id TEXT NOT NULL REFERENCES scan_sessions(id),
            scope TEXT NOT NULL, logical_bytes INTEGER NOT NULL CHECK (logical_bytes >= 0),
            allocated_bytes INTEGER CHECK (allocated_bytes >= 0), captured INTEGER NOT NULL);
        CREATE TABLE cleanup_plans (
            id TEXT PRIMARY KEY, content_hash TEXT NOT NULL, created INTEGER NOT NULL, expires INTEGER NOT NULL,
            status INTEGER NOT NULL, approved INTEGER, items TEXT NOT NULL);
        CREATE TABLE operations (
            id TEXT PRIMARY KEY, plan_id TEXT NOT NULL, created INTEGER NOT NULL, status INTEGER NOT NULL, finished INTEGER);
        CREATE UNIQUE INDEX operation_plan_id ON operations(plan_id);
        CREATE TABLE operation_items (
            operation_id TEXT NOT NULL REFERENCES operations(id), candidate_id TEXT NOT NULL,
            intent INTEGER, status INTEGER, reclaimed INTEGER, recorded INTEGER,
            PRIMARY KEY (operation_id, candidate_id));
        CREATE TABLE recovery_manifests (
            id TEXT PRIMARY KEY, project_id TEXT NOT NULL, created INTEGER NOT NULL, schema_version INTEGER NOT NULL,
            artifacts TEXT NOT NULL);
        """;
}
