using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Infrastructure.Intelligence;
using DevMop.Infrastructure.Persistence;
using DevMop.Providers;

namespace DevMop.Cli;

public sealed class ScanCommand(IReadOnlyFileSystem fileSystem, SqliteStore? preferences = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private const string Usage =
        "devmop scan --root PATH [--exclude PATH] [--mode MODE] [--diagnostics] [--relative-paths] [--dataset FILE] [--review-index FILE] [--model FILE] | devmop projects list [--root PATH] | devmop projects inspect ID [--root PATH]";

    public async Task<int> RunAsync(string[] args, string workingDirectory, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        if (args is ["--help"] or ["-h"])
        {
            await WriteAsync(stdout, new { usage = Usage });
            return 0;
        }
        if (!TryParse(args, workingDirectory, out var command))
        {
            await WriteAsync(stdout, new { error = ApplicationErrorCode.InvalidInput, usage = Usage });
            return 2;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            var roots = command.Roots.Select(path => new ScanRoot(Guid.NewGuid(), path, now));
            var exclusions = command.Exclusions.Select(path => new ExclusionRule(Guid.NewGuid(), path, ExclusionScope.Scan));
            var resolved = await new ScanRootResolver(fileSystem).ResolveForScanAsync(roots, exclusions, cancellationToken);
            if (!resolved.IsSuccess)
            {
                await WriteAsync(stdout, new { error = resolved.Error!.Code });
                return resolved.Error.Code switch
                {
                    ApplicationErrorCode.InvalidInput => 2,
                    ApplicationErrorCode.SafetyBlocked => 4,
                    _ => 1
                };
            }

            var scope = resolved.Value!;
            var registry = EcosystemProviderCatalog.Create(scope, cancellationToken);
            if (!registry.IsSuccess)
            {
                await WriteAsync(stdout, new { error = registry.Error!.Code });
                return 1;
            }
            var saved = preferences is null || command.NoPreferences ? null : await preferences.ReadDiscoveryPreferencesAsync(cancellationToken);
            if (saved is { IsSuccess: false }) await stderr.WriteLineAsync($"Discovery preferences unavailable ({saved.Error!.Code}).");
            var settings = saved?.Value ?? new DiscoveryOptions();
            IFolderSuggestionEngine? model = null;
            if (command.ModelPath is { } modelPath)
            {
                var loaded = await LinearFolderModel.LoadAsync(modelPath, cancellationToken);
                model = loaded.Value;
                if (!loaded.IsSuccess) await stderr.WriteLineAsync($"Suggestion model unavailable ({loaded.Error!.Code}).");
            }
            var options = settings with { CollectFeatures = command.DatasetPath is not null,
                CollectReviewIndex = command.ReviewPath is not null, SuggestionEngine = model };
            if (command.RootMode is { } rootMode) options = options with { DefaultMode = rootMode, RootModes = [] };
            var result = await new ScanSessionRunner(fileSystem).RunWithDiscoveryAsync(scope, registry.Value!, options,
                new ConsoleScanProgress(stderr), cancellationToken);
            if (result.Status != ScanStatus.Cancelled && command.DatasetPath is { } dataset)
            {
                await WriteJsonLinesAsync(dataset, result.FolderSamples, cancellationToken);
                if (command.ReviewPath is { } review) await WriteJsonLinesAsync(review, result.SampleReferences, cancellationToken);
            }

            switch (command.Mode)
            {
                case ScanMode.List:
                    await WriteAsync(stdout, new { result.Status, result.Discovery.Projects, result.Discovery.LogicalProjects, result.Warnings });
                    break;
                case ScanMode.Inspect:
                    var project = result.Discovery.Projects.FirstOrDefault(entry => entry.Id == command.ProjectId);
                    if (project is null && result.Status != ScanStatus.Cancelled)
                    {
                        await WriteAsync(stdout, new { result.Status, error = ApplicationErrorCode.MissingPath, result.Warnings });
                        return result.Status == ScanStatus.Partial ? 3 : 1;
                    }
                    await WriteAsync(stdout, new
                    {
                        result.Status,
                        project,
                        logicalProject = result.Discovery.LogicalProjects.FirstOrDefault(entry => entry.ProjectId == command.ProjectId),
                        technologies = result.Discovery.Technologies.Where(entry => entry.ProjectId == command.ProjectId),
                        proposals = result.Proposals.Where(entry => entry.ProjectId == command.ProjectId),
                        result.Warnings
                    });
                    break;
                default:
                    if (command.Diagnostics) await WriteAsync(stdout, ScanDiagnostics.Create(scope, result, command.RelativePaths));
                    else await WriteAsync(stdout, result);
                    break;
            }
            return result.Status switch
            {
                ScanStatus.Completed => 0,
                ScanStatus.Partial => 3,
                ScanStatus.Cancelled => 130,
                _ => 1
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await WriteAsync(stdout, new { status = ScanStatus.Cancelled });
            return 130;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await WriteAsync(stdout, new { error = exception is UnauthorizedAccessException ? ApplicationErrorCode.AccessDenied : ApplicationErrorCode.IoFailure });
            return 1;
        }
    }

    private static bool TryParse(string[] args, string workingDirectory, out Options options)
    {
        options = new Options(ScanMode.Scan, null, [], []);
        int next;
        switch (args)
        {
            case ["scan", ..]:
                next = 1;
                break;
            case ["projects", "list", ..]:
                options = options with { Mode = ScanMode.List };
                next = 2;
                break;
            case ["projects", "inspect", var value, ..] when Guid.TryParse(value, out var id) && id != Guid.Empty:
                options = options with { Mode = ScanMode.Inspect, ProjectId = id };
                next = 3;
                break;
            default:
                return false;
        }

        while (next < args.Length)
        {
            var option = args[next++];
            if (option == "--json") continue;
            if (option == "--no-preferences") { options = options with { NoPreferences = true }; continue; }
            if (option == "--diagnostics") { options = options with { Diagnostics = true }; continue; }
            if (option == "--relative-paths") { options = options with { RelativePaths = true }; continue; }
            if (option is not ("--root" or "--exclude" or "--mode" or "--dataset" or "--review-index" or "--model") ||
                next == args.Length || args[next].StartsWith("--", StringComparison.Ordinal))
                return false;
            if (option == "--mode")
            {
                if (!Enum.TryParse<DiscoveryMode>(args[next++], true, out var mode) || !Enum.IsDefined(mode)) return false;
                options = options with { RootMode = mode };
                continue;
            }
            try
            {
                var path = Path.GetFullPath(args[next++], workingDirectory);
                switch (option)
                {
                    case "--root": options.Roots.Add(path); break;
                    case "--exclude": options.Exclusions.Add(path); break;
                    case "--dataset": options = options with { DatasetPath = path }; break;
                    case "--review-index": options = options with { ReviewPath = path }; break;
                    case "--model": options = options with { ModelPath = path }; break;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException)
            {
                return false;
            }
        }
        if (options.Roots.Count == 0) options.Roots.Add(workingDirectory);
        return (!options.RelativePaths || options.Diagnostics) && (options.ReviewPath is null || options.DatasetPath is not null) &&
            (options.Mode == ScanMode.Scan || !options.Diagnostics && options.DatasetPath is null && options.ModelPath is null);
    }

    private static Task WriteAsync<T>(TextWriter stdout, T response) =>
        stdout.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions));

    private enum ScanMode { Scan, List, Inspect }

    private sealed record Options(ScanMode Mode, Guid? ProjectId, List<string> Roots, List<string> Exclusions,
        DiscoveryMode? RootMode = null, bool Diagnostics = false, bool RelativePaths = false, bool NoPreferences = false, string? DatasetPath = null,
        string? ReviewPath = null, string? ModelPath = null);

    private static async Task WriteJsonLinesAsync<T>(string path, IEnumerable<T> records, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true);
        await using var writer = new StreamWriter(output);
        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(JsonSerializer.Serialize(record, JsonOptions).AsMemory(), token);
        }
    }

    private sealed class ConsoleScanProgress(TextWriter stderr) : IProgress<ScanProgress>
    {
        private ScanPhase? _lastPhase;

        public void Report(ScanProgress value)
        {
            if (value.LatestWarning is { } warning)
                stderr.WriteLine($"Warning: {warning.Code}");
            if (_lastPhase == value.Phase) return;
            _lastPhase = value.Phase;
            stderr.WriteLine($"{value.Phase}: {value.Projects} projects, {value.Proposals} proposals");
        }
    }
}
