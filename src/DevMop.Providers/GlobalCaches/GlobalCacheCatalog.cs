using System.Collections.Immutable;
using DevMop.Application.Analysis;

namespace DevMop.Providers.GlobalCaches;

public static class GlobalCacheCatalog
{
    public static ImmutableArray<IGlobalCacheProvider> Create(IToolProbeRunner? probes = null) =>
        [new NuGetCacheProvider(probes), new PipCacheProvider(probes), new NpmCacheProvider(probes),
            new PnpmCacheProvider(probes), new MavenCacheProvider(), new GradleCacheProvider(), new PubCacheProvider(),
            new ModelCacheProvider()];
}
