using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DevMop.Infrastructure.Tests;

public sealed class SqliteStoreTests
{
    private static readonly DateTimeOffset Baseline = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task MigrationAndRestartPreserveTypedScanAndPlanState()
    {
        using var sandbox = new TempSandbox();
        var store = new SqliteStore(sandbox.Root);
        Assert.True((await store.InitializeAsync()).IsSuccess);
        var root = new ScanRoot(Guid.NewGuid(), sandbox.Root, Baseline);
        var session = new ScanSession(Guid.NewGuid(), root.Id, Baseline);
        session.TransitionTo(ScanStatus.Running, Baseline);
        session.TransitionTo(ScanStatus.Partial, Baseline.AddMinutes(1));
        var snapshot = new StorageSnapshot(Guid.NewGuid(), session.Id, sandbox.Root, new StorageSize(120, null), Baseline);
        var plan = CreatePlan(sandbox.Root);
        plan.Approve(new PlanApproval(plan.Id, plan.ContentHash, plan.CreatedUtc));
        Assert.True((await store.SaveRootAsync(root, CancellationToken.None)).IsSuccess);
        Assert.True((await store.SaveSessionAsync(session, CancellationToken.None)).IsSuccess);
        Assert.True((await store.SaveSnapshotAsync(snapshot, CancellationToken.None)).IsSuccess);
        Assert.True((await store.SaveAsync(plan, CancellationToken.None)).IsSuccess);

        var reopened = new SqliteStore(sandbox.Root);
        Assert.Equal(root, (await reopened.GetRootAsync(root.Id)).Value);
        Assert.Equal(ScanStatus.Partial, (await reopened.GetSessionAsync(session.Id)).Value?.Status);
        Assert.Equal(snapshot, (await reopened.GetSnapshotAsync(snapshot.Id)).Value);
        var loaded = (await reopened.GetPlanAsync(plan.Id)).Value!;
        Assert.Equal(plan.ContentHash, loaded.ContentHash);
        Assert.Equal(plan.Approval, loaded.Approval);
        Assert.Equal(plan.Items[0].Fingerprint, loaded.Items[0].Fingerprint);
        Assert.Equal(plan.Items[0].Safety.MinimumRisk, loaded.Items[0].Safety.MinimumRisk);
        Assert.Equal(CleanupPlanStatus.Approved, loaded.Status);
        Assert.Equal("wal", QueryDatabase(sandbox, "PRAGMA journal_mode;"));
        Assert.Equal(6L, QueryDatabase(sandbox, "PRAGMA user_version;"));
    }

    [Fact]
    public async Task StoredManifestsCannotBeOverwrittenWithDifferentContents()
    {
        using var sandbox = new TempSandbox();
        var store = new SqliteStore(sandbox.Root);
        var artifact = new RecoveryArtifact("model.bin", new Uri("https://example.org/models/project"),
            new string('a', 40), "model.bin", new string('b', 64), 123,
            RecoveryVerificationStatus.MetadataVerified, RecoveryRecipeKind.DownloadVerifiedSource);
        var manifest = new RecoveryManifest(Guid.NewGuid(), Guid.NewGuid(), Baseline, [artifact]);
        Assert.True((await store.SaveDurablyAsync(manifest, CancellationToken.None)).IsSuccess);
        var changed = new RecoveryManifest(manifest.Id, manifest.ProjectId, Baseline, [
            new RecoveryArtifact("other.bin", artifact.Repository, artifact.ImmutableRevision, "other.bin", artifact.Sha256,
                artifact.SizeBytes, artifact.VerificationStatus, artifact.RecipeKind)]);

        Assert.Equal(ApplicationErrorCode.Conflict, (await store.SaveDurablyAsync(changed, CancellationToken.None)).Error?.Code);
        Assert.Equal(artifact, Assert.Single((await new SqliteStore(sandbox.Root).GetManifestAsync(manifest.Id)).Value!.Artifacts));
    }

