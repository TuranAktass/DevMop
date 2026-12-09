using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Providers;
using DevMop.Providers.GlobalCaches;

namespace DevMop.Cli;

public sealed class CacheAnalysisCommand(IReadOnlyFileSystem fileSystem, GlobalCacheEnvironment environment,
    IToolProbeRunner? probes = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public async Task<int> RunAsync(string[] args, string cwd, TextWriter stdout,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (args is ["caches", "list"])
            {
                var found = await DiscoverAsync(cancellationToken);
                await WriteAsync(stdout, found);
                return found.Warnings.IsEmpty ? 0 : 3;
            }
            if (args is ["caches", "inspect", var name] && char.IsAsciiLetter(name.FirstOrDefault()) &&
                Enum.TryParse<GlobalCacheKind>(name, ignoreCase: true, out var kind) && Enum.IsDefined(kind))
            {
                var found = await DiscoverAsync(cancellationToken);
                var location = found.Locations.FirstOrDefault(cache => cache.Kind == kind);
                if (location is null) return await ErrorAsync(stdout, ApplicationErrorCode.MissingPath, 1);
                var analysis = await new GlobalCacheAnalyzer(fileSystem).AnalyzeAsync(location, cancellationToken);
                if (!analysis.IsSuccess) return await ErrorAsync(stdout, analysis.Error!.Code, 1);
                await WriteAsync(stdout, analysis.Value);
                return analysis.Value!.Storage.Warnings.IsEmpty ? 0 : 3;
            }
            if (args is ["large-files", "list", ..] && TryParseLargeOptions(args, cwd, out var options))
                return await ListLargeAsync(options, stdout, cancellationToken);
            return await ErrorAsync(stdout, ApplicationErrorCode.InvalidInput, 2);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await WriteAsync(stdout, new { status = ScanStatus.Cancelled });
            return 130;
        }
    }

    private async Task<int> ListLargeAsync(LargeOptions options, TextWriter stdout, CancellationToken cancellationToken)
    {
        var scope = await new ScanRootResolver(fileSystem).ResolveAsync(
            options.Roots.Select(path => new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)),
            options.Exclusions.Select(path => new ExclusionRule(Guid.NewGuid(), path, ExclusionScope.Scan)), cancellationToken);
        if (!scope.IsSuccess) return await ErrorAsync(stdout, scope.Error!.Code, 1);
        var cache = await DiscoverAsync(cancellationToken);
        var registry = EcosystemProviderCatalog.Create(scope.Value!, cancellationToken);
        if (!registry.IsSuccess) return await ErrorAsync(stdout, registry.Error!.Code, 1);
        var scanned = await new ScanSessionRunner(fileSystem).RunAsync(scope.Value!, registry.Value!,
            cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var cachePaths = cache.Locations.Select(location => location.Path).Concat(scanned.Proposals
            .Where(proposal => proposal.Kind is ArtifactKind.ToolCache or ArtifactKind.DependencyCache)
            .Select(proposal => proposal.Path)).Distinct(StringComparer.OrdinalIgnoreCase);

        var items = new List<LargeFileObservation>();
        var errors = new HashSet<ApplicationErrorCode>();
        await foreach (var result in new LargeFileAnalyzer(fileSystem).ScanAsync(scope.Value!, cachePaths, options.MinimumBytes,
            cancellationToken))
        {
            if (!result.IsSuccess) errors.Add(result.Error!.Code);
            else if (items.Count < 10_000) items.Add(result.Value!);
            else
            {
                errors.Add(ApplicationErrorCode.Unavailable);
                break;
            }
        }
        bool partial = errors.Count > 0 || !cache.Warnings.IsEmpty || !scanned.Warnings.IsEmpty;
        await WriteAsync(stdout, new
        {
            status = partial ? ScanStatus.Partial : ScanStatus.Completed,
            options.MinimumBytes,
            items = items.OrderByDescending(item => item.Size.LogicalBytes).ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase),
            warnings = errors.Order(), cacheWarnings = cache.Warnings, scanWarnings = scanned.Warnings
        });
        return partial ? 3 : 0;
    }

    private ValueTask<CacheDiscoveryResult> DiscoverAsync(CancellationToken cancellationToken) =>
        new GlobalCacheDiscovery(fileSystem).DiscoverAsync(GlobalCacheCatalog.Create(probes), environment, cancellationToken);

    private static bool TryParseLargeOptions(string[] args, string cwd, out LargeOptions options)
    {
        options = new LargeOptions([], [], AppSettings.DefaultLargeFileThresholdBytes);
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
                        options.Roots.Add(Path.GetFullPath(value, cwd));
                        break;
                    case "--exclude":
                        options.Exclusions.Add(Path.GetFullPath(value, cwd));
                        break;
                    case "--min-size" when TrySize(value, out var bytes):
                        options = options with { MinimumBytes = bytes };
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
        if (options.Roots.Count == 0) options.Roots.Add(cwd);
        return true;
    }

    private static bool TrySize(string value, out long size)
    {
        size = 0;
        foreach (var (suffix, factor) in new[] { ("GiB", 1L << 30), ("MiB", 1L << 20), ("KiB", 1L << 10), ("B", 1L), ("", 1L) })
        {
            if (!value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!long.TryParse(value.AsSpan(0, value.Length - suffix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out var count) || count <= 0 || count > long.MaxValue / factor)
                return false;
            size = count * factor;
            return true;
        }
        return false;
    }

    private static async Task<int> ErrorAsync(TextWriter writer, ApplicationErrorCode error, int code)
    {
        await WriteAsync(writer, new { error });
        return code;
    }

    private static Task WriteAsync<T>(TextWriter writer, T value) =>
        writer.WriteLineAsync(JsonSerializer.Serialize(value, JsonOptions));

    private sealed record LargeOptions(List<string> Roots, List<string> Exclusions, long MinimumBytes);
}
