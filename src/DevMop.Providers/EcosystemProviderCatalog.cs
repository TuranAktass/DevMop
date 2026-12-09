using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Providers;

public static class EcosystemProviderCatalog
{
    public static Outcome<ProviderRegistry> Create(ScanScope scope, CancellationToken cancellationToken = default) =>
        ProviderRegistry.Create(
            [new DotNetProvider(scope), new PythonProvider(scope), new NodeProvider(scope), new NextProvider(scope),
                new FlutterProvider(scope), new MavenProvider(scope), new GradleProvider(scope)],
            [], cancellationToken);
}
