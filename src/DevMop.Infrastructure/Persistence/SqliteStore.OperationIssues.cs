using System.Collections.Immutable;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;

namespace DevMop.Infrastructure.Persistence;

public sealed record OperationIssue(Guid? CandidateId, ApplicationErrorCode Code, DateTimeOffset RecordedUtc);

public sealed partial class SqliteStore : IOperationDiagnostics
{
    public ValueTask<Outcome<bool>> RecordIssueAsync(Guid operationId, Guid? memberId, ApplicationErrorCode code,
        CancellationToken cancellationToken) => UseAsync(connection =>
    {
        if (operationId == Guid.Empty || !Enum.IsDefined(code))
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        Execute(connection, null, """
            INSERT INTO operation_issues (operation_id,candidate_id,code,recorded) VALUES ($id,$member,$code,$time);
            """, ("$id", Key(operationId)), ("$member", memberId is { } member ? Key(member) : null),
            ("$code", (int)code), ("$time", DateTimeOffset.UtcNow.UtcTicks));
        return Outcome<bool>.Success(true);
    }, cancellationToken);

    public ValueTask<Outcome<ImmutableArray<OperationIssue>>> ReadOperationIssuesAsync(Guid operationId,
        CancellationToken cancellationToken = default) => UseAsync(connection =>
    {
        var issues = ImmutableArray.CreateBuilder<OperationIssue>();
        using var query = Command(connection, null, """
            SELECT candidate_id,code,recorded FROM operation_issues WHERE operation_id=$id ORDER BY row_id;
            """, ("$id", Key(operationId)));
        using var row = query.ExecuteReader();
        while (row.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = (ApplicationErrorCode)row.GetInt32(1);
            if (!Enum.IsDefined(code)) return Outcome<ImmutableArray<OperationIssue>>.Failure(ApplicationErrorCode.InvalidInput);
            issues.Add(new OperationIssue(row.IsDBNull(0) ? null : Guid.Parse(row.GetString(0)), code, Utc(row.GetInt64(2))));
        }
        return Outcome<ImmutableArray<OperationIssue>>.Success(issues.ToImmutable());
    }, cancellationToken);
}
