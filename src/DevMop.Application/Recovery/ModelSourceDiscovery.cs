using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public sealed record ModelSourceReference(string RelativeDestination, Uri Repository, string Revision, string RemoteFileName);

public sealed record DetectedModelSource(ModelSourceReference Reference, DetectionEvidence Evidence);

public sealed record RemoteModelEvidence(Uri Repository, string Revision, string RemoteFileName, long? SizeBytes, string? Sha256);

public interface IModelRepositoryClient
{
    ValueTask<Outcome<RemoteModelEvidence>> ResolveAsync(ModelSourceReference source, CancellationToken cancellationToken);
    ValueTask<Outcome<Stream>> OpenDownloadAsync(ModelSourceReference source, CancellationToken cancellationToken);
}

public sealed class ModelSourceDiscovery
{
    public const string ConfigurationFile = ".devmop-model-sources.json";
    private const int MaximumSourceBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 8,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static Outcome<DetectedModelSource> Manual(string destination, string repository, string revision, string remoteFile)
    {
        var result = Normalize(destination, repository, revision, remoteFile);
        return result.IsSuccess
            ? Outcome<DetectedModelSource>.Success(new(result.Value!, new DetectionEvidence("manual", "User supplied source reference")))
            : Outcome<DetectedModelSource>.Failure(result.Error!.Code);
    }

    public async ValueTask<Outcome<ImmutableArray<DetectedModelSource>>> DiscoverAsync(ProjectDescriptor project,
        ScanScope scope, IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = await new ProjectPathResolver(scope, fileSystem)
            .ResolveAsync(project, ConfigurationFile, FileSystemEntryKind.File, cancellationToken);
        if (!path.IsSuccess)
            return path.Error!.Code == ApplicationErrorCode.MissingPath
                ? Outcome<ImmutableArray<DetectedModelSource>>.Success([])
                : Outcome<ImmutableArray<DetectedModelSource>>.Failure(path.Error.Code);
        var config = await fileSystem.ReadTextAsync(path.Value!.Path, MaximumSourceBytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!config.IsSuccess) return Outcome<ImmutableArray<DetectedModelSource>>.Failure(config.Error!.Code);
        try
        {
            var parsed = JsonSerializer.Deserialize<Configuration>(config.Value!.TrimStart('\uFEFF'), Options);
            if (parsed is null || parsed.Models.IsDefault || parsed.Models.Length > 256)
                return Outcome<ImmutableArray<DetectedModelSource>>.Failure(ApplicationErrorCode.InvalidInput);
            var sources = ImmutableArray.CreateBuilder<DetectedModelSource>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in parsed.Models)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is null) return Outcome<ImmutableArray<DetectedModelSource>>.Failure(ApplicationErrorCode.InvalidInput);
                var source = Normalize(item.RelativeDestination, item.Repository, item.Revision, item.RemoteFileName);
                if (!source.IsSuccess) return Outcome<ImmutableArray<DetectedModelSource>>.Failure(source.Error!.Code);
                if (!paths.Add(source.Value!.RelativeDestination))
                    return Outcome<ImmutableArray<DetectedModelSource>>.Failure(ApplicationErrorCode.Conflict);
                sources.Add(new DetectedModelSource(source.Value, new DetectionEvidence(path.Value.Path,
                    "Project model source configuration")));
            }
            return Outcome<ImmutableArray<DetectedModelSource>>.Success(sources.ToImmutable());
        }
        catch (JsonException)
        {
            return Outcome<ImmutableArray<DetectedModelSource>>.Failure(ApplicationErrorCode.InvalidInput);
        }
    }

    public static Outcome<ModelSourceReference> Validate(ModelSourceReference source) =>
        Normalize(source.RelativeDestination, source.Repository?.OriginalString, source.Revision, source.RemoteFileName);

    private static Outcome<ModelSourceReference> Normalize(string? destination, string? repository, string? revision,
        string? remoteFile)
    {
        if (string.IsNullOrWhiteSpace(repository) || !RecoveryPath.TryRelative(destination, out var relative) ||
            !RecoveryPath.TryRelative(remoteFile, out var name) || !RecoveryPath.IsRevision(revision))
            return Outcome<ModelSourceReference>.Failure(ApplicationErrorCode.InvalidInput);

        var url = repository.Contains("://", StringComparison.Ordinal) ? repository : "https://huggingface.co/" + repository;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !RecoveryPath.IsRepository(uri))
            return Outcome<ModelSourceReference>.Failure(ApplicationErrorCode.InvalidInput);
        return Outcome<ModelSourceReference>.Success(new ModelSourceReference(relative,
            new Uri($"https://huggingface.co{uri.AbsolutePath}"), revision!, name));
    }

    private sealed record Configuration([property: JsonRequired] ImmutableArray<SourceEntry> Models);
    private sealed record SourceEntry([property: JsonRequired] string RelativeDestination,
        [property: JsonRequired] string Repository, [property: JsonRequired] string Revision,
        [property: JsonRequired] string RemoteFileName);
}
