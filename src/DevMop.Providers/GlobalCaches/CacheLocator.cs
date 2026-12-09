using DevMop.Application.Analysis;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Providers.GlobalCaches;

internal readonly record struct CachePath(string Path, CacheLocationSource Source);

internal static class CacheLocator
{
    public static CachePath? Configured(GlobalCacheEnvironment settings, string key, string variable)
    {
        if (settings.Override(key) is { } configured) return new CachePath(configured, CacheLocationSource.ExplicitConfiguration);
        if (settings.Variable(variable) is { } environment) return new CachePath(environment, CacheLocationSource.Environment);
        return null;
    }

    public static async ValueTask<CachePath?> ProbeAsync(IToolProbeRunner? runner, ToolProbe probe,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (runner is null) return null;
        var output = await runner.RunAsync(probe, cancellationToken);
        if (!output.IsSuccess) return null;
        var path = output.Value!.Text.Trim();
        return path.IndexOfAny(['\r', '\n']) < 0 && Path.IsPathFullyQualified(path)
            ? new CachePath(path, CacheLocationSource.Tool) : null;
    }

    public static CachePath Default(string path) => new(path, CacheLocationSource.PlatformDefault);

    public static async ValueTask<Outcome<GlobalCacheLocation>> LocateAsync(IReadOnlyFileSystem fileSystem,
        GlobalCacheKind kind, CachePath source, CacheCleanupScope cleanupScope, bool sharesFiles,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(source.Path) || !Path.IsPathFullyQualified(source.Path))
            return Outcome<GlobalCacheLocation>.Failure(ApplicationErrorCode.InvalidInput);
        if (!CleanupPathBoundary.Create([source.Path], cancellationToken).IsSuccess)
            return Outcome<GlobalCacheLocation>.Failure(ApplicationErrorCode.SafetyBlocked);
        var scope = await new ScanRootResolver(fileSystem).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), source.Path, DateTimeOffset.UtcNow)], [], cancellationToken);
        if (!scope.IsSuccess) return Outcome<GlobalCacheLocation>.Failure(scope.Error!.Code);
        var path = scope.Value!.Roots.Single().Path;
        if (cleanupScope == CacheCleanupScope.SelectedChildren)
        {
            foreach (var protectedName in new[] { "settings.xml", "settings-security.xml", "gradle.properties", "wrapper",
                "pub-credentials.json", ".npmrc", "pip.ini", "NuGet.Config", ".git" })
            {
                var marker = await fileSystem.GetEntryAsync(Path.Combine(path, protectedName), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (marker.IsSuccess || marker.Error!.Code != ApplicationErrorCode.MissingPath)
                {
                    cleanupScope = CacheCleanupScope.ReportOnly;
                    break;
                }
            }
        }
        return Outcome<GlobalCacheLocation>.Success(new GlobalCacheLocation(kind, path,
            source.Source, cleanupScope, sharesFiles));
    }

    public static bool Report(Outcome<GlobalCacheLocation> result, CachePath path) =>
        result.IsSuccess || result.Error!.Code != ApplicationErrorCode.MissingPath ||
        path.Source != CacheLocationSource.PlatformDefault;
}
