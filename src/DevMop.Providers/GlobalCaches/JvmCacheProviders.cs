using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers.GlobalCaches;

public sealed class MavenCacheProvider : IGlobalCacheProvider
{
    private const int MaximumSettingsBytes = 64 * 1024;
    public string Id => "maven";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mavenUserHome = environment.Variable("MAVEN_USER_HOME");
        var home = mavenUserHome ?? Path.Combine(environment.UserDirectory, ".m2");
        var configured = CacheLocator.Configured(environment, "maven.repository", "MAVEN_REPO_LOCAL");
        if (configured is null)
        {
            var settings = await ReadLocalRepositoryAsync(environment, fileSystem, home, cancellationToken);
            if (!settings.IsSuccess)
            {
                yield return Outcome<GlobalCacheLocation>.Failure(settings.Error!.Code);
                yield break;
            }
            if (settings.Value!.Length > 0)
                configured = new CachePath(settings.Value, CacheLocationSource.ExplicitConfiguration);
        }
        var path = configured ?? new CachePath(Path.Combine(home, "repository"),
            mavenUserHome is null ? CacheLocationSource.PlatformDefault : CacheLocationSource.Environment);
        var result = await CacheLocator.LocateAsync(fileSystem, GlobalCacheKind.Maven, path,
            CacheCleanupScope.SelectedChildren, false, cancellationToken);
        if (CacheLocator.Report(result, path)) yield return result;
    }

    private static async ValueTask<Outcome<string>> ReadLocalRepositoryAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, string home, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(home)) return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
        var root = await new ScanRootResolver(fileSystem).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), home, DateTimeOffset.UtcNow)], [], cancellationToken);
        if (!root.IsSuccess)
            return root.Error!.Code == ApplicationErrorCode.MissingPath ? Outcome<string>.Success(string.Empty)
                : Outcome<string>.Failure(root.Error.Code);
        var scope = root.Value!;
        var project = new ProjectDescriptor(Guid.NewGuid(), scope.Roots[0].Path);
        var settings = await new ProjectPathResolver(scope, fileSystem)
            .ResolveAsync(project, "settings.xml", FileSystemEntryKind.File, cancellationToken);
        if (!settings.IsSuccess)
            return settings.Error!.Code == ApplicationErrorCode.MissingPath ? Outcome<string>.Success(string.Empty)
                : Outcome<string>.Failure(settings.Error.Code);
        var text = await fileSystem.ReadTextAsync(settings.Value!.Path, MaximumSettingsBytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!text.IsSuccess) return Outcome<string>.Failure(text.Error!.Code);
        try
        {
            using var source = new StringReader(text.Value!.TrimStart('\uFEFF'));
            using var xml = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumSettingsBytes
            });
            var document = XDocument.Load(xml);
            cancellationToken.ThrowIfCancellationRequested();
            if (document.Root is not { Name.LocalName: "settings" } element)
                return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
            var values = element.Elements(element.Name.Namespace + "localRepository").Take(2).ToArray();
            if (values.Length > 1) return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
            return Outcome<string>.Success(values.Length == 0 ? string.Empty : values[0].Value.Trim()
                .Replace("${user.home}", environment.UserDirectory, StringComparison.Ordinal));
        }
        catch (XmlException)
        {
            return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
        }
    }
}

public sealed class GradleCacheProvider : IGlobalCacheProvider
{
    public string Id => "gradle";

    public async IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var home = environment.Variable("GRADLE_USER_HOME");
        var path = environment.Override("gradle.cache") is { } custom
            ? new CachePath(custom, CacheLocationSource.ExplicitConfiguration)
            : home is not null ? new CachePath(Path.Combine(home, "caches"), CacheLocationSource.Environment)
            : CacheLocator.Default(Path.Combine(environment.UserDirectory, ".gradle", "caches"));
        var result = await CacheLocator.LocateAsync(fileSystem, GlobalCacheKind.Gradle, path,
            CacheCleanupScope.SelectedChildren, false, cancellationToken);
        if (CacheLocator.Report(result, path)) yield return result;
    }
}
