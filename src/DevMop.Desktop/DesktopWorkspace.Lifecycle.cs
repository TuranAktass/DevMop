using DevMop.Application.Contracts;
using DevMop.Application.Lifecycle;
using DevMop.Application.Recovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Providers;

namespace DevMop.Desktop;

public sealed partial class DesktopWorkspace
{
    private WindowsLifecycleServices Lifecycle => new(_stateDirectory, _store, _store, RecoveryServices,
        EcosystemProviderCatalog.Create, _store.ListExclusionsAsync);

    public Task<Outcome<LifecycleReview>> PlanHibernateAsync(Project project, ModelSourceReference? source,
        CancellationToken token) => Task.Run(async () => await Lifecycle.PlanHibernateAsync(project.Id, project.Path, source, token), token);

    public Task<Outcome<LifecycleReview>> PlanWakeUpAsync(Guid projectId, CancellationToken token) =>
        Task.Run(async () => await Lifecycle.PlanWakeUpAsync(projectId, token), token);

    public Task<Outcome<LifecycleState>> ReadLifecycleAsync(Guid projectId, CancellationToken token) => Task.Run(async () =>
    {
        var reconciled = await ReconcileAsync(token);
        if (!reconciled.IsSuccess && reconciled.Error!.Code != ApplicationErrorCode.Conflict)
            return Outcome<LifecycleState>.Failure(reconciled.Error.Code);
        return await Lifecycle.ReadStateAsync(projectId, token);
    }, token);

    public Task<Outcome<OperationExecution>> ApplyLifecycleAsync(LifecycleReview review, CancellationToken token) => Task.Run(async () =>
    {
        var reconciled = await ReconcileAsync(token);
        if (!reconciled.IsSuccess) return Outcome<OperationExecution>.Failure(reconciled.Error!.Code);
        return await Lifecycle.ApplyAsync(review.Id, review.ContentHash, review.Kind, token);
    }, token);
}
