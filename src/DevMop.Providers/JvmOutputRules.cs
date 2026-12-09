using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

internal sealed record JvmOutputRule(string Directory, ArtifactKind Kind, params string[] Markers);

internal static class JvmOutputRules
{
    public static async ValueTask<Outcome<ArtifactProposal>> ResolveAsync(ProjectDescriptor project,
        ProjectPathResolver resolver, JvmOutputRule rule, CancellationToken cancellationToken)
    {
        var directory = await resolver.ResolveAsync(project, rule.Directory, FileSystemEntryKind.Directory, cancellationToken);
        if (!directory.IsSuccess) return Outcome<ArtifactProposal>.Failure(directory.Error!.Code);
        var entry = directory.Value!;
        if (entry.Fingerprint is not { } fingerprint)
            return Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.Unavailable);

        foreach (var path in rule.Markers)
        {
            var marker = await resolver.ResolveAsync(project, path, FileSystemEntryKind.File, cancellationToken);
            if (marker.IsSuccess)
                return Outcome<ArtifactProposal>.Success(new ArtifactProposal(project.Id, entry.Path, rule.Kind,
                    Recoverability.Regenerable, entry.Size, null, RiskLevel.Medium,
                    new DetectionEvidence(marker.Value!.Path, "Build tool output marker"), fingerprint));
            if (marker.Error!.Code != ApplicationErrorCode.MissingPath)
                return Outcome<ArtifactProposal>.Failure(marker.Error.Code);
        }
        return Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.MissingPath);
    }
}
