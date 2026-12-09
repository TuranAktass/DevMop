using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Lifecycle;
using DevMop.Domain;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore : ILifecycleStore
{
    public ValueTask<Outcome<LifecycleReview>> SaveLifecycleReviewAsync(LifecycleReview review, CancellationToken cancellationToken) =>
        UseAsync(connection =>
        {
            if (!review.HasValidShape()) return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.InvalidInput);
            var data = JsonSerializer.Serialize(review);
            if (data.Length > MaximumReviewCharacters) return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.Unavailable);
            var rows = Execute(connection, null, """
                INSERT INTO lifecycle_reviews (id,project_id,kind,hibernate_id,review) VALUES ($id,$project,$kind,$hibernate,$review)
                ON CONFLICT(id) DO UPDATE SET review=excluded.review WHERE lifecycle_reviews.review=excluded.review;
                """, ("$id", Key(review.Id)), ("$project", Key(review.ProjectId)), ("$kind", (int)review.Kind),
                ("$hibernate", review.HibernateId is { } hibernateId ? Key(hibernateId) : null), ("$review", data));
            return rows == 1 ? Outcome<LifecycleReview>.Success(review) : Outcome<LifecycleReview>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);

    public ValueTask<Outcome<LifecycleReview>> GetLifecycleReviewAsync(Guid id, CancellationToken cancellationToken) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, """
                SELECT CASE WHEN length(review) <= $max THEN review END FROM lifecycle_reviews WHERE id=$id;
                """, ("$id", Key(id)), ("$max", MaximumReviewCharacters));
            using var row = query.ExecuteReader();
            if (!row.Read()) return Outcome<LifecycleReview>.Failure(ApplicationErrorCode.MissingPath);
            var review = row.IsDBNull(0) ? null : JsonSerializer.Deserialize<LifecycleReview>(row.GetString(0));
            return review is not null && review.Id == id && review.HasValidShape()
                ? Outcome<LifecycleReview>.Success(review) : Outcome<LifecycleReview>.Failure(ApplicationErrorCode.InvalidInput);
        }, cancellationToken);

    public ValueTask<Outcome<LifecycleRecord>> FindLifecycleRecordAsync(Guid projectId, LifecycleOperationKind kind,
        Guid? hibernateId, CancellationToken cancellationToken) => UseAsync(connection =>
    {
        using var query = Command(connection, null, """
            SELECT plans.id, CASE WHEN length(plans.review) <= $max THEN plans.review END, operations.status
            FROM lifecycle_reviews AS plans JOIN operations ON plans.id=operations.plan_id
            WHERE plans.project_id=$project AND plans.kind=$kind AND plans.hibernate_id IS $hibernate
            ORDER BY operations.created DESC, operations.id DESC LIMIT 1;
            """, ("$project", Key(projectId)), ("$kind", (int)kind),
            ("$hibernate", hibernateId is { } parentId ? Key(parentId) : null),
            ("$max", MaximumReviewCharacters));
        using var row = query.ExecuteReader();
        if (!row.Read()) return Outcome<LifecycleRecord>.Failure(ApplicationErrorCode.MissingPath);
        var review = row.IsDBNull(1) ? null : JsonSerializer.Deserialize<LifecycleReview>(row.GetString(1));
        var status = (OperationStatus)row.GetInt32(2);
        return review is not null && review.HasValidShape() && Key(review.Id) == row.GetString(0) &&
            review.ProjectId == projectId && review.Kind == kind && review.HibernateId == hibernateId && Enum.IsDefined(status)
            ? Outcome<LifecycleRecord>.Success(new LifecycleRecord(review, status))
            : Outcome<LifecycleRecord>.Failure(ApplicationErrorCode.InvalidInput);
    }, cancellationToken);
}