    [Fact]
    public async Task UnknownSchemaAndCancellationAreTyped()
    {
        using var sandbox = new TempSandbox();
        var store = new SqliteStore(sandbox.Root);
        Assert.True((await store.InitializeAsync()).IsSuccess);
        QueryDatabase(sandbox, "PRAGMA user_version=999;");
        Assert.Equal(ApplicationErrorCode.Unsupported, (await store.InitializeAsync()).Error?.Code);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.InitializeAsync(cancellation.Token));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task UnresolvedIntentBecomesUnknownAndPlanCannotRunTwice()
    {
        using var sandbox = new TempSandbox();
        var store = new SqliteStore(sandbox.Root);
        var operation = new OperationExecution(Guid.NewGuid(), Guid.NewGuid(), Baseline);
        operation.TransitionTo(OperationStatus.Running, Baseline);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.True((await store.SaveAsync(operation, CancellationToken.None)).IsSuccess);
        var intent = await store.RecordIntentAsync(operation.Id, first, CancellationToken.None);
        Assert.True(intent.IsSuccess);
        Assert.Equal(ApplicationErrorCode.Conflict,
            (await store.RecordIntentAsync(operation.Id, first, CancellationToken.None)).Error?.Code);
        Assert.True((await store.RecordResultAsync(operation.Id,
            new OperationItemResult(first, OperationItemStatus.Succeeded, null, intent.Value!.RecordedUtc),
            CancellationToken.None)).IsSuccess);
        Assert.True((await store.RecordIntentAsync(operation.Id, second, CancellationToken.None)).IsSuccess);
        operation.TransitionTo(OperationStatus.Completed, DateTimeOffset.UtcNow);
        Assert.Equal(ApplicationErrorCode.Conflict, (await store.SaveAsync(operation, CancellationToken.None)).Error?.Code);

        var reopened = new SqliteStore(sandbox.Root);
        var reconciled = await reopened.ReconcileInterruptedAsync(new TestLock());
        Assert.Equal(1, reconciled.Value);
        Assert.Equal(0, (await reopened.ReconcileInterruptedAsync(new TestLock())).Value);
        var history = (await reopened.GetOperationAsync(operation.Id)).Value!;
        Assert.Equal(OperationStatus.Interrupted, history.Status);
        Assert.Equal(OperationItemStatus.Succeeded, Assert.Single(history.ItemResults, item => item.PlanItemCandidateId == first).Status);
        Assert.Equal(OperationItemStatus.Unknown, Assert.Single(history.ItemResults, item => item.PlanItemCandidateId == second).Status);
        var retry = new OperationExecution(Guid.NewGuid(), operation.PlanId, Baseline);
        Assert.Equal(ApplicationErrorCode.Conflict, (await reopened.SaveAsync(retry, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task OperationCannotRecordSuccessWithoutAnIntent()
    {
        using var sandbox = new TempSandbox();
        var store = new SqliteStore(sandbox.Root);
        var operation = new OperationExecution(Guid.NewGuid(), Guid.NewGuid(), Baseline);
        operation.TransitionTo(OperationStatus.Running, Baseline);
        Assert.True((await store.SaveAsync(operation, CancellationToken.None)).IsSuccess);
        var fake = new OperationItemResult(Guid.NewGuid(), OperationItemStatus.Succeeded, 1, Baseline);
        Assert.Equal(ApplicationErrorCode.Conflict, (await store.RecordResultAsync(operation.Id, fake, CancellationToken.None)).Error?.Code);
        Assert.Empty((await store.GetOperationAsync(operation.Id)).Value!.ItemResults);
    }

    [Fact]
    public async Task PartialScanAndOperationIssuesRemainVisibleAfterRestart()
    {
        using var sandbox = new TempSandbox();
        var store = new SqliteStore(sandbox.Root);
        var discovery = new DiscoveryResult([], [], [], []);
        var run = new ScanRunResult(ScanStatus.Partial, discovery, new StorageAggregation(10, 10, null, 1, 1, []),
            [], [new DiscoveryWarning(sandbox.Root, ApplicationErrorCode.AccessDenied)]);
        var summary = await store.SaveScanSummaryAsync(run, 1);
        Assert.True(summary.IsSuccess);
        var operation = new OperationExecution(Guid.NewGuid(), Guid.NewGuid(), Baseline);
        operation.TransitionTo(OperationStatus.Running, Baseline);
        Assert.True((await store.SaveAsync(operation, CancellationToken.None)).IsSuccess);
        Assert.True((await store.RecordIssueAsync(operation.Id, null, ApplicationErrorCode.StaleState, CancellationToken.None)).IsSuccess);

        var reopened = new SqliteStore(sandbox.Root);
        var history = await reopened.ReadHistoryAsync();
        Assert.Equal(ScanStatus.Partial, Assert.Single(history.Value!.Scans).Status);
        Assert.Equal(10, Assert.Single(history.Value.Scans).LogicalBytes);
        Assert.Equal(ApplicationErrorCode.StaleState, Assert.Single((await reopened.ReadOperationIssuesAsync(operation.Id)).Value).Code);
    }

    private static object? QueryDatabase(TempSandbox sandbox, string sql)
    {
        var settings = new SqliteConnectionStringBuilder { DataSource = sandbox.Resolve("devmop.db"), Pooling = false };
        using var connection = new SqliteConnection(settings.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static CleanupPlan CreatePlan(string root)
    {
        var path = Path.Combine(root, "output");
        var safety = new SafetyAssessment(SafetyDisposition.Eligible,
            [new SafetyFinding("fixture", SafetyDisposition.Eligible, RiskLevel.Medium)]);
        var candidate = new ArtifactCandidate(Guid.NewGuid(), null, path, ArtifactKind.BuildOutput, Recoverability.Regenerable,
            new StorageSize(10, null), null, RiskLevel.Low, new DetectionEvidence(path, "test"),
            safety, new FileFingerprint("fixture", 10, Baseline));
        return new CleanupPlan(Guid.NewGuid(), new string('c', 64), Baseline, Baseline.AddMinutes(30), [new CleanupPlanItem(candidate)]);
    }

    private sealed class TestLock : IMutationLock
    {
        public ValueTask<Outcome<IAsyncDisposable>> AcquireAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Outcome<IAsyncDisposable>.Success(new Lease()));

        private sealed class Lease : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
