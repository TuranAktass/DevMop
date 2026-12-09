using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;

namespace DevMop.Cli;

public sealed class RecoveryCommand(string stateDirectory, IModelRepositoryClient remote)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public async Task<int> RunAsync(string[] args, TextWriter writer, CancellationToken cancellationToken = default)
    {
        var store = new SqliteStore(stateDirectory);
        var service = new WindowsRecoveryServices(remote, store, store, stateDirectory);
        try
        {
            switch (args)
            {
                case ["recovery", "discover", "--root", var root] when Path.IsPathFullyQualified(root):
                    return await Answer(writer, await service.DiscoverAsync(root, cancellationToken));
                case ["recovery", "verify", "--root", var root, "--destination", var destination, "--repository",
                    var repository, "--revision", var revision, "--remote-file", var file] when Path.IsPathFullyQualified(root):
                {
                    var reference = ModelSourceDiscovery.Manual(destination, repository, revision, file);
                    if (!reference.IsSuccess) return await Failure(writer, reference.Error!.Code);
                    var state = await store.InitializeAsync(cancellationToken);
                    if (!state.IsSuccess) return await Failure(writer, state.Error!.Code);
                    var verified = await service.VerifyAndSaveAsync(root, reference.Value!.Reference, cancellationToken);
                    return verified.IsSuccess ? await Answer(writer, Outcome<RecoveryManifest>.Success(verified.Value!.Manifest))
                        : await Failure(writer, verified.Error!.Code);
                }
                case ["recovery", "manifest", var idText] when ParseId(idText, out var id):
                    return await Answer(writer, await store.GetManifestAsync(id, cancellationToken));
                case ["recovery", "export", var idText, "--format", var format] when ParseId(idText, out var id) &&
                    format is ("powershell" or "python"):
                {
                    var stored = await store.GetManifestAsync(id, cancellationToken);
                    if (!stored.IsSuccess) return await Failure(writer, stored.Error!.Code);
                    var script = RestoreScriptGenerator.Generate(stored.Value!,
                        format == "python" ? RestoreScriptFormat.Python : RestoreScriptFormat.PowerShell, cancellationToken);
                    if (!script.IsSuccess) return await Failure(writer, script.Error!.Code);
                    await Write(writer, new { format, script = script.Value });
                    return 0;
                }
                case ["recovery", "restore", "plan", var idText, "--root", var root]
                    when ParseId(idText, out var id) && Path.IsPathFullyQualified(root):
                {
                    var durable = await service.ReadForRestoreAsync(id, root, cancellationToken);
                    if (!durable.IsSuccess) return await Failure(writer, durable.Error!.Code);
                    var plan = await service.CreateRestorePlanner().PrepareAsync(durable.Value!, root, cancellationToken);
                    if (!plan.IsSuccess) return await Failure(writer, plan.Error!.Code);
                    var saved = await store.SaveRestoreReceiptAsync(RestorePlanReceipt.Create(plan.Value!, root), cancellationToken);
                    return saved.IsSuccess ? await Answer(writer, plan) : await Failure(writer, saved.Error!.Code);
                }
                case ["recovery", "restore", "apply", var planText, "--hash", var digest, "--yes"]
                    when ParseId(planText, out var planId) && digest.Length == 64 && digest.All(Uri.IsHexDigit):
                {
                    var receipt = await store.GetRestoreReceiptAsync(planId, cancellationToken);
                    if (!receipt.IsSuccess) return await Failure(writer, receipt.Error!.Code);
                    var reviewed = receipt.Value!;
                    if (!reviewed.ContentHash.Equals(digest, StringComparison.OrdinalIgnoreCase))
                        return await Failure(writer, ApplicationErrorCode.StaleState);
                    var durable = await service.ReadForRestoreAsync(reviewed.ManifestId, reviewed.ProjectRoot, cancellationToken);
                    if (!durable.IsSuccess) return await Failure(writer, durable.Error!.Code);
                    var plan = await service.CreateRestorePlanner().RebuildAsync(durable.Value!, reviewed, cancellationToken);
                    if (!plan.IsSuccess) return await Failure(writer, plan.Error!.Code);
                    var reconciled = await store.ReconcileInterruptedAsync(new WindowsOperationLock(stateDirectory), cancellationToken);
                    if (!reconciled.IsSuccess) return await Failure(writer, reconciled.Error!.Code);
                    var result = await service.CreateRestoreExecutor().ExecuteAsync(plan.Value!, planId, reviewed.ContentHash,
                        cancellationToken);
                    if (!result.IsSuccess) return await Failure(writer, result.Error!.Code);
                    await Write(writer, result.Value);
                    return result.Value!.Status switch
                    {
                        OperationStatus.Completed => 0,
                        OperationStatus.Partial or OperationStatus.Interrupted => 3,
                        OperationStatus.Cancelled => 130,
                        _ => 7
                    };
                }
                default:
                    return await Failure(writer, ApplicationErrorCode.InvalidInput, 2);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Write(writer, new { status = OperationStatus.Cancelled });
            return 130;
        }
    }

    private static bool ParseId(string text, out Guid id) => Guid.TryParse(text, out id) && id != Guid.Empty;

    private static async Task<int> Answer<T>(TextWriter writer, Outcome<T> outcome)
    {
        if (!outcome.IsSuccess) return await Failure(writer, outcome.Error!.Code);
        await Write(writer, outcome.Value);
        return 0;
    }

    private static async Task<int> Failure(TextWriter writer, ApplicationErrorCode error, int? code = null)
    {
        await Write(writer, new { error });
        return code ?? error switch
        {
            ApplicationErrorCode.InvalidInput => 2,
            ApplicationErrorCode.SafetyBlocked => 4,
            ApplicationErrorCode.StaleState => 5,
            ApplicationErrorCode.Conflict => 6,
            _ => 7
        };
    }

    private static Task Write<T>(TextWriter writer, T value) =>
        writer.WriteLineAsync(JsonSerializer.Serialize(value, JsonOptions));
}
