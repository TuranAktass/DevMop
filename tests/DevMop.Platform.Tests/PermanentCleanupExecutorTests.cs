using System.Runtime.InteropServices;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class PermanentCleanupExecutorTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Fact]
    public async Task OnlySelectedMembersAreRemovedAndEachHasAJournalResult()
    {
        using var sandbox = new TempSandbox();
        var untouched = sandbox.WriteFile("workspace/keep.txt", "keep");
        var member = sandbox.WriteFile("workspace/output/child/compiled.txt", "generated");
        var (builder, approvals, executor, journal) = Setup(sandbox);
        var target = sandbox.Resolve("workspace/output");
        var plan = (await builder.PrepareAsync([await SelectAsync(target)], CleanupAction.PermanentlyDelete)).Value!;
        Assert.True(File.Exists(member));
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;
        Assert.True(File.Exists(member));

        var result = await executor.ExecuteAsync(approved);

        Assert.True(result.IsSuccess, result.Error?.Code.ToString());
        Assert.Equal(OperationStatus.Completed, result.Value!.Status);
        Assert.False(Directory.Exists(target));
        Assert.Equal("keep", File.ReadAllText(untouched));
        var saved = (await journal.GetOperationAsync(result.Value.Id)).Value!;
        Assert.Equal(3, saved.ItemResults.Length);
        Assert.All(saved.ItemResults, item => Assert.Equal(OperationItemStatus.Succeeded, item.Status));
        Assert.Equal(ApplicationErrorCode.MissingPath, (await executor.ExecuteAsync(approved)).Error?.Code);
    }

    [Fact]
    public async Task StaleOrWrongActionLeavesAllFilesIntact()
    {
        using var sandbox = new TempSandbox();
        var target = sandbox.WriteFile("workspace/selected.txt", "data");
        var (builder, approvals, executor, _) = Setup(sandbox);
        var selected = await SelectAsync(target);
        var recycle = (await builder.PrepareAsync([selected], CleanupAction.Recycle)).Value!;
        var recycleApproval = approvals.Approve(recycle, recycle.Id, recycle.ContentHash).Value!;
        Assert.Equal(ApplicationErrorCode.Unsupported, (await executor.ExecuteAsync(recycleApproval)).Error?.Code);
        var plan = (await builder.PrepareAsync([selected], CleanupAction.PermanentlyDelete)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;
        File.AppendAllText(target, " updated");

        Assert.Equal(ApplicationErrorCode.StaleState, (await executor.ExecuteAsync(approved)).Error?.Code);
        Assert.Equal("data updated", File.ReadAllText(target));
    }

    [Fact]
    public async Task ReplacementAfterIntentIsNeverRemoved()
    {
        using var sandbox = new TempSandbox();
        var target = sandbox.WriteFile("workspace/selected.txt", "before");
        var retained = sandbox.Resolve("workspace/retained.txt");
        var replacement = new ReplaceBeforeRemoval(target, retained);
        var (builder, approvals, executor, journal) = Setup(sandbox, replacement);
        var plan = (await builder.PrepareAsync([await SelectAsync(target)], CleanupAction.PermanentlyDelete)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;

        var result = await executor.ExecuteAsync(approved);

        Assert.Equal(OperationStatus.Failed, result.Value!.Status);
        Assert.Equal("replacement", File.ReadAllText(target));
        Assert.Equal("before", File.ReadAllText(retained));
        var saved = (await journal.GetOperationAsync(result.Value.Id)).Value!;
        Assert.Equal(OperationItemStatus.Failed, Assert.Single(saved.ItemResults).Status);
    }

    [Fact]
    public async Task RecycleUsesOnlyItsOwnAdapterAndDoesNotEstimateReclaimedBytes()
    {
        using var sandbox = new TempSandbox();
        var target = sandbox.WriteFile("workspace/selected.txt", "keep");
        var recycled = sandbox.Resolve("recycled.txt");
        var receiver = new FixtureRecycler(recycled);
        var (builder, approvals, executor, journal) = Setup(sandbox, recycle: receiver);
        var plan = (await builder.PrepareAsync([await SelectAsync(target)], CleanupAction.Recycle)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;

        var result = await executor.ExecuteAsync(approved);

        Assert.Equal(OperationStatus.Completed, result.Value!.Status);
        Assert.Equal(CleanupAction.Recycle, receiver.ReceivedAction);
        Assert.Equal("keep", File.ReadAllText(recycled));
        Assert.Null(Assert.Single((await journal.GetOperationAsync(result.Value.Id)).Value!.ItemResults).ActualReclaimedBytes);
    }

    [NativeRecycleFact]
    public async Task NativeRecycleMovesOnlyTheApprovedFixtureFile()
    {
        using var sandbox = new TempSandbox();
        var selected = sandbox.WriteFile("workspace/selected.txt", "disposable recycle fixture");
        var sibling = sandbox.WriteFile("workspace/unselected.txt", "preserve");
        var (builder, approvals, executor, journal) = Setup(sandbox, recycle: new WindowsRecycleBinRemover());
        var plan = (await builder.PrepareAsync([await SelectAsync(selected)], CleanupAction.Recycle)).Value!;
        Assert.Equal("disposable recycle fixture", File.ReadAllText(selected));
        var approval = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;

        var outcome = await executor.ExecuteAsync(approval);

        Assert.True(outcome.IsSuccess, outcome.Error?.Code.ToString());
        var operation = outcome.Value!;
        var issues = (await journal.ReadOperationIssuesAsync(operation.Id)).Value;
        Assert.True(operation.Status == OperationStatus.Completed,
            $"Operation {operation.Status}; source present {File.Exists(selected)}; issues {string.Join(", ", issues.Select(issue => issue.Code))}.");
        Assert.False(File.Exists(selected));
        Assert.Equal("preserve", File.ReadAllText(sibling));
        Assert.Null(Assert.Single(operation.ItemResults).ActualReclaimedBytes);
    }

    [Fact]
    public async Task FailedRecycleNeverUsesThePermanentAdapter()
    {
        using var sandbox = new TempSandbox();
        var target = sandbox.WriteFile("workspace/selected.txt", "keep");
        var (builder, approvals, executor, _) = Setup(sandbox, recycle: new FixtureRecycler(null));
        var plan = (await builder.PrepareAsync([await SelectAsync(target)], CleanupAction.Recycle)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;

        var result = await executor.ExecuteAsync(approved);

        Assert.Equal(OperationStatus.Failed, result.Value!.Status);
        Assert.Equal("keep", File.ReadAllText(target));
    }

    [Fact]
    public async Task RecycleRejectsDirectorySelectionsBeforeCallingAnAdapter()
    {
        using var sandbox = new TempSandbox();
        var member = sandbox.WriteFile("workspace/output/generated.txt", "keep");
        var receiver = new FixtureRecycler(null);
        var (builder, approvals, executor, _) = Setup(sandbox, recycle: receiver);
        var plan = (await builder.PrepareAsync([await SelectAsync(sandbox.Resolve("workspace/output"))],
            CleanupAction.Recycle)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;

        Assert.Equal(ApplicationErrorCode.Unsupported, (await executor.ExecuteAsync(approved)).Error?.Code);
        Assert.Null(receiver.ReceivedAction);
        Assert.Equal("keep", File.ReadAllText(member));
    }

    [Fact]
    public async Task PermanentRemovalOfOneHardLinkPreservesTheOtherNameAndData()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        var original = sandbox.WriteFile("workspace/unselected.txt", "keep");
        var selected = sandbox.Resolve("workspace/selected.txt");
        Assert.True(CreateHardLinkW(selected, original, IntPtr.Zero));
        var (builder, approvals, executor, _) = Setup(sandbox);
        var plan = (await builder.PrepareAsync([await SelectAsync(selected)], CleanupAction.PermanentlyDelete)).Value!;
        var approved = approvals.Approve(plan, plan.Id, plan.ContentHash).Value!;

        var result = await executor.ExecuteAsync(approved);

        Assert.Equal(OperationStatus.Completed, result.Value!.Status);
        Assert.False(File.Exists(selected));
        Assert.Equal("keep", File.ReadAllText(original));
        Assert.Null(Assert.Single(result.Value.ItemResults).ActualReclaimedBytes);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newPath, string existingPath, IntPtr securityAttributes);

    private static (CleanupPlanBuilder Builder, CleanupPlanApprovalService Approvals, CleanupExecutor Executor,
        SqliteStore Journal) Setup(TempSandbox sandbox, IApprovedEntryRemover? remover = null,
        IApprovedEntryRemover? recycle = null)
    {
        var workspace = sandbox.CreateDirectory("workspace");
        var state = sandbox.CreateDirectory("state");
        var boundary = CleanupPathBoundary.Create([workspace]).Value!;
        var identities = new CleanupIdentityValidator(FileSystem);
        var membership = new CleanupMembershipReader(FileSystem);
        var git = new GitIndexProtection(FileSystem, FileSystem);
        var evaluator = new CleanupSafetyEvaluator(boundary, identities, git,
            ProtectedDescendantPolicy.Create(FileSystem, []).Value!);
        var clock = TimeProvider.System;
        var builder = new CleanupPlanBuilder(boundary, identities, membership, evaluator, clock);
        var approvals = new CleanupPlanApprovalService(boundary, identities, membership, evaluator, clock);
        var journal = new SqliteStore(state);
        return (builder, approvals, new CleanupExecutor(new WindowsOperationLock(state), journal, approvals,
            boundary, identities, git, remover ?? new WindowsApprovedEntryRemover(), clock, recycle), journal);
    }

    private static async Task<CleanupSelection> SelectAsync(string path)
    {
        var entry = (await FileSystem.GetEntryAsync(path, CancellationToken.None)).Value!;
        return new CleanupSelection(Guid.NewGuid(), new ArtifactProposal(Guid.NewGuid(), path, ArtifactKind.BuildOutput,
            Recoverability.Regenerable, entry.Size, null, RiskLevel.Low, new DetectionEvidence(path, "fixture"),
            entry.Fingerprint!));
    }

    private sealed class NativeRecycleFactAttribute : FactAttribute
    {
        public NativeRecycleFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("DEVMOP_VERIFY_SHELL_RECYCLE") != "1")
                Skip = "Native Recycle Bin verification requires a disposable Windows runner.";
        }
    }

    private sealed class ReplaceBeforeRemoval(string path, string retained) : IApprovedEntryRemover
    {
        public ValueTask<Outcome<bool>> RemoveAsync(ApprovedEntryRemoval removal, CancellationToken cancellationToken)
        {
            File.Move(path, retained);
            File.WriteAllText(path, "replacement");
            return new WindowsApprovedEntryRemover().RemoveAsync(removal, cancellationToken);
        }
    }

    private sealed class FixtureRecycler(string? destination) : IApprovedEntryRemover
    {
        public CleanupAction? ReceivedAction { get; private set; }

        public ValueTask<Outcome<bool>> RemoveAsync(ApprovedEntryRemoval removal, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReceivedAction = removal.Action;
            if (destination is null)
                return ValueTask.FromResult(Outcome<bool>.Failure(ApplicationErrorCode.Unavailable));
            File.Move(removal.Observation.Entry.Path, destination);
            return ValueTask.FromResult(Outcome<bool>.Success(true));
        }
    }
}
