using DevMop.Domain;

namespace DevMop.Application.Contracts;

public enum FileSystemEntryKind { File, Directory }

public sealed record FileSystemEntry(
    string Path,
    FileSystemEntryKind Kind,
    bool IsReparsePoint,
    StorageSize Size,
    FileFingerprint? Fingerprint);

// The central traversal service owns recursion. Providers receive only this read-only port.
public interface IReadOnlyFileSystem
{
    IAsyncEnumerable<Outcome<FileSystemEntry>> EnumerateChildrenAsync(string directoryPath,
        CancellationToken cancellationToken);

    ValueTask<Outcome<FileSystemEntry>> GetEntryAsync(string path, CancellationToken cancellationToken);

    ValueTask<Outcome<string>> ReadTextAsync(string path, int maxBytes, CancellationToken cancellationToken);
}

public sealed record ProjectDescriptor(Guid Id, string Path);

public sealed record DetectionResult(bool IsMatch, DetectionEvidence? Evidence);

public sealed record ArtifactProposal(
    Guid ProjectId,
    string Path,
    ArtifactKind Kind,
    Recoverability Recoverability,
    StorageSize Size,
    long? EstimatedReclaimableBytes,
    RiskLevel SuggestedRisk,
    DetectionEvidence Evidence,
    FileFingerprint Fingerprint);

public sealed record RestoreRecipeProposal(RecoveryRecipeKind Kind, bool IsBestEffort, string Description);

public interface IEcosystemProvider
{
    string Id { get; }

    ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken);

    IAsyncEnumerable<Outcome<ArtifactProposal>> DiscoverArtifactsAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken);

    ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken);
}
