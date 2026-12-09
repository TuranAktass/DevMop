using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Lifecycle;
using DevMop.Application.Recovery;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;
using DevMop.Providers;

namespace DevMop.Cli;

public sealed class LifecycleCommand(string stateDirectory, IModelRepositoryClient remote)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public async Task<int> RunAsync(string[] args, TextWriter writer, CancellationToken token = default)
    {
        var store = new SqliteStore(stateDirectory);
        var recovery = new WindowsRecoveryServices(remote, store, store, stateDirectory);
        var service = new WindowsLifecycleServices(stateDirectory, store, store, recovery, EcosystemProviderCatalog.Create,
            store.ListExclusionsAsync);
        try
        {
            switch (args)
            {
                case ["hibernate", "plan", "--project", var id, "--root", var root] when ParseId(id, out var project):
                    return await Review(await service.PlanHibernateAsync(project, root, cancellationToken: token));
                case ["hibernate", "plan", "--project", var id, "--root", var root, "--destination", var destination,
                    "--repository", var repository, "--revision", var revision, "--remote-file", var file] when ParseId(id, out var project):
                {
                    var source = ModelSourceDiscovery.Manual(destination, repository, revision, file);
                    return source.IsSuccess ? await Review(await service.PlanHibernateAsync(project, root, source.Value!.Reference, token))
                        : await Error(source.Error!.Code);
                }
                case ["lifecycle", "status", "--project", var id] when ParseId(id, out var project):
                {
                    var reconciled = await store.ReconcileInterruptedAsync(new WindowsOperationLock(stateDirectory), token);
                    if (!reconciled.IsSuccess && reconciled.Error!.Code != ApplicationErrorCode.Conflict)
                        return await Error(reconciled.Error.Code);
                    var state = await service.ReadStateAsync(project, token);
                    if (!state.IsSuccess) return await Error(state.Error!.Code);
                    await Write(state.Value);
                    return 0;
                }
                case ["restore", "plan", "--project", var id] when ParseId(id, out var project):
                {
                    var plan = await service.PlanWakeUpAsync(project, token);
                    if (plan.Error?.Code != ApplicationErrorCode.Unsupported) return await Review(plan);
                    var state = await service.ReadStateAsync(project, token);
                    if (!state.IsSuccess) return await Error(state.Error!.Code);
                    if (state.Value is not { Missing.IsEmpty: false, LastHibernate.Review: { ManifestId: null } review })
                        return await Review(plan);
                    var toolchains = await WindowsDependencyToolchains.CheckAsync(review.Recipes,
                        WindowsDependencyToolchains.SearchPath(), token);
                    await Write(new { status = "manualRequired", state.Value.Missing, review.Recipes, toolchains });
                    return 7;
                }
                case [var command, "apply", var target, "--hash", var hash, "--yes"] when command is "hibernate" or "restore" &&
                    ParseId(target, out var plan) && hash.Length == 64 && hash.All(Uri.IsHexDigit):
                {
                    var reconciled = await store.ReconcileInterruptedAsync(new WindowsOperationLock(stateDirectory), token);
                    if (!reconciled.IsSuccess) return await Error(reconciled.Error!.Code);
                    var result = await service.ApplyAsync(plan, hash,
                        command == "hibernate" ? LifecycleOperationKind.Hibernate : LifecycleOperationKind.WakeUp, token);
                    if (!result.IsSuccess) return await Error(result.Error!.Code);
                    await Write(result.Value);
                    return result.Value!.Status switch
                    {
                        OperationStatus.Completed => 0,
                        OperationStatus.Partial or OperationStatus.Interrupted => 3,
                        OperationStatus.Cancelled => 130,
                        _ => 7
                    };
                }
                default: return await Error(ApplicationErrorCode.InvalidInput);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await Write(new { status = OperationStatus.Cancelled });
            return 130;
        }

        async Task<int> Review(Outcome<LifecycleReview> result)
        {
            if (!result.IsSuccess) return await Error(result.Error!.Code);
            var review = result.Value!;
            await Write(new { review.Id, review.ContentHash, review.ExpiresUtc, Review = review });
            return 0;
        }

        async Task<int> Error(ApplicationErrorCode error)
        {
            await Write(new { error });
            return error switch
            {
                ApplicationErrorCode.InvalidInput => 2,
                ApplicationErrorCode.SafetyBlocked => 4,
                ApplicationErrorCode.StaleState => 5,
                ApplicationErrorCode.Conflict => 6,
                _ => 7
            };
        }

        Task Write<T>(T value) => writer.WriteLineAsync(JsonSerializer.Serialize(value, JsonOptions));
    }

    private static bool ParseId(string text, out Guid id) => Guid.TryParse(text, out id) && id != Guid.Empty;
}
