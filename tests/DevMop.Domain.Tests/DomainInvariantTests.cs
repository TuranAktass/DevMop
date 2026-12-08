using DevMop.Domain;
using Xunit;

namespace DevMop.Domain.Tests;

public sealed class DomainInvariantTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-1L, null)]
    [InlineData(0L, -1L)]
    public void StorageSizeRejectsNegativeBytes(long logical, long? allocated) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StorageSize(logical, allocated));

    [Fact]
    public void UnknownAllocatedSizeRemainsUnknown()
    {
        var size = new StorageSize(100, null);
        Assert.Null(size.AllocatedBytes);
        Assert.Equal(100, size.LogicalBytes);
    }

    [Fact]
    public void EstimatedAndActualReclamationAreSeparate()
    {
        var candidate = Candidate(ArtifactKind.BuildOutput, Recoverability.Regenerable);
        var result = new OperationItemResult(candidate.Id, OperationItemStatus.Succeeded, 27, Now);
        Assert.Equal(80, candidate.EstimatedReclaimableBytes);
        Assert.Equal(27, result.ActualReclaimedBytes);
        Assert.Null(candidate.Size.AllocatedBytes);
    }

    [Fact]
    public void ScanCannotSkipRunningOrRestartAfterCancellation()
    {
        var scan = new ScanSession(Guid.NewGuid(), Guid.NewGuid(), Now);
        Assert.Throws<InvalidOperationException>(() => scan.TransitionTo(ScanStatus.Completed, Now));
        scan.TransitionTo(ScanStatus.Cancelled, Now);
        Assert.Throws<InvalidOperationException>(() => scan.TransitionTo(ScanStatus.Running, Now));
    }

    [Fact]
    public void OperationCannotRestartAfterCompletion()
    {
        var operation = new OperationExecution(Guid.NewGuid(), Guid.NewGuid(), Now);
        operation.TransitionTo(OperationStatus.Running, Now);
        operation.TransitionTo(OperationStatus.Completed, Now);
        Assert.Throws<InvalidOperationException>(() => operation.TransitionTo(OperationStatus.Running, Now));
    }

    [Fact]
    public void LifecycleRejectsInvalidTransitions()
    {
        var project = new Project(Guid.NewGuid(), Guid.NewGuid(), "C:\\work", "work");
        Assert.Throws<InvalidOperationException>(() => project.TransitionTo(ProjectLifecycleStatus.Hibernated));
        project.TransitionTo(ProjectLifecycleStatus.Hibernating);
        project.TransitionTo(ProjectLifecycleStatus.Hibernated);
        Assert.Throws<InvalidOperationException>(() => project.TransitionTo(ProjectLifecycleStatus.Active));
    }

    [Fact]
    public void PlanCopiesContentsAndRequiresExactApproval()
    {
        var items = new List<CleanupPlanItem> { PlanItem() };
        var plan = new CleanupPlan(Guid.NewGuid(), "opaque-hash", Now, Now.AddMinutes(30), items);
        items.Clear();
        Assert.Single(plan.Items);
        Assert.Throws<InvalidOperationException>(() => plan.Approve(new PlanApproval(Guid.NewGuid(), "opaque-hash", Now.AddMinutes(1))));
        Assert.Throws<InvalidOperationException>(() => plan.Approve(new PlanApproval(plan.Id, "other-hash", Now.AddMinutes(1))));
        plan.Approve(new PlanApproval(plan.Id, "opaque-hash", Now.AddMinutes(1)));
        Assert.Equal(CleanupPlanStatus.Approved, plan.Status);
        Assert.Throws<InvalidOperationException>(() => plan.Approve(new PlanApproval(plan.Id, "opaque-hash", Now.AddMinutes(2))));
    }

    [Fact]
    public void BlockedFindingOverridesEligibleDispositionAndLowSuggestedRisk()
    {
        var findings = new List<SafetyFinding> { new("tracked", SafetyDisposition.Blocked, RiskLevel.Critical) };
        var assessment = new SafetyAssessment(SafetyDisposition.Eligible, findings);
        findings.Clear();
        var candidate = Candidate(ArtifactKind.BuildOutput, Recoverability.Regenerable, assessment);
        Assert.Equal(SafetyDisposition.Blocked, candidate.Safety.Disposition);
        Assert.Equal(RiskLevel.Critical, candidate.EffectiveRisk);
        Assert.Single(candidate.Safety.Findings);
        var plan = new CleanupPlan(Guid.NewGuid(), "hash", Now, Now.AddMinutes(30),
            [new CleanupPlanItem(candidate)]);
        Assert.Throws<InvalidOperationException>(() => plan.Approve(new PlanApproval(plan.Id, "hash", Now.AddMinutes(1))));
    }

    [Fact]
    public void ExpiredPlanCannotBeApproved()
    {
        var plan = new CleanupPlan(Guid.NewGuid(), "hash", Now, Now.AddMinutes(30), [PlanItem()]);
        Assert.Throws<InvalidOperationException>(() => plan.Approve(new PlanApproval(plan.Id, "hash", Now.AddMinutes(30))));
        plan.Expire(Now.AddMinutes(30));
        Assert.Equal(CleanupPlanStatus.Expired, plan.Status);
    }

    [Fact]
    public void ClassificationAndRecoverabilityDoNotGrantPlanApproval()
    {
        var candidate = Candidate(ArtifactKind.BuildOutput, Recoverability.Regenerable);
        Assert.Equal(Recoverability.Regenerable, candidate.Recoverability);
        Assert.Equal(SafetyDisposition.ReportOnly, candidate.Safety.Disposition);
        var plan = new CleanupPlan(Guid.NewGuid(), "hash", Now, Now.AddMinutes(30),
            [new CleanupPlanItem(candidate)]);
        Assert.Throws<InvalidOperationException>(() => plan.Approve(new PlanApproval(plan.Id, "hash", Now.AddMinutes(1))));
    }

    [Theory]
    [InlineData("https://user:password@example.com/repo")]
    [InlineData("https://example.com/repo?token=secret")]
    [InlineData("http://example.com/repo")]
    public void RecoveryRepositoryRejectsCredentialBearingOrInsecureUrls(string url) =>
        Assert.Throws<ArgumentException>(() => new RecoveryArtifact("model.bin", new Uri(url), "revision",
            "model.bin", new string('a', 64), 100, RecoveryVerificationStatus.Unverified,
            RecoveryRecipeKind.DownloadVerifiedSource));

    [Fact]
    public void RecoveryManifestCopiesArtifactsAndNormalizesTime()
    {
        var artifacts = new List<RecoveryArtifact> {
            new("model.bin", new Uri("https://example.com/repo"), "revision", "model.bin",
                new string('a', 64), 100, RecoveryVerificationStatus.ContentVerified,
                RecoveryRecipeKind.DownloadVerifiedSource)
        };
        var manifest = new RecoveryManifest(Guid.NewGuid(), Guid.NewGuid(), Now.ToOffset(TimeSpan.FromHours(3)), artifacts);
        artifacts.Clear();
        Assert.Single(manifest.Artifacts);
        Assert.Equal(TimeSpan.Zero, manifest.CreatedUtc.Offset);
        Assert.Equal(Now, manifest.CreatedUtc);
    }

    [Fact]
    public void LifecycleOperationCannotJumpToCompleted()
    {
        var operation = new LifecycleOperation(Guid.NewGuid(), Guid.NewGuid(), LifecycleOperationKind.Hibernate, Now);
        Assert.Throws<InvalidOperationException>(() => operation.TransitionTo(OperationStatus.Completed, Now));
    }

    private static CleanupPlanItem PlanItem() => new(Candidate(ArtifactKind.BuildOutput,
        Recoverability.Regenerable, new SafetyAssessment(SafetyDisposition.Eligible, [])));

    private static ArtifactCandidate Candidate(ArtifactKind kind, Recoverability recoverability,
        SafetyAssessment? assessment = null) => new(Guid.NewGuid(), Guid.NewGuid(), "C:\\work\\bin", kind,
            recoverability, new StorageSize(100, null), 80, RiskLevel.Low,
            new DetectionEvidence("test", "marker"),
            assessment ?? new SafetyAssessment(SafetyDisposition.ReportOnly, []),
            new FileFingerprint("identity", 100, Now));
}
