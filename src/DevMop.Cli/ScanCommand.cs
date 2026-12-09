using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Providers;

namespace DevMop.Cli;

public sealed class ScanCommand(IReadOnlyFileSystem fileSystem)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private const string Usage =
        "devmop scan --root PATH [--exclude PATH] [--json] | devmop projects list [--root PATH] | devmop projects inspect ID [--root PATH]";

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
            var resolved = await new ScanRootResolver(fileSystem).ResolveAsync(roots, exclusions, cancellationToken);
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
            var result = await new ScanSessionRunner(fileSystem)
                .RunAsync(scope, registry.Value!, new ConsoleScanProgress(stderr), cancellationToken);

            switch (command.Mode)
            {
                case ScanMode.List:
                    await WriteAsync(stdout, new { result.Status, result.Discovery.Projects, result.Warnings });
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
                        technologies = result.Discovery.Technologies.Where(entry => entry.ProjectId == command.ProjectId),
                        proposals = result.Proposals.Where(entry => entry.ProjectId == command.ProjectId),
                        result.Warnings
                    });
                    break;
                default:
                    await WriteAsync(stdout, result);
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
            if (option is not ("--root" or "--exclude") || next == args.Length || args[next].StartsWith("--", StringComparison.Ordinal))
                return false;
            try
            {
                var path = Path.GetFullPath(args[next++], workingDirectory);
                if (option == "--root") options.Roots.Add(path);
                else options.Exclusions.Add(path);
            }
            catch (Exception exception) when (exception is ArgumentException or IOException)
            {
                return false;
            }
        }
        if (options.Roots.Count == 0) options.Roots.Add(workingDirectory);
        return true;
    }

    private static Task WriteAsync<T>(TextWriter stdout, T response) =>
        stdout.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions));

    private enum ScanMode { Scan, List, Inspect }

    private sealed record Options(ScanMode Mode, Guid? ProjectId, List<string> Roots, List<string> Exclusions);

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
