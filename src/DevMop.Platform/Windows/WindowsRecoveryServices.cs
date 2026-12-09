using System.Collections.Immutable;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Recovery;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Platform.Windows;

public sealed class WindowsRecoveryServices(IModelRepositoryClient remote, IRecoveryManifestRepository manifests,
    IOperationJournal journal, string stateDirectory)
{
    private readonly WindowsFileSystemReader _files = new();
    private readonly TimeProvider _clock = TimeProvider.System;

    public async ValueTask<Outcome<ImmutableArray<DetectedModelSource>>> DiscoverAsync(string root,
        CancellationToken cancellationToken = default)
    {
        var scope = await new ScanRootResolver(_files).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), root, _clock.GetUtcNow())], [], cancellationToken);
        if (!scope.IsSuccess) return Outcome<ImmutableArray<DetectedModelSource>>.Failure(scope.Error!.Code);
        return await new ModelSourceDiscovery().DiscoverAsync(
            new ProjectDescriptor(ProjectDiscovery.IdentityForPath(scope.Value!.Roots[0].Path), scope.Value.Roots[0].Path),
            scope.Value, _files, cancellationToken);
    }

    public async ValueTask<Outcome<DurableRecoveryManifest>> VerifyAndSaveAsync(string root, ModelSourceReference source,
        CancellationToken cancellationToken = default)
    {
        var verified = await CreateVerifier().VerifyAsync(root, source, cancellationToken);
        if (!verified.IsSuccess) return Outcome<DurableRecoveryManifest>.Failure(verified.Error!.Code);
        var manifest = new RecoveryManifest(Guid.NewGuid(), ProjectDiscovery.IdentityForPath(verified.Value!.Observation.Authorization.Root),
            _clock.GetUtcNow(), [verified.Value.Artifact]);
        return await CreateStore().SaveAsync(manifest, [root], cancellationToken);
    }

    public async ValueTask<Outcome<DurableRecoveryManifest>> ReadForRestoreAsync(Guid id, string root,
        CancellationToken cancellationToken = default)
    {
        var result = await manifests.GetAsync(id, cancellationToken);
        return result.IsSuccess ? await CreateStore().SaveAsync(result.Value!, [root], cancellationToken)
            : Outcome<DurableRecoveryManifest>.Failure(result.Error!.Code);
    }

    public RestorePlanBuilder CreateRestorePlanner() => new(_files, _clock);

    public RestoreExecutor CreateRestoreExecutor(IMutationLock? mutationLock = null) =>
        new(mutationLock ?? new WindowsOperationLock(stateDirectory), journal, CreateRestorePlanner(), remote, new WindowsRestoreStager(), _clock);

    public Outcome<ModelCleanupCoordinator> CreateModelCleanup(string root, IEnumerable<ExclusionRule> exclusions,
        CancellationToken cancellationToken = default, IMutationLock? mutationLock = null)
    {
        var boundary = CleanupPathBoundary.Create([root], cancellationToken);
        if (!boundary.IsSuccess) return Outcome<ModelCleanupCoordinator>.Failure(boundary.Error!.Code);
        var policy = ProtectedDescendantPolicy.Create(_files, exclusions.Append(
            new ExclusionRule(Guid.NewGuid(), stateDirectory, ExclusionScope.Both)), cancellationToken);
        if (!policy.IsSuccess) return Outcome<ModelCleanupCoordinator>.Failure(policy.Error!.Code);
        var identities = new CleanupIdentityValidator(_files);
        var git = new GitIndexProtection(_files, _files);
        var evaluator = new CleanupSafetyEvaluator(boundary.Value!, identities, git, policy.Value!);
        return Outcome<ModelCleanupCoordinator>.Success(new ModelCleanupCoordinator(boundary.Value!, identities,
            new CleanupMembershipReader(_files), evaluator, CreateVerifier(), CreateStore(),
            mutationLock ?? new WindowsOperationLock(stateDirectory), journal, git, new WindowsApprovedEntryRemover(), _clock));
    }

    private ModelVerifier CreateVerifier() =>
        new(remote, new CleanupIdentityValidator(_files), new WindowsVerifiedFileReader());
    private DurableRecoveryStore CreateStore() => new(manifests, _files, stateDirectory);
}
