using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers.Recovery;

namespace DevMop.Desktop;

public sealed partial class DesktopWorkspace
{
    private static readonly Lazy<HttpClient> ModelHttp = new(HuggingFaceClient.CreateHttpClient);
    private WindowsRecoveryServices RecoveryServices => new(
        new HuggingFaceClient(ModelHttp.Value, () => Environment.GetEnvironmentVariable("HF_TOKEN")),
        _store, _store, _stateDirectory);

    public Task<Outcome<ImmutableArray<DetectedModelSource>>> DiscoverModelsAsync(string root, CancellationToken token) =>
        Task.Run(async () => await RecoveryServices.DiscoverAsync(root, token), token);

    public Task<Outcome<RecoveryManifest>> VerifyModelAsync(string root, ModelSourceReference reference, CancellationToken token) =>
        Task.Run(async () =>
        {
            var initialized = await _store.InitializeAsync(token);
            if (!initialized.IsSuccess) return Outcome<RecoveryManifest>.Failure(initialized.Error!.Code);
            var result = await RecoveryServices.VerifyAndSaveAsync(root, reference, token);
            return result.IsSuccess ? Outcome<RecoveryManifest>.Success(result.Value!.Manifest)
                : Outcome<RecoveryManifest>.Failure(result.Error!.Code);
        }, token);

    public async Task<Outcome<string>> ExportModelRestoreAsync(Guid manifestId, RestoreScriptFormat format, CancellationToken token)
    {
        var result = await _store.GetManifestAsync(manifestId, token);
        return result.IsSuccess ? RestoreScriptGenerator.Generate(result.Value!, format, token)
            : Outcome<string>.Failure(result.Error!.Code);
    }

    public Task<Outcome<RestorePlan>> PrepareModelRestoreAsync(Guid manifestId, string root, CancellationToken token) =>
        Task.Run(async () =>
        {
            var service = RecoveryServices;
            var durable = await service.ReadForRestoreAsync(manifestId, root, token);
            return durable.IsSuccess ? await service.CreateRestorePlanner().PrepareAsync(durable.Value!, root, token)
                : Outcome<RestorePlan>.Failure(durable.Error!.Code);
        }, token);

    public Task<Outcome<OperationExecution>> RestoreModelAsync(RestorePlan plan, CancellationToken token) => Task.Run(async () =>
    {
        var reconciled = await ReconcileAsync(token);
        if (!reconciled.IsSuccess) return Outcome<OperationExecution>.Failure(reconciled.Error!.Code);
        return await RecoveryServices.CreateRestoreExecutor().ExecuteAsync(plan, plan.Id, plan.ContentHash, token);
    }, token);

    public Task<Outcome<ModelCleanupReview>> ReviewModelCleanupAsync(string root, ModelSourceReference source,
        CancellationToken token) => Task.Run(async () =>
    {
        var settings = await LoadSettingsAsync(token);
        if (!settings.IsSuccess) return Outcome<ModelCleanupReview>.Failure(settings.Error!.Code);
        var service = RecoveryServices.CreateModelCleanup(root, CleanupExclusions(settings.Value!), token);
        return service.IsSuccess
            ? await service.Value!.PrepareAsync(ProjectDiscovery.IdentityForPath(root), root, source, token)
            : Outcome<ModelCleanupReview>.Failure(service.Error!.Code);
    }, token);

    public Task<Outcome<OperationExecution>> ApplyModelCleanupAsync(string root, ModelCleanupReview review,
        CancellationToken token) => Task.Run(async () =>
    {
        var settings = await LoadSettingsAsync(token);
        if (!settings.IsSuccess) return Outcome<OperationExecution>.Failure(settings.Error!.Code);
        var service = RecoveryServices.CreateModelCleanup(root, CleanupExclusions(settings.Value!), token);
        if (!service.IsSuccess) return Outcome<OperationExecution>.Failure(service.Error!.Code);
        var reconciled = await ReconcileAsync(token);
        if (!reconciled.IsSuccess) return Outcome<OperationExecution>.Failure(reconciled.Error!.Code);
        return await service.Value!.ExecuteAsync(review, review.Plan.Id, review.Plan.ContentHash, token);
    }, token);
}
