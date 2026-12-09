using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Cleanup;

public sealed class CleanupPlanBuilder(CleanupPathBoundary boundary, CleanupIdentityValidator identities,
    CleanupMembershipReader membership, ISafetyEvaluator evaluator, TimeProvider clock)
{
    private const int MaximumTargets = 1024;

    public ValueTask<Outcome<PreparedCleanupPlan>> PrepareAsync(IEnumerable<CleanupSelection> selection,
        CleanupAction action, CancellationToken cancellationToken = default) =>
        PrepareCoreAsync(selection, action, null, cancellationToken);

    internal ValueTask<Outcome<PreparedCleanupPlan>> PrepareModelAsync(CleanupSelection selection, Guid recoveryManifestId,
        CancellationToken cancellationToken) =>
        PrepareCoreAsync([selection], CleanupAction.PermanentlyDelete, null, cancellationToken, recoveryManifestId);

    public ValueTask<Outcome<PreparedCleanupPlan>> RebuildAsync(CleanupPlanReceipt receipt,
        CancellationToken cancellationToken = default) => RebuildCoreAsync(receipt, null, cancellationToken);

    internal ValueTask<Outcome<PreparedCleanupPlan>> RebuildModelAsync(CleanupPlanReceipt receipt,
        Guid manifestId, CancellationToken cancellationToken) => RebuildCoreAsync(receipt, manifestId, cancellationToken);

    private ValueTask<Outcome<PreparedCleanupPlan>> RebuildCoreAsync(CleanupPlanReceipt receipt,
        Guid? recoveryManifestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        cancellationToken.ThrowIfCancellationRequested();
        if (receipt.Selections.IsDefaultOrEmpty || receipt.Selections.Length > MaximumTargets ||
            receipt.Selections.Any(item => item is null || item.Fingerprint is null || string.IsNullOrWhiteSpace(item.Path)) ||
            receipt.Id == Guid.Empty ||
            receipt.ContentHash is not { Length: 64 } || !receipt.ContentHash.All(Uri.IsHexDigit) ||
            receipt.ExpiresUtc - receipt.CreatedUtc != TimeSpan.FromMinutes(30))
            return ValueTask.FromResult(Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.InvalidInput));
        var now = clock.GetUtcNow();
        if (now < receipt.CreatedUtc || now >= receipt.ExpiresUtc)
            return ValueTask.FromResult(Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.StaleState));
        return PrepareCoreAsync(receipt.Selections.Select(item => item.AsSelection()), receipt.Action, receipt,
            cancellationToken, recoveryManifestId);
    }

    private async ValueTask<Outcome<PreparedCleanupPlan>> PrepareCoreAsync(IEnumerable<CleanupSelection> selection,
        CleanupAction action, CleanupPlanReceipt? receipt, CancellationToken cancellationToken, Guid? recoveryManifestId = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(action)) return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        var targets = ImmutableArray.CreateBuilder<PreparedCleanupTarget>();
        int remainingMembers = CleanupMembershipReader.MaximumMembers;
        foreach (var selected in selection)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (selected is null || selected.CandidateId == Guid.Empty || selected.Proposal is null)
                return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);
            if (targets.Count >= MaximumTargets) return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.Unavailable);
            var authorization = boundary.Validate(selected.Proposal.Path, cancellationToken);
            if (!authorization.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(authorization.Error!.Code);
            var authorized = authorization.Value!;
            if (!ids.Add(selected.CandidateId) || !paths.Add(authorized.Path) ||
                paths.Any(path => Contains(authorized.Path, path) || Contains(path, authorized.Path)))
                return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.Conflict);

            var safety = await evaluator.AssessAsync(selected.Proposal, cancellationToken);
            if (!safety.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(safety.Error!.Code);
            if (safety.Value!.Disposition != SafetyDisposition.Eligible)
                return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.SafetyBlocked);

            var captured = await identities.CaptureAsync(authorized, cancellationToken);
            if (!captured.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(captured.Error!.Code);
            var snapshot = captured.Value!;
            if (snapshot.Entry.Fingerprint != selected.Proposal.Fingerprint)
                return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.StaleState);

            var members = await membership.ReadAsync(snapshot, remainingMembers, cancellationToken);
            if (!members.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(members.Error!.Code);
            var confirmed = await identities.RevalidateAsync(snapshot, cancellationToken);
            if (!confirmed.IsSuccess) return Outcome<PreparedCleanupPlan>.Failure(confirmed.Error!.Code);
            remainingMembers -= members.Value.Length;
            targets.Add(new PreparedCleanupTarget(selected, safety.Value, snapshot, members.Value));
        }

        if (targets.Count == 0) return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.InvalidInput);
        var created = receipt?.CreatedUtc ?? clock.GetUtcNow().ToUniversalTime();
        var ordered = targets.OrderBy(target => target.Snapshot.Entry.Path, StringComparer.Ordinal).ToImmutableArray();
        var plan = new PreparedCleanupPlan(receipt?.Id ?? Guid.NewGuid(), action, created,
            receipt?.ExpiresUtc ?? created.AddMinutes(30), ordered, cancellationToken, recoveryManifestId);
        if (receipt is not null && !string.Equals(plan.ContentHash, receipt.ContentHash, StringComparison.Ordinal))
            return Outcome<PreparedCleanupPlan>.Failure(ApplicationErrorCode.StaleState);
        return Outcome<PreparedCleanupPlan>.Success(plan);
    }

    private static bool Contains(string path, string parent) =>
        path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
