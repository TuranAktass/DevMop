using System.Runtime.CompilerServices;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;

namespace DevMop.Providers.GlobalCaches;

public sealed class NuGetCacheProvider(IToolProbeRunner? probes = null) : IGlobalCacheProvider
{
    public string Id => "nuget";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var packages = CacheLocator.Configured(environment, "nuget.packages", "NUGET_PACKAGES");
        var http = CacheLocator.Configured(environment, "nuget.http", "NUGET_HTTP_CACHE_PATH");
        var temp = CacheLocator.Configured(environment, "nuget.temp", "NUGET_SCRATCH");
        if (probes is not null && (packages is null || http is null || temp is null))
        {
            var response = await probes.RunAsync(ToolProbe.NuGetLocations, cancellationToken);
            if (response.IsSuccess)
            {
                var mapped = Parse(response.Value!.Text);
                if (packages is null && mapped.TryGetValue("global-packages", out var packagePath)) packages = packagePath;
                if (http is null && mapped.TryGetValue("http-cache", out var httpPath)) http = httpPath;
                if (temp is null && mapped.TryGetValue("temp", out var tempPath)) temp = tempPath;
            }
        }
        var candidates = new[]
        {
            (GlobalCacheKind.NuGetPackages, packages ?? CacheLocator.Default(Path.Combine(environment.UserDirectory, ".nuget", "packages")),
                CacheCleanupScope.SelectedChildren),
            (GlobalCacheKind.NuGetHttp, http ?? CacheLocator.Default(Path.Combine(environment.LocalDataDirectory, "NuGet", "v3-cache")),
                CacheCleanupScope.SelectedChildren),
            (GlobalCacheKind.NuGetTemporary, temp ?? CacheLocator.Default(Path.Combine(environment.TemporaryDirectory, "NuGetScratch")),
                CacheCleanupScope.ReportOnly)
        };
        foreach (var (kind, path, cleanup) in candidates)
        {
            var result = await CacheLocator.LocateAsync(fileSystem, kind, path, cleanup, false, cancellationToken);
            if (CacheLocator.Report(result, path)) yield return result;
        }
    }

    private static Dictionary<string, CachePath> Parse(string output)
    {
        var paths = new Dictionary<string, CachePath>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var path = line[(colon + 1)..].Trim();
            if (Path.IsPathFullyQualified(path))
                paths.TryAdd(line[..colon].Trim(), new CachePath(path, CacheLocationSource.Tool));
        }
        return paths;
    }
}
