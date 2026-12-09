using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using DevMop.Domain;

namespace DevMop.Application.Lifecycle;

public sealed record LifecycleArtifact(string Destination, FileSystemEntryKind EntryKind);

public sealed record LifecycleReview(Guid ProjectId, string ProjectRoot, LifecycleOperationKind Kind,
    ImmutableArray<DependencyRecipe> Recipes, ImmutableArray<LifecycleArtifact> Artifacts, ImmutableArray<string> ReviewPaths,
    CleanupPlanReceipt? Cleanup, Guid? ManifestId, RestorePlanReceipt? Restore, Guid? HibernateId)
{
    [JsonIgnore] public Guid Id => Cleanup?.Id ?? Restore?.Id ?? Guid.Empty;
    [JsonIgnore] public DateTimeOffset ExpiresUtc => Cleanup?.ExpiresUtc ?? Restore?.CreatedUtc.AddMinutes(30) ?? default;

    [JsonIgnore] public string ContentHash => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    public bool HasValidShape() => ProjectId != Guid.Empty && Id != Guid.Empty && Path.IsPathFullyQualified(ProjectRoot) &&
        !Recipes.IsDefault && !Artifacts.IsDefaultOrEmpty && Artifacts.Length <= 1024 && !ReviewPaths.IsDefaultOrEmpty && Kind switch
        {
            LifecycleOperationKind.Hibernate => Cleanup is not null && Restore is null && HibernateId is null &&
                Cleanup.Roots.Length == 1 && Cleanup.Roots[0] == ProjectRoot && Cleanup.Selections.Length == Artifacts.Length &&
                Cleanup.Selections.All(item => item.ProjectId == ProjectId) && ManifestId != Guid.Empty,
            LifecycleOperationKind.WakeUp => Cleanup is null && Restore is not null && HibernateId is not null &&
                HibernateId != Guid.Empty && ManifestId == Restore.ManifestId && ProjectRoot == Restore.ProjectRoot,
            _ => false
        };
}

public sealed record LifecycleRecord(LifecycleReview Review, OperationStatus OperationStatus);

public sealed record LifecycleState(Guid ProjectId, ProjectLifecycleStatus Status, LifecycleRecord? LastHibernate,
    LifecycleRecord? LastRestore, ImmutableArray<LifecycleArtifact> Missing, ImmutableArray<LifecycleArtifact> Unverified);

public interface ILifecycleStore
{
    ValueTask<Outcome<LifecycleReview>> SaveLifecycleReviewAsync(LifecycleReview review, CancellationToken cancellationToken);
    ValueTask<Outcome<LifecycleReview>> GetLifecycleReviewAsync(Guid id, CancellationToken cancellationToken);
    ValueTask<Outcome<LifecycleRecord>> FindLifecycleRecordAsync(Guid projectId, LifecycleOperationKind kind,
        Guid? hibernateId, CancellationToken cancellationToken);
}
