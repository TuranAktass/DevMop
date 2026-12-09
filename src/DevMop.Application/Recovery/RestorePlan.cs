using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public sealed class RestoreTarget
{
    public Guid Id { get; }
    public string Destination { get; }
    public RecoveryArtifact Artifact { get; }
    public ImmutableArray<CleanupAncestor> Parents { get; }

    internal RestoreTarget(Guid id, string destination, RecoveryArtifact artifact, ImmutableArray<CleanupAncestor> parents)
    {
        Id = id;
        Destination = destination;
        Artifact = artifact;
        Parents = parents;
    }
}

public sealed class RestorePlan
{
    public Guid Id { get; }
    public Guid ManifestId { get; }
    public string ContentHash { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset ExpiresUtc { get; }
    public ImmutableArray<RestoreTarget> Targets { get; }

    internal RestorePlan(Guid id, Guid manifestId, DateTimeOffset created, ImmutableArray<RestoreTarget> targets)
    {
        Id = id;
        ManifestId = manifestId;
        CreatedUtc = created;
        ExpiresUtc = created.AddMinutes(30);
        Targets = targets;
        ContentHash = CalculateHash();
    }

    internal string CalculateHash() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, Id, ManifestId, CreatedUtc, ExpiresUtc, Targets
    })));
}

public sealed record RestorePlanReceipt(Guid Id, Guid ManifestId, string ProjectRoot, DateTimeOffset CreatedUtc,
    string ContentHash, ImmutableArray<Guid> TargetIds)
{
    public static RestorePlanReceipt Create(RestorePlan plan, string root) =>
        new(plan.Id, plan.ManifestId, root, plan.CreatedUtc, plan.ContentHash, plan.Targets.Select(target => target.Id).ToImmutableArray());
}

public interface IRestoreStage : IAsyncDisposable
{
    Stream Content { get; }
    ValueTask<Outcome<bool>> CommitAsync(CancellationToken cancellationToken);
}

public interface IRestoreStager
{
    ValueTask<Outcome<IRestoreStage>> OpenAsync(RestoreTarget target, CancellationToken cancellationToken);
}

public sealed class RestorePlanBuilder(ICleanupIdentityReader identities, TimeProvider clock)
{
    public async ValueTask<Outcome<RestorePlan>> PrepareAsync(DurableRecoveryManifest durable, string projectRoot,
        CancellationToken cancellationToken = default) =>
        await PrepareCoreAsync(durable, projectRoot, null, cancellationToken);

    public ValueTask<Outcome<RestorePlan>> RebuildAsync(DurableRecoveryManifest durable, RestorePlanReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(durable);
        ArgumentNullException.ThrowIfNull(receipt);
        cancellationToken.ThrowIfCancellationRequested();
        if (receipt.Id == Guid.Empty || receipt.ManifestId != durable.Manifest.Id ||
            receipt.TargetIds.IsDefault || receipt.TargetIds.Length != durable.Manifest.Artifacts.Length ||
            receipt.TargetIds.Any(id => id == Guid.Empty) || receipt.TargetIds.Distinct().Count() != receipt.TargetIds.Length ||
            receipt.ContentHash is not { Length: 64 } || !receipt.ContentHash.All(Uri.IsHexDigit))
            return ValueTask.FromResult(Outcome<RestorePlan>.Failure(ApplicationErrorCode.InvalidInput));
        var now = clock.GetUtcNow();
        if (now < receipt.CreatedUtc || now - receipt.CreatedUtc >= TimeSpan.FromMinutes(30))
            return ValueTask.FromResult(Outcome<RestorePlan>.Failure(ApplicationErrorCode.StaleState));
        return PrepareCoreAsync(durable, receipt.ProjectRoot, receipt, cancellationToken);
    }

