using System.Collections.Immutable;
using DevMop.Application.Contracts;

namespace DevMop.Application.Analysis;

public sealed record CacheDiscoveryWarning(string ProviderId, ApplicationErrorCode Code);
public sealed record CacheDiscoveryResult(ImmutableArray<GlobalCacheLocation> Locations,
    ImmutableArray<CacheDiscoveryWarning> Warnings);

public sealed class GlobalCacheDiscovery(IReadOnlyFileSystem fileSystem)
{
    public async ValueTask<CacheDiscoveryResult> DiscoverAsync(IEnumerable<IGlobalCacheProvider> providers,
        GlobalCacheEnvironment environment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(environment);
        cancellationToken.ThrowIfCancellationRequested();
        var locations = new Dictionary<string, GlobalCacheLocation>(StringComparer.OrdinalIgnoreCase);
        var warnings = ImmutableArray.CreateBuilder<CacheDiscoveryWarning>();
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await foreach (var result in provider.DiscoverAsync(environment, fileSystem, cancellationToken)
                .WithCancellation(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!result.IsSuccess)
                {
                    warnings.Add(new CacheDiscoveryWarning(provider.Id, result.Error!.Code));
                    continue;
                }
                var location = result.Value!;
                if (!locations.TryAdd(location.Path, location))
                {
                    var previous = locations[location.Path];
                    locations[location.Path] = previous with { CleanupScope = CacheCleanupScope.ReportOnly, MayShareFiles = true };
                }
            }
        }
        return new CacheDiscoveryResult(locations.Values.OrderBy(location => location.Kind)
            .ThenBy(location => location.Path, StringComparer.OrdinalIgnoreCase).ToImmutableArray(), warnings.ToImmutable());
    }
}
