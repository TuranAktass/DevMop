using System.Runtime.CompilerServices;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;

namespace DevMop.Providers.GlobalCaches;

public sealed class PubCacheProvider : IGlobalCacheProvider
{
    public string Id => "pub";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = CacheLocator.Configured(environment, "pub.cache", "PUB_CACHE") ??
            CacheLocator.Default(Path.Combine(environment.LocalDataDirectory, "Pub", "Cache"));
        var result = await CacheLocator.LocateAsync(fileSystem, GlobalCacheKind.Pub, path,
            CacheCleanupScope.SelectedChildren, false, cancellationToken);
        if (CacheLocator.Report(result, path)) yield return result;
    }
}

public sealed class ModelCacheProvider : IGlobalCacheProvider
{
    public string Id => "model-cache";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var xdg = environment.Variable("XDG_CACHE_HOME");
        var defaultCache = xdg ?? Path.Combine(environment.UserDirectory, ".cache");
        var huggingFace = CacheLocator.Configured(environment, "hf.cache", "HF_HUB_CACHE") ??
            Hub(environment.Variable("HF_HOME"), "huggingface");
        var torch = environment.Override("torch.cache") is { } customTorch
            ? new CachePath(customTorch, CacheLocationSource.ExplicitConfiguration)
            : Hub(environment.Variable("TORCH_HOME"), "torch");

        foreach (var (kind, path) in new[] { (GlobalCacheKind.HuggingFace, huggingFace), (GlobalCacheKind.PyTorch, torch) })
        {
            var result = await CacheLocator.LocateAsync(fileSystem, kind, path,
                CacheCleanupScope.ReportOnly, true, cancellationToken);
            if (CacheLocator.Report(result, path)) yield return result;
        }

        CachePath Hub(string? home, string name) => new(
            Path.Combine(home ?? Path.Combine(defaultCache, name), "hub"),
            home is not null || xdg is not null ? CacheLocationSource.Environment : CacheLocationSource.PlatformDefault);
    }
}
