using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore
{
    public ValueTask<Outcome<RestorePlanReceipt>> SaveRestoreReceiptAsync(RestorePlanReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return UseAsync(connection =>
        {
            if (receipt.Id == Guid.Empty || receipt.ManifestId == Guid.Empty || receipt.TargetIds.IsDefaultOrEmpty)
                return Outcome<RestorePlanReceipt>.Failure(ApplicationErrorCode.InvalidInput);
            var contents = JsonSerializer.Serialize(receipt);
            var rows = Execute(connection, null, """
                INSERT INTO restore_plan_receipts (id,review) VALUES ($id,$review)
                ON CONFLICT(id) DO UPDATE SET review=excluded.review WHERE restore_plan_receipts.review=excluded.review;
                """, ("$id", Key(receipt.Id)), ("$review", contents));
            return rows == 1 ? Outcome<RestorePlanReceipt>.Success(receipt)
                : Outcome<RestorePlanReceipt>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<RestorePlanReceipt>> GetRestoreReceiptAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, """
                SELECT CASE WHEN length(review) <= $max THEN review ELSE NULL END
                FROM restore_plan_receipts WHERE id=$id;
                """, ("$max", MaximumReviewCharacters), ("$id", Key(id)));
            using var row = query.ExecuteReader();
            if (!row.Read()) return Outcome<RestorePlanReceipt>.Failure(ApplicationErrorCode.MissingPath);
            if (row.IsDBNull(0)) return Outcome<RestorePlanReceipt>.Failure(ApplicationErrorCode.Unavailable);
            var receipt = JsonSerializer.Deserialize<RestorePlanReceipt>(row.GetString(0));
            return receipt is not null && receipt.Id == id && !string.IsNullOrWhiteSpace(receipt.ProjectRoot)
                ? Outcome<RestorePlanReceipt>.Success(receipt)
                : Outcome<RestorePlanReceipt>.Failure(ApplicationErrorCode.InvalidInput);
        }, cancellationToken);
}
