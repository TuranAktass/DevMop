using System.Runtime.CompilerServices;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;

namespace DevMop.Providers.GlobalCaches;

public sealed class PipCacheProvider(IToolProbeRunner? probes = null) : IGlobalCacheProvider
{
    public string Id => "pip";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var path = CacheLocator.Configured(environment, "pip.cache", "PIP_CACHE_DIR") ??
            await CacheLocator.ProbeAsync(probes, ToolProbe.PipCacheDirectory, cancellationToken) ??
            CacheLocator.Default(Path.Combine(environment.LocalDataDirectory, "pip", "Cache"));
        var result = await CacheLocator.LocateAsync(fileSystem, GlobalCacheKind.Pip, path,
            CacheCleanupScope.SelectedChildren, false, cancellationToken);
        if (!result.IsSuccess)
        {
            if (CacheLocator.Report(result, path)) yield return result;
            yield break;
        }

        var marker = await fileSystem.GetEntryAsync(Path.Combine(result.Value!.Path, "pyvenv.cfg"), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (marker.IsSuccess)
        {
            yield return Outcome<GlobalCacheLocation>.Failure(ApplicationErrorCode.SafetyBlocked);
            yield break;
        }
        if (marker.Error!.Code != ApplicationErrorCode.MissingPath)
        {
            yield return Outcome<GlobalCacheLocation>.Failure(marker.Error.Code);
            yield break;
        }
        yield return result;
    }
}
