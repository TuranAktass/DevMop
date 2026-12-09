using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore
{
    public ValueTask<Outcome<DiscoveryOptions>> ReadDiscoveryPreferencesAsync(CancellationToken token = default) =>
        UseAsync(connection =>
        {
            var modes = ImmutableArray.CreateBuilder<DiscoveryRootMode>();
            var overrides = ImmutableArray.CreateBuilder<DiscoveryOverride>();
            using (var query = Command(connection, null, "SELECT path,mode FROM discovery_roots ORDER BY path_key;"))
            using (var row = query.ExecuteReader())
                while (row.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var mode = (DiscoveryMode)row.GetInt32(1);
                    if (!Enum.IsDefined(mode)) return Outcome<DiscoveryOptions>.Failure(ApplicationErrorCode.InvalidInput);
                    modes.Add(new(row.GetString(0), mode));
                }
            using (var query = Command(connection, null, "SELECT path,correction,project_path FROM discovery_overrides ORDER BY path_key;"))
            using (var row = query.ExecuteReader())
                while (row.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var correction = (DiscoveryCorrection)row.GetInt32(1);
                    if (!Enum.IsDefined(correction)) return Outcome<DiscoveryOptions>.Failure(ApplicationErrorCode.InvalidInput);
                    overrides.Add(new(row.GetString(0), correction, row.IsDBNull(2) ? null : row.GetString(2)));
                }
            return Outcome<DiscoveryOptions>.Success(new() { RootModes = modes.ToImmutable(), Overrides = overrides.ToImmutable() });
        }, token);

    public ValueTask<Outcome<bool>> SaveDiscoveryModeAsync(string path, DiscoveryMode mode, CancellationToken token = default) =>
        UseAsync(connection =>
        {
            if (!TryDiscoveryPath(path, out var canonical) || !Enum.IsDefined(mode))
                return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            Execute(connection, null, """
                INSERT INTO discovery_roots(path_key,path,mode) VALUES($key,$path,$mode)
                ON CONFLICT(path_key) DO UPDATE SET path=excluded.path, mode=excluded.mode;
                """, ("$key", canonical.ToUpperInvariant()), ("$path", canonical), ("$mode", (int)mode));
            return Outcome<bool>.Success(true);
        }, token);

    public ValueTask<Outcome<bool>> SaveDiscoveryOverrideAsync(DiscoveryOverride correction, CancellationToken token = default) =>
        UseAsync(connection =>
        {
            string? project = null;
            if (!TryDiscoveryPath(correction.Path, out var canonical) || !Enum.IsDefined(correction.Correction) ||
                (correction.Correction is DiscoveryCorrection.Associate or DiscoveryCorrection.Merge
                    ? !TryDiscoveryPath(correction.ProjectPath, out project) || string.Equals(canonical, project, StringComparison.OrdinalIgnoreCase)
                    : correction.ProjectPath is not null))
                return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            Execute(connection, null, """
                INSERT INTO discovery_overrides(path_key,path,correction,project_path) VALUES($key,$path,$correction,$project)
                ON CONFLICT(path_key) DO UPDATE SET path=excluded.path, correction=excluded.correction, project_path=excluded.project_path;
                """, ("$key", OverrideKey(canonical, correction.Correction == DiscoveryCorrection.RejectSuggestion)),
                ("$path", canonical), ("$correction", (int)correction.Correction), ("$project", project));
            return Outcome<bool>.Success(true);
        }, token);

    public ValueTask<Outcome<bool>> RemoveDiscoveryOverrideAsync(string path, CancellationToken token = default) =>
        UseAsync(connection =>
        {
            if (!TryDiscoveryPath(path, out var canonical)) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            var removed = Execute(connection, null, "DELETE FROM discovery_overrides WHERE path_key=$key OR path_key=$suggestion;",
                ("$key", OverrideKey(canonical, false)), ("$suggestion", OverrideKey(canonical, true)));
            return removed > 0 ? Outcome<bool>.Success(true) : Outcome<bool>.Failure(ApplicationErrorCode.MissingPath);
        }, token);

    private static string OverrideKey(string path, bool suggestion) => suggestion
        ? "suggestion:" + path.ToUpperInvariant() : path.ToUpperInvariant();

    private static bool TryDiscoveryPath(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            path.Any(char.IsControl) || path.IndexOfAny(['*', '?']) >= 0) return false;
        canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return true;
    }
}
