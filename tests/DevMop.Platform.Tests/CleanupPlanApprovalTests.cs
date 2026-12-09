using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class CleanupPlanApprovalTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public async Task SelectionIsFrozenAndChangingItemsRequiresNewApproval()
    {
        using var sandbox = new TempSandbox();
        var first = sandbox.WriteFile("one.txt", "one");
        var second = sandbox.WriteFile("two.txt", "two");
        var (builder, approvals, _) = CreateServices(sandbox);
        var selection = new List<CleanupSelection> { await SelectAsync(first) };
        var original = (await builder.PrepareAsync(selection, CleanupAction.Recycle)).Value!;
        selection.Add(await SelectAsync(second));
        var revised = (await builder.PrepareAsync(selection, CleanupAction.Recycle)).Value!;

        Assert.Equal(first, Assert.Single(original.Targets).Snapshot.Entry.Path);
        Assert.Equal(2, revised.Targets.Length);
        Assert.NotEqual(original.Id, revised.Id);
        Assert.NotEqual(original.ContentHash, revised.ContentHash);
        Assert.Equal(ApplicationErrorCode.Conflict, approvals.Approve(revised, original.Id, original.ContentHash).Error?.Code);
        Assert.Equal(ApplicationErrorCode.Conflict, approvals.Approve(revised, revised.Id, original.ContentHash).Error?.Code);
        Assert.True(approvals.Approve(revised, revised.Id, revised.ContentHash).IsSuccess);
    }

    [Fact]
    public async Task ApprovalExpiresAtTheFrozenDeadline()
    {
        using var sandbox = new TempSandbox();
        var path = sandbox.WriteFile("generated.txt", "generated");
        var (builder, approvals, clock) = CreateServices(sandbox);
        var plan = (await builder.PrepareAsync([await SelectAsync(path)], CleanupAction.PermanentlyDelete)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;
        Assert.Equal(TimeSpan.FromMinutes(30), plan.ExpiresUtc - plan.CreatedUtc);
        Assert.True((await approvals.RevalidateAsync(approved)).IsSuccess);

        clock.UtcNow = plan.ExpiresUtc;

        Assert.Equal(ApplicationErrorCode.StaleState, approvals.Approve(plan, plan.Id, plan.ContentHash).Error?.Code);
        Assert.Equal(ApplicationErrorCode.StaleState, (await approvals.RevalidateAsync(approved)).Error?.Code);
    }

    [Fact]
    public async Task AChangedDescendantInvalidatesApprovalEvenWhenTheDirectoryMetadataIsUnchanged()
    {
        using var sandbox = new TempSandbox();
        var member = sandbox.WriteFile("output/generated.txt", "previous metadata");
        var (builder, approvals, _) = CreateServices(sandbox);
        var path = sandbox.Resolve("output");
        var plan = (await builder.PrepareAsync([await SelectAsync(path)], CleanupAction.PermanentlyDelete)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;
        Assert.Equal(member, Assert.Single(Assert.Single(plan.Targets).Descendants).Path);
        var before = Directory.GetLastWriteTimeUtc(path);
        File.AppendAllText(member, " changed");
        Directory.SetLastWriteTimeUtc(path, before);
        var result = await approvals.RevalidateAsync(approved);

        Assert.Equal(ApplicationErrorCode.StaleState, result.Error?.Code);
    }

    [Fact]
    public async Task OverlappingTargetsAndBlockedOutputCannotCreateAPlan()
    {
        using var sandbox = new TempSandbox();
        var member = sandbox.WriteFile("output/generated.txt", "data");
        var (builder, _, _) = CreateServices(sandbox);
        var root = sandbox.Resolve("output");
        var parent = await SelectAsync(root);
        var child = await SelectAsync(member);
        var overlapping = await builder.PrepareAsync([parent, child], CleanupAction.PermanentlyDelete);
        Assert.Equal(ApplicationErrorCode.Conflict, overlapping.Error?.Code);

        sandbox.WriteFile("output/.env.local", "keep");
        var blocked = await builder.PrepareAsync([await SelectAsync(root)], CleanupAction.PermanentlyDelete);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, blocked.Error?.Code);
    }

    [Fact]
    public async Task CancelledPlanCreationDoesNotProduceAPlan()
    {
        using var sandbox = new TempSandbox();
        var (builder, _, _) = CreateServices(sandbox);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await builder.PrepareAsync([], CleanupAction.PermanentlyDelete, cancellation.Token));
    }

    private static (CleanupPlanBuilder Builder, CleanupPlanApprovalService Approvals, FixedClock Clock) CreateServices(
        TempSandbox sandbox)
    {
        var boundary = CleanupPathBoundary.Create([sandbox.Root]).Value!;
        var identities = new CleanupIdentityValidator(FileSystem);
        var membership = new CleanupMembershipReader(FileSystem);
        var evaluator = new CleanupSafetyEvaluator(boundary, identities, new GitIndexProtection(FileSystem, FileSystem),
            ProtectedDescendantPolicy.Create(FileSystem, []).Value!);
        var clock = new FixedClock();
        return (new CleanupPlanBuilder(boundary, identities, membership, evaluator, clock),
            new CleanupPlanApprovalService(boundary, identities, membership, evaluator, clock), clock);
    }

    private static async Task<CleanupSelection> SelectAsync(string path)
    {
        var entry = (await FileSystem.GetEntryAsync(path, CancellationToken.None)).Value!;
        return new CleanupSelection(Guid.NewGuid(), new ArtifactProposal(Guid.NewGuid(), path, ArtifactKind.BuildOutput,
            Recoverability.Regenerable, entry.Size, null, RiskLevel.Low, new DetectionEvidence(path, "fixture"),
            entry.Fingerprint!));
    }

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
