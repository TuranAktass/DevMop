using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

/// <summary>Validates the portable, versioned recovery document before use or export.</summary>
public static class RecoveryManifestCodec
{
    public const int MaximumDocumentBytes = 1024 * 1024;
    private const int MaximumArtifacts = 1024;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 12,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static Outcome<byte[]> Encode(RecoveryManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var validated = Validate(manifest, cancellationToken);
        if (!validated.IsSuccess) return Outcome<byte[]>.Failure(validated.Error!.Code);
        var normalized = validated.Value!;
        var document = new Document(normalized.SchemaVersion, normalized.Id, normalized.ProjectId, normalized.CreatedUtc,
            normalized.Artifacts.Select(ArtifactDocument.From).ToImmutableArray());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, Options);
        cancellationToken.ThrowIfCancellationRequested();
        return bytes.Length <= MaximumDocumentBytes ? Outcome<byte[]>.Success(bytes)
            : Outcome<byte[]>.Failure(ApplicationErrorCode.Unavailable);
    }

    public static Outcome<RecoveryManifest> Decode(ReadOnlySpan<byte> json, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (json.IsEmpty || json.Length > MaximumDocumentBytes)
            return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(json, Options);
            if (document is null || document.Artifacts.IsDefaultOrEmpty || document.Artifacts.Length > MaximumArtifacts ||
                document.CreatedUtc == default)
                return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);
            if (document.SchemaVersion != RecoveryManifest.CurrentSchemaVersion)
                return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.Unsupported);
            if (document.Artifacts.Any(artifact => artifact is null))
                return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);
            return Validate(new RecoveryManifest(document.Id, document.ProjectId, document.CreatedUtc,
                document.Artifacts.Select(artifact => artifact.ToDomain())), cancellationToken);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or FormatException)
        {
            return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);
        }
    }

    public static Outcome<RecoveryManifest> Validate(RecoveryManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        cancellationToken.ThrowIfCancellationRequested();
        if (manifest.Artifacts.IsEmpty || manifest.Artifacts.Length > MaximumArtifacts || manifest.CreatedUtc == default)
            return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = ImmutableArray.CreateBuilder<RecoveryArtifact>();
        foreach (var artifact in manifest.Artifacts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!RecoveryPath.TryRelative(artifact.RelativeDestination, out var destination) ||
                ProtectedDescendantPolicy.IsProtectedRestorePath(destination) ||
                !RecoveryPath.TryRelative(artifact.RemoteFileName, out var remoteFile) ||
                !RecoveryPath.IsRepository(artifact.Repository) ||
                !RecoveryPath.IsCommit(artifact.ImmutableRevision) ||
                !Enum.IsDefined(artifact.VerificationStatus) || artifact.RecipeKind != RecoveryRecipeKind.DownloadVerifiedSource ||
                !names.Add(destination))
                return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.InvalidInput);

            foreach (var existing in names)
            {
                if (existing.StartsWith(destination + '/', StringComparison.OrdinalIgnoreCase) ||
                    destination.StartsWith(existing + '/', StringComparison.OrdinalIgnoreCase))
                    return Outcome<RecoveryManifest>.Failure(ApplicationErrorCode.Conflict);
            }
            normalized.Add(new RecoveryArtifact(destination, artifact.Repository, artifact.ImmutableRevision.ToLowerInvariant(),
                remoteFile, artifact.Sha256.ToLowerInvariant(), artifact.SizeBytes, artifact.VerificationStatus, artifact.RecipeKind));
        }
        return Outcome<RecoveryManifest>.Success(new RecoveryManifest(manifest.Id, manifest.ProjectId, manifest.CreatedUtc,
            normalized.OrderBy(value => value.RelativeDestination, StringComparer.Ordinal)));
    }

    private sealed record Document(
        [property: JsonRequired] int SchemaVersion, [property: JsonRequired] Guid Id,
        [property: JsonRequired] Guid ProjectId, [property: JsonRequired] DateTimeOffset CreatedUtc,
        [property: JsonRequired] ImmutableArray<ArtifactDocument> Artifacts);

    private sealed record ArtifactDocument(
        [property: JsonRequired] string RelativeDestination, [property: JsonRequired] Uri Repository,
        [property: JsonRequired] string ImmutableRevision, [property: JsonRequired] string RemoteFileName,
        [property: JsonRequired] string Sha256, [property: JsonRequired] long SizeBytes,
        [property: JsonRequired] RecoveryVerificationStatus VerificationStatus, [property: JsonRequired] RecoveryRecipeKind RecipeKind)
    {
        public static ArtifactDocument From(RecoveryArtifact artifact) => new(artifact.RelativeDestination, artifact.Repository,
            artifact.ImmutableRevision, artifact.RemoteFileName, artifact.Sha256, artifact.SizeBytes,
            artifact.VerificationStatus, artifact.RecipeKind);

        public RecoveryArtifact ToDomain() => new(RelativeDestination, Repository, ImmutableRevision, RemoteFileName,
            Sha256, SizeBytes, VerificationStatus, RecipeKind);
    }
}

public static class RecoveryPath
{
    public static bool TryRelative(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (path is not { Length: > 0 and <= 2048 } ||
            !ProjectPathResolver.TryNormalizeRelativePath(path, out var canonical) || HasTokenShape(canonical))
            return false;
        normalized = canonical.Replace('\\', '/');
        return true;
    }

    public static bool IsRepository(Uri repository)
    {
        if (!repository.IsAbsoluteUri || repository.Scheme != Uri.UriSchemeHttps || !repository.IsDefaultPort ||
            !repository.Host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) ||
            repository.UserInfo.Length != 0 || repository.Query.Length != 0 || repository.Fragment.Length != 0)
            return false;
        var path = repository.AbsolutePath;
        var segments = path.TrimStart('/').Split('/');
        return segments.Length == 2 && segments.All(IsRepositorySegment);
    }

    public static bool IsCommit(string? value) => value is { Length: 40 or 64 } && value.All(Uri.IsHexDigit);

    public static bool IsRevision(string? value) => value is { Length: > 0 and <= 160 } &&
        value.Split('/').All(IsRepositorySegment);

    private static bool IsRepositorySegment(string value) => value is { Length: > 0 and <= 96 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_') &&
        !value.EndsWith('.') && !HasTokenShape(value);

    private static bool HasTokenShape(string value)
    {
        foreach (var prefix in new[] { "hf_", "ghp_", "github_pat_", "sk-" })
        {
            var start = value.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (start < 0) continue;
            var after = value.AsSpan(start + prefix.Length);
            int letters = 0;
            while (letters < after.Length && (char.IsAsciiLetterOrDigit(after[letters]) || after[letters] is '-' or '_'))
                letters++;
            if (letters >= 16) return true;
        }
        return false;
    }
}
