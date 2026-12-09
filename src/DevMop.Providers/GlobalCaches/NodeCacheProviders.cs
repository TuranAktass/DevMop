using System.Runtime.CompilerServices;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;

namespace DevMop.Providers.GlobalCaches;

public sealed class NpmCacheProvider(IToolProbeRunner? probes = null) : IGlobalCacheProvider
{
    public string Id => "npm";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var path = CacheLocator.Configured(environment, "npm.cache", "npm_config_cache") ??
            await CacheLocator.ProbeAsync(probes, ToolProbe.NpmCacheDirectory, cancellationToken) ??
            CacheLocator.Default(Path.Combine(environment.LocalDataDirectory, "npm-cache"));
        var result = await CacheLocator.LocateAsync(fileSystem, GlobalCacheKind.Npm, path,
            CacheCleanupScope.SelectedChildren, false, cancellationToken);
        if (CacheLocator.Report(result, path)) yield return result;
    }
}

public sealed class PnpmCacheProvider(IToolProbeRunner? probes = null) : IGlobalCacheProvider
{
    public string Id => "pnpm";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var configured = CacheLocator.Configured(environment, "pnpm.store", "npm_config_store_dir") ??
            await CacheLocator.ProbeAsync(probes, ToolProbe.PnpmStoreDirectory, cancellationToken);
        var home = environment.Variable("PNPM_HOME");
        var path = configured ?? (home is null
            ? CacheLocator.Default(Path.Combine(environment.LocalDataDirectory, "pnpm", "store"))
            : new CachePath(Path.Combine(home, "store"), CacheLocationSource.Environment));
        var result = await CacheLocator.LocateAsync(fileSystem, GlobalCacheKind.Pnpm, path,
            CacheCleanupScope.ReportOnly, true, cancellationToken);
        if (CacheLocator.Report(result, path)) yield return result;
    }
}
