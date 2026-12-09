using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Infrastructure.Persistence;

public sealed partial class SqliteStore : ICleanupPlanRepository, IRecoveryManifestRepository
{
    public ValueTask<Outcome<CleanupPlan>> SaveAsync(CleanupPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return UseAsync(connection =>
        {
            var items = JsonSerializer.Serialize(plan.Items.Select(PlanItemDocument.From));
            var rows = Execute(connection, null, """
                INSERT INTO cleanup_plans (id,content_hash,created,expires,status,approved,items)
                VALUES ($id,$hash,$created,$expires,$status,$approved,$items)
                ON CONFLICT(id) DO UPDATE SET status=excluded.status,approved=excluded.approved
                WHERE cleanup_plans.content_hash=excluded.content_hash AND cleanup_plans.created=excluded.created
                  AND cleanup_plans.expires=excluded.expires AND cleanup_plans.items=excluded.items
                  AND ((cleanup_plans.status=excluded.status AND cleanup_plans.approved IS excluded.approved)
                    OR cleanup_plans.status=$proposed
                    OR (cleanup_plans.status=$wasApproved AND excluded.status=$cancelled
                        AND cleanup_plans.approved IS excluded.approved));
                """, ("$id", Key(plan.Id)), ("$hash", plan.ContentHash), ("$created", plan.CreatedUtc.UtcTicks),
                ("$expires", plan.ExpiresUtc.UtcTicks), ("$status", (int)plan.Status), ("$approved", plan.Approval?.ApprovedUtc.UtcTicks),
                ("$items", items), ("$proposed", (int)CleanupPlanStatus.Proposed),
                ("$wasApproved", (int)CleanupPlanStatus.Approved), ("$cancelled", (int)CleanupPlanStatus.Cancelled));
            return rows == 1 ? Outcome<CleanupPlan>.Success(plan) : Outcome<CleanupPlan>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<CleanupPlan>> GetPlanAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null, """
                SELECT content_hash,created,expires,status,approved,items FROM cleanup_plans WHERE id=$id;
                """, ("$id", Key(id)));
            using var row = query.ExecuteReader();
            if (!row.Read()) return Outcome<CleanupPlan>.Failure(ApplicationErrorCode.MissingPath);
            var status = (CleanupPlanStatus)row.GetInt32(3);
            if (!Enum.IsDefined(status)) return Outcome<CleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);
            var items = JsonSerializer.Deserialize<PlanItemDocument[]>(row.GetString(5));
            if (items is null) return Outcome<CleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);
            var plan = new CleanupPlan(id, row.GetString(0), Utc(row.GetInt64(1)), Utc(row.GetInt64(2)),
                items.Select(item => item.ToItem()));
            try
            {
                if (!row.IsDBNull(4)) plan.Approve(new PlanApproval(id, plan.ContentHash, Utc(row.GetInt64(4))));
                if (status == CleanupPlanStatus.Cancelled) plan.Cancel();
                if (status == CleanupPlanStatus.Expired) plan.Expire(plan.ExpiresUtc);
            }
            catch (InvalidOperationException)
            {
                return Outcome<CleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);
            }
            return plan.Status == status ? Outcome<CleanupPlan>.Success(plan)
                : Outcome<CleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);
        }, cancellationToken);

    public ValueTask<Outcome<RecoveryManifest>> SaveDurablyAsync(RecoveryManifest manifest,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return UseAsync(connection =>
        {
            var rows = Execute(connection, null, """
                INSERT INTO recovery_manifests (id,project_id,created,schema_version,artifacts)
                VALUES ($id,$project,$created,$version,$artifacts)
                ON CONFLICT(id) DO UPDATE SET artifacts=excluded.artifacts
                WHERE recovery_manifests.project_id=excluded.project_id AND recovery_manifests.created=excluded.created
                  AND recovery_manifests.schema_version=excluded.schema_version AND recovery_manifests.artifacts=excluded.artifacts;
                """, ("$id", Key(manifest.Id)), ("$project", Key(manifest.ProjectId)), ("$created", manifest.CreatedUtc.UtcTicks),
                ("$version", manifest.SchemaVersion), ("$artifacts", JsonSerializer.Serialize(manifest.Artifacts)));
            return rows == 1 ? Outcome<RecoveryManifest>.Success(manifest)
                : Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.Conflict);
        }, cancellationToken);
    }

    public ValueTask<Outcome<RecoveryManifest>> GetManifestAsync(Guid id, CancellationToken cancellationToken = default) =>
        UseAsync(connection =>
        {
            using var query = Command(connection, null,
                "SELECT project_id,created,schema_version,artifacts FROM recovery_manifests WHERE id=$id;", ("$id", Key(id)));
            using var row = query.ExecuteReader();
            if (!row.Read()) return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.MissingPath);
            if (row.GetInt32(2) != RecoveryManifest.CurrentSchemaVersion)
                return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.Unsupported);
            var artifacts = JsonSerializer.Deserialize<RecoveryArtifact[]>(row.GetString(3));
            return artifacts is not null
                ? Outcome<RecoveryManifest>.Success(new RecoveryManifest(id, Guid.Parse(row.GetString(0)), Utc(row.GetInt64(1)), artifacts))
                : Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);
        }, cancellationToken);

    ValueTask<Outcome<CleanupPlan>> ICleanupPlanRepository.GetAsync(Guid planId, CancellationToken cancellationToken) =>
        GetPlanAsync(planId, cancellationToken);

    ValueTask<Outcome<RecoveryManifest>> IRecoveryManifestRepository.GetAsync(Guid manifestId, CancellationToken cancellationToken) =>
        GetManifestAsync(manifestId, cancellationToken);

    private sealed record PlanItemDocument(Guid CandidateId, string Path, ArtifactKind Kind, SafetyDisposition Disposition,
        SafetyFinding[] Findings, FileFingerprint Fingerprint, long? EstimatedReclaimableBytes)
    {
        public static PlanItemDocument From(CleanupPlanItem item) => new(item.CandidateId, item.Path, item.Kind,
            item.Safety.Disposition, item.Safety.Findings.ToArray(), item.Fingerprint, item.EstimatedReclaimableBytes);

        public CleanupPlanItem ToItem() => new(new ArtifactCandidate(CandidateId, null, Path, Kind, Recoverability.Unknown,
            new StorageSize(Fingerprint.LengthBytes, null), EstimatedReclaimableBytes, RiskLevel.Low,
            new DetectionEvidence(Path, "Persisted plan item"), new SafetyAssessment(Disposition, Findings), Fingerprint));
    }
}
