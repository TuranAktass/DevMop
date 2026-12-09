using System.Text.Json;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore
{
    private const int MaximumReviewCharacters = 4 * 1024 * 1024;

    public ValueTask<Outcome<CleanupPlanReceipt>> SaveReceiptAsync(CleanupPlanReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return UseAsync(connection =>
        {
            if (receipt.Id == Guid.Empty || receipt.Selections.IsDefaultOrEmpty || receipt.Roots.IsDefaultOrEmpty ||
                receipt.Exclusions.IsDefault)
                return Outcome<CleanupPlanReceipt>.Failure(ApplicationErrorCode.InvalidInput);
            var contents = JsonSerializer.Serialize(receipt);
            if (contents.Length > MaximumReviewCharacters)
                return Outcome<CleanupPlanReceipt>.Failure(ApplicationErrorCode.Unavailable);
            var rows = Execute(connection, null, """
                INSERT INTO prepared_plan_receipts (id,review) VALUES ($id,$review)
                ON CONFLICT(id) DO UPDATE SET review=excluded.review
                WHERE prepared_plan_receipts.review=excluded.review;
                """, ("$id", Key(receipt.Id)), ("$review", contents));
            return rows == 1 ? Outcome<CleanupPlanReceipt>.Success(receipt)
                : Outcome<CleanupPlanReceipt>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<CleanupPlanReceipt>> GetReceiptAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, """
                SELECT CASE WHEN length(review) <= $max THEN review ELSE NULL END
                FROM prepared_plan_receipts WHERE id=$id;
                """, ("$max", MaximumReviewCharacters), ("$id", Key(id)));
            using var row = query.ExecuteReader();
            if (!row.Read()) return Outcome<CleanupPlanReceipt>.Failure(ApplicationErrorCode.MissingPath);
            if (row.IsDBNull(0)) return Outcome<CleanupPlanReceipt>.Failure(ApplicationErrorCode.Unavailable);
            var review = JsonSerializer.Deserialize<CleanupPlanReceipt>(row.GetString(0));
            return review is not null && review.Id == id && !review.Roots.IsDefaultOrEmpty && !review.Exclusions.IsDefault
                ? Outcome<CleanupPlanReceipt>.Success(review)
                : Outcome<CleanupPlanReceipt>.Failure(ApplicationErrorCode.InvalidInput);
        }, cancellationToken);
}
