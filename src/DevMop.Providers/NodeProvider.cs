using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

public sealed class NodeProvider(ScanScope scope) : IEcosystemProvider
{
    private static readonly ImmutableArray<string> Lockfiles =
        ["npm-shrinkwrap.json", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "bun.lock", "bun.lockb"];
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "node";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var result = await NodeProjectReader.ReadAsync(project, resolver, fileSystem, cancellationToken);
        if (!result.IsSuccess) return Outcome<DetectionResult>.Failure(result.Error!.Code);
        if (result.Value!.ManifestPath is not { } manifestPath)
            return Outcome<DetectionResult>.Success(new DetectionResult(false, null));

        foreach (var name in Lockfiles)
        {
            var lockfile = await resolver.ResolveAsync(project, name, FileSystemEntryKind.File, cancellationToken);
            if (lockfile.IsSuccess)
                return Match(lockfile.Value!.Path, "Node package manifest and project lockfile");
            if (lockfile.Error!.Code != ApplicationErrorCode.MissingPath)
                return Outcome<DetectionResult>.Failure(lockfile.Error.Code);
        }
        return Match(manifestPath, "Node package manifest");
    }

    public async IAsyncEnumerable<Outcome<ArtifactProposal>> DiscoverArtifactsAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess)
        {
            yield return Outcome<ArtifactProposal>.Failure(detection.Error!.Code);
            yield break;
        }
        if (!detection.Value!.IsMatch) yield break;

        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var modules = await resolver.ResolveAsync(project, "node_modules", FileSystemEntryKind.Directory, cancellationToken);
        if (!modules.IsSuccess)
        {
            if (modules.Error!.Code != ApplicationErrorCode.MissingPath)
                yield return Outcome<ArtifactProposal>.Failure(modules.Error.Code);
            yield break;
        }

        var entry = modules.Value!;
        yield return entry.Fingerprint is { } fingerprint
            ? Outcome<ArtifactProposal>.Success(new ArtifactProposal(project.Id, entry.Path,
                ArtifactKind.DependencyCache, Recoverability.Unknown, entry.Size, null, RiskLevel.Medium,
                detection.Value.Evidence!, fingerprint))
            : Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.Unavailable);
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);
        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Reinstall dependencies using the project's package manager and lockfile when available."));
    }

    private static Outcome<DetectionResult> Match(string path, string description) =>
        Outcome<DetectionResult>.Success(new DetectionResult(true, new DetectionEvidence(path, description)));
}
