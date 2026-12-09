using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

public sealed class NextProvider(ScanScope scope) : IEcosystemProvider
{
    private static readonly ImmutableArray<OutputRule> Outputs =
    [
        new(".next", ".next/build-manifest.json", ".next/static"),
        new("out", "out/404.html", "out/_next/static")
    ];
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "next";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var result = await NodeProjectReader.ReadAsync(project, resolver, fileSystem, cancellationToken);
        if (!result.IsSuccess) return Outcome<DetectionResult>.Failure(result.Error!.Code);

        return Outcome<DetectionResult>.Success(result.Value!.UsesNext
            ? new DetectionResult(true, new DetectionEvidence(result.Value.ManifestPath!, "Declared Next.js dependency"))
            : new DetectionResult(false, null));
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
        foreach (var rule in Outputs)
        {
            var proposal = await ResolveOutputAsync(project, resolver, rule, cancellationToken);
            if (proposal.IsSuccess || proposal.Error!.Code != ApplicationErrorCode.MissingPath)
                yield return proposal;
        }
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);
        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Regenerate the Next.js output with the project's build procedure."));
    }

    private static async ValueTask<Outcome<ArtifactProposal>> ResolveOutputAsync(ProjectDescriptor project,
        ProjectPathResolver resolver, OutputRule rule, CancellationToken cancellationToken)
    {
        var output = await resolver.ResolveAsync(project, rule.Directory, FileSystemEntryKind.Directory, cancellationToken);
        if (!output.IsSuccess) return Outcome<ArtifactProposal>.Failure(output.Error!.Code);
        var marker = await resolver.ResolveAsync(project, rule.Marker, FileSystemEntryKind.File, cancellationToken);
        if (!marker.IsSuccess) return Outcome<ArtifactProposal>.Failure(marker.Error!.Code);
        var assets = await resolver.ResolveAsync(project, rule.Assets, FileSystemEntryKind.Directory, cancellationToken);
        if (!assets.IsSuccess) return Outcome<ArtifactProposal>.Failure(assets.Error!.Code);

        var entry = output.Value!;
        return entry.Fingerprint is { } fingerprint
            ? Outcome<ArtifactProposal>.Success(new ArtifactProposal(project.Id, entry.Path, ArtifactKind.BuildOutput,
                Recoverability.Regenerable, entry.Size, null, RiskLevel.Medium,
                new DetectionEvidence(marker.Value!.Path, "Next.js output marker and static assets"), fingerprint))
            : Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.Unavailable);
    }

    private sealed record OutputRule(string Directory, string Marker, string Assets);
}
