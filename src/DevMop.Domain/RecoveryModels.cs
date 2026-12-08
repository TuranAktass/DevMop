using System.Collections.Immutable;

namespace DevMop.Domain;

public sealed record RecoveryArtifact
{
    public string RelativeDestination { get; }
    public Uri Repository { get; }
    public string ImmutableRevision { get; }
    public string RemoteFileName { get; }
    public string Sha256 { get; }
    public long SizeBytes { get; }
    public RecoveryVerificationStatus VerificationStatus { get; }
    public RecoveryRecipeKind RecipeKind { get; }

    public RecoveryArtifact(string relativeDestination, Uri repository, string immutableRevision,
        string remoteFileName, string sha256, long sizeBytes,
        RecoveryVerificationStatus verificationStatus, RecoveryRecipeKind recipeKind)
    {
        RelativeDestination = DomainGuard.Required(relativeDestination, nameof(relativeDestination));
        ArgumentNullException.ThrowIfNull(repository);
        if (!repository.IsAbsoluteUri || repository.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(repository.UserInfo) || !string.IsNullOrEmpty(repository.Query) ||
            !string.IsNullOrEmpty(repository.Fragment))
            throw new ArgumentException("Repository must be a credential-free HTTPS URL without query or fragment.", nameof(repository));
        Repository = repository;
        ImmutableRevision = DomainGuard.Required(immutableRevision, nameof(immutableRevision));
        RemoteFileName = DomainGuard.Required(remoteFileName, nameof(remoteFileName));
        Sha256 = DomainGuard.Required(sha256, nameof(sha256));
        if (Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit))
            throw new ArgumentException("SHA256 must contain 64 hexadecimal characters.", nameof(sha256));
        SizeBytes = DomainGuard.NonNegative(sizeBytes, nameof(sizeBytes));
        VerificationStatus = verificationStatus;
        RecipeKind = recipeKind;
    }
}

public sealed record RecoveryManifest
{
    public const int CurrentSchemaVersion = 1;

    public Guid Id { get; }
    public Guid ProjectId { get; }
    public DateTimeOffset CreatedUtc { get; }
    public ImmutableArray<RecoveryArtifact> Artifacts { get; }
    public int SchemaVersion => CurrentSchemaVersion;

    public RecoveryManifest(Guid id, Guid projectId, DateTimeOffset createdUtc, IEnumerable<RecoveryArtifact> artifacts)
    {
        Id = DomainGuard.Id(id, nameof(id));
        ProjectId = DomainGuard.Id(projectId, nameof(projectId));
        CreatedUtc = DomainGuard.Utc(createdUtc);
        ArgumentNullException.ThrowIfNull(artifacts);
        Artifacts = artifacts.ToImmutableArray();
        if (Artifacts.IsEmpty || Artifacts.Any(item => item is null))
            throw new ArgumentException("Manifest requires non-null artifacts.", nameof(artifacts));
    }
}