    private async ValueTask<Outcome<RestorePlan>> PrepareCoreAsync(DurableRecoveryManifest durable, string projectRoot,
        RestorePlanReceipt? receipt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(durable);
        cancellationToken.ThrowIfCancellationRequested();
        var boundary = CleanupPathBoundary.Create([projectRoot], cancellationToken);
        if (!boundary.IsSuccess) return Outcome<RestorePlan>.Failure(boundary.Error!.Code);
        var targets = ImmutableArray.CreateBuilder<RestoreTarget>();
        foreach (var item in durable.Manifest.Artifacts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.VerificationStatus != RecoveryVerificationStatus.ContentVerified)
                return Outcome<RestorePlan>.Failure(ApplicationErrorCode.SafetyBlocked);
            var path = Path.Combine(projectRoot, item.RelativeDestination.Replace('/', Path.DirectorySeparatorChar));
            var allowed = boundary.Value!.Validate(path, cancellationToken);
            if (!allowed.IsSuccess) return Outcome<RestorePlan>.Failure(allowed.Error!.Code);
            var observed = await ObserveAsync(allowed.Value!.Path, cancellationToken);
            if (!observed.IsSuccess) return Outcome<RestorePlan>.Failure(observed.Error!.Code);
            targets.Add(new RestoreTarget(receipt is null ? Guid.NewGuid() : receipt.TargetIds[targets.Count],
                observed.Value!.Destination, item, observed.Value.Parents));
        }
        var plan = new RestorePlan(receipt?.Id ?? Guid.NewGuid(), durable.Manifest.Id, receipt?.CreatedUtc ?? clock.GetUtcNow(),
            targets.ToImmutable());
        return receipt is not null && plan.ContentHash != receipt.ContentHash
            ? Outcome<RestorePlan>.Failure(ApplicationErrorCode.StaleState)
            : Outcome<RestorePlan>.Success(plan);
    }

    internal async ValueTask<Outcome<bool>> CheckAsync(RestoreTarget target, CancellationToken cancellationToken)
    {
        var observation = await ObserveAsync(target.Destination, cancellationToken);
        if (!observation.IsSuccess) return Outcome<bool>.Failure(observation.Error!.Code);
        return observation.Value!.Destination == target.Destination && observation.Value.Parents.SequenceEqual(target.Parents)
            ? Outcome<bool>.Success(true) : Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
    }

    private async ValueTask<Outcome<ObservedDestination>> ObserveAsync(string path, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        for (var directory = Path.GetDirectoryName(path); directory is not null; directory = Path.GetDirectoryName(directory))
            stack.Push(directory);
        var parents = ImmutableArray.CreateBuilder<CleanupAncestor>(stack.Count);
        string? physicalParent = null;
        foreach (var directory in stack)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = await identities.GetCanonicalEntryAsync(directory, cancellationToken);
            if (!before.IsSuccess) return Outcome<ObservedDestination>.Failure(before.Error!.Code);
            var entry = before.Value!;
            if (entry.IsReparsePoint || entry.Kind != FileSystemEntryKind.Directory || entry.Fingerprint is null ||
                !string.Equals(entry.Path, directory, StringComparison.OrdinalIgnoreCase) ||
                (physicalParent is not null && Path.GetDirectoryName(entry.Path) != physicalParent))
                return Outcome<ObservedDestination>.Failure(ApplicationErrorCode.SafetyBlocked);
            physicalParent = entry.Path;
            parents.Add(new CleanupAncestor(entry.Path, entry.Fingerprint.Identity));
        }
        var destination = Path.Combine(physicalParent!, Path.GetFileName(path));
        var existing = await identities.GetCanonicalEntryAsync(destination, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (existing.IsSuccess) return Outcome<ObservedDestination>.Failure(ApplicationErrorCode.Conflict);
        return existing.Error!.Code == ApplicationErrorCode.MissingPath
            ? Outcome<ObservedDestination>.Success(new ObservedDestination(destination, parents.ToImmutable()))
            : Outcome<ObservedDestination>.Failure(existing.Error.Code);
    }

    private sealed record ObservedDestination(string Destination, ImmutableArray<CleanupAncestor> Parents);
}
