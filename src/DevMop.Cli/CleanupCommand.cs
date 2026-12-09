using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Safety;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;
using DevMop.Providers;

namespace DevMop.Cli;

public sealed class CleanupCommand(WindowsFileSystemReader fileSystem, string stateDirectory)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    private const string Usage = "devmop cleanup plan --project ID --kind build-output --action permanent [--root PATH] " +
        "| devmop cleanup apply PLAN_ID --hash HASH --yes";

    public async Task<int> RunAsync(string[] args, string workingDirectory, TextWriter stdout,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (args is ["cleanup", "plan", ..] && TryParsePlan(args, workingDirectory, out var options))
                return await PlanAsync(options, stdout, cancellationToken);
            if (args is ["cleanup", "apply", var idText, "--hash", var hash, "--yes"] &&
                Guid.TryParse(idText, out var id) && id != Guid.Empty && hash.Length == 64 && hash.All(Uri.IsHexDigit))
                return await ApplyAsync(id, hash.ToUpperInvariant(), stdout, cancellationToken);

            await WriteAsync(stdout, new { error = ApplicationErrorCode.InvalidInput, usage = Usage });
            return 2;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await WriteAsync(stdout, new { status = OperationStatus.Cancelled });
            return 130;
        }
    }

    private async Task<int> PlanAsync(PlanOptions options, TextWriter stdout, CancellationToken cancellationToken)
    {
        var roots = options.Roots.ToImmutableArray();
        var stored = await new SqliteStore(stateDirectory).ListExclusionsAsync(cancellationToken);
        if (!stored.IsSuccess) return await ErrorAsync(stdout, stored.Error!.Code);
        var exclusions = options.Exclusions.Concat(stored.Value.Select(rule => rule.Pattern)).Append(stateDirectory).ToImmutableArray();
        var now = DateTimeOffset.UtcNow;
        var scope = await new ScanRootResolver(fileSystem).ResolveAsync(
            roots.Select(path => new ScanRoot(Guid.NewGuid(), path, now)),
            exclusions.Select(path => new ExclusionRule(Guid.NewGuid(), path, ExclusionScope.Scan)), cancellationToken);
        if (!scope.IsSuccess) return await ErrorAsync(stdout, scope.Error!.Code);
        var registry = EcosystemProviderCatalog.Create(scope.Value!, cancellationToken);
        if (!registry.IsSuccess) return await ErrorAsync(stdout, registry.Error!.Code);
        var scan = await new ScanSessionRunner(fileSystem).RunAsync(scope.Value!, registry.Value!,
            cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (scan.Status != ScanStatus.Completed)
        {
            await WriteAsync(stdout, new { scan.Status, scan.Warnings });
            return 3;
        }
        var selected = scan.Proposals.Where(proposal => proposal.ProjectId == options.ProjectId && proposal.Kind == options.Kind)
            .Select(proposal => new CleanupSelection(Guid.NewGuid(), proposal)).ToArray();
        if (selected.Length == 0) return await ErrorAsync(stdout, ApplicationErrorCode.MissingPath);

        var services = CreateServices(roots, exclusions);
        if (!services.IsSuccess) return await ErrorAsync(stdout, services.Error!.Code);
        var prepared = await services.Value!.Builder.PrepareAsync(selected, options.Action!.Value, cancellationToken);
        if (!prepared.IsSuccess) return await ErrorAsync(stdout, prepared.Error!.Code);
        var plan = prepared.Value!;
        if (plan.Action == CleanupAction.Recycle && plan.Targets.Any(target => target.Snapshot.Entry.Kind != FileSystemEntryKind.File))
            return await ErrorAsync(stdout, ApplicationErrorCode.Unsupported);
        var receipt = CleanupPlanReceipt.Create(plan, roots, exclusions);
        var persisted = await services.Value.Store.SaveReceiptAsync(receipt, cancellationToken);
        if (!persisted.IsSuccess) return await ErrorAsync(stdout, persisted.Error!.Code);

        await WriteAsync(stdout, new
        {
            plan.Id, plan.ContentHash, plan.Action, plan.CreatedUtc, plan.ExpiresUtc,
            targets = plan.Targets.Select(target => new
            {
                target.CandidateId, target.Snapshot.Entry.Path, target.Kind, target.Recoverability, target.Safety,
                target.Snapshot.Entry.Size, target.Descendants
            })
        });
        return 0;
    }

    private async Task<int> ApplyAsync(Guid id, string hash, TextWriter stdout, CancellationToken cancellationToken)
    {
        var store = new SqliteStore(stateDirectory);
        var read = await store.GetReceiptAsync(id, cancellationToken);
        if (!read.IsSuccess) return await ErrorAsync(stdout, read.Error!.Code);
        var receipt = read.Value!;
        if (!string.Equals(receipt.ContentHash, hash, StringComparison.Ordinal))
            return await ErrorAsync(stdout, ApplicationErrorCode.StaleState);

        var currentExclusions = await store.ListExclusionsAsync(cancellationToken);
        if (!currentExclusions.IsSuccess) return await ErrorAsync(stdout, currentExclusions.Error!.Code);
        var services = CreateServices(receipt.Roots,
            receipt.Exclusions.AddRange(currentExclusions.Value.Select(rule => rule.Pattern)).Add(stateDirectory));
        if (!services.IsSuccess) return await ErrorAsync(stdout, services.Error!.Code);
        var rebuilt = await services.Value!.Builder.RebuildAsync(receipt, cancellationToken);
        if (!rebuilt.IsSuccess) return await ErrorAsync(stdout,
            rebuilt.Error!.Code == ApplicationErrorCode.MissingPath ? ApplicationErrorCode.StaleState : rebuilt.Error.Code);
        var approved = services.Value.Approvals.Approve(rebuilt.Value!, id, hash, cancellationToken);
        if (!approved.IsSuccess) return await ErrorAsync(stdout, approved.Error!.Code);
        var reconciled = await store.ReconcileInterruptedAsync(services.Value.Lock, cancellationToken);
        if (!reconciled.IsSuccess)
            return await ErrorAsync(stdout, reconciled.Error!.Code, reconciled.Error.Code == ApplicationErrorCode.Conflict ? 6 : null);

        var executed = await services.Value.Executor.ExecuteAsync(approved.Value!, cancellationToken);
        if (!executed.IsSuccess) return await ErrorAsync(stdout, executed.Error!.Code);
        var operation = executed.Value!;
        await WriteAsync(stdout, new { receipt.Action, operation });
        return operation.Status switch
        {
            OperationStatus.Completed => 0,
            OperationStatus.Partial or OperationStatus.Interrupted => 3,
            OperationStatus.Cancelled => 130,
            _ => 1
        };
    }

    private Outcome<Services> CreateServices(ImmutableArray<string> roots, ImmutableArray<string> exclusions)
    {
        var boundary = CleanupPathBoundary.Create(roots);
        if (!boundary.IsSuccess) return Outcome<Services>.Failure(boundary.Error!.Code);
        if (exclusions.Any(string.IsNullOrWhiteSpace))
            return Outcome<Services>.Failure(ApplicationErrorCode.InvalidInput);
        var policy = ProtectedDescendantPolicy.Create(fileSystem,
            exclusions.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => new ExclusionRule(Guid.NewGuid(), path, ExclusionScope.Both)));
        if (!policy.IsSuccess) return Outcome<Services>.Failure(policy.Error!.Code);
        var identities = new CleanupIdentityValidator(fileSystem);
        var git = new GitIndexProtection(fileSystem, fileSystem);
        var evaluator = new CleanupSafetyEvaluator(boundary.Value!, identities, git, policy.Value!);
        var members = new CleanupMembershipReader(fileSystem);
        var clock = TimeProvider.System;
        var builder = new CleanupPlanBuilder(boundary.Value!, identities, members, evaluator, clock);
        var approval = new CleanupPlanApprovalService(boundary.Value!, identities, members, evaluator, clock);
        var mutationLock = new WindowsOperationLock(stateDirectory);
        var journal = new SqliteStore(stateDirectory);
        var executor = new CleanupExecutor(mutationLock, journal, approval, boundary.Value!, identities, git,
            new WindowsApprovedEntryRemover(), clock, new WindowsRecycleBinRemover());
        return Outcome<Services>.Success(new Services(builder, approval, mutationLock, journal, executor));
    }

    private static bool TryParsePlan(string[] args, string workingDirectory, out PlanOptions options)
    {
        options = new PlanOptions([], []);
        if ((args.Length - 2) % 2 != 0) return false;
        try
        {
            for (int index = 2; index < args.Length; index += 2)
            {
                var value = args[index + 1];
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return false;
                switch (args[index])
                {
                    case "--root":
                        options.Roots.Add(Path.GetFullPath(value, workingDirectory));
                        break;
                    case "--exclude":
                        options.Exclusions.Add(Path.GetFullPath(value, workingDirectory));
                        break;
                    case "--project" when options.ProjectId == Guid.Empty && Guid.TryParse(value, out var id):
                        options.ProjectId = id;
                        break;
                    case "--kind" when options.Kind == ArtifactKind.Unknown:
                        options.Kind = value switch
                        {
                            "build-output" => ArtifactKind.BuildOutput,
                            "dependency-cache" => ArtifactKind.DependencyCache,
                            "tool-cache" => ArtifactKind.ToolCache,
                            _ => ArtifactKind.Unknown
                        };
                        if (options.Kind == ArtifactKind.Unknown) return false;
                        break;
                    case "--action" when options.Action is null:
                        options.Action = value switch
                        {
                            "permanent" => CleanupAction.PermanentlyDelete,
                            "recycle" => CleanupAction.Recycle,
                            _ => null
                        };
                        if (options.Action is null) return false;
                        break;
                    default:
                        return false;
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            return false;
        }
        if (options.Roots.Count == 0) options.Roots.Add(workingDirectory);
        return options.ProjectId != Guid.Empty && options.Kind != ArtifactKind.Unknown && options.Action is not null;
    }

    private static async Task<int> ErrorAsync(TextWriter writer, ApplicationErrorCode code, int? exitCode = null)
    {
        await WriteAsync(writer, new { error = code });
        return exitCode ?? code switch
        {
            ApplicationErrorCode.InvalidInput => 2,
            ApplicationErrorCode.SafetyBlocked => 4,
            ApplicationErrorCode.StaleState => 5,
            _ => 1
        };
    }

    private static Task WriteAsync<T>(TextWriter writer, T response) =>
        writer.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions));

    private sealed class PlanOptions(List<string> roots, List<string> exclusions)
    {
        public List<string> Roots { get; } = roots;
        public List<string> Exclusions { get; } = exclusions;
        public Guid ProjectId { get; set; }
        public ArtifactKind Kind { get; set; } = ArtifactKind.Unknown;
        public CleanupAction? Action { get; set; }
    }

    private sealed record Services(CleanupPlanBuilder Builder, CleanupPlanApprovalService Approvals,
        WindowsOperationLock Lock, SqliteStore Store, CleanupExecutor Executor);
}
