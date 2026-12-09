using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

/// <summary>Detects .NET project files and proposes conventional outputs in the project directory.</summary>
public sealed class DotNetProvider(ScanScope scope) : IEcosystemProvider
{
    private static readonly ImmutableArray<string> OutputDirectories = ["bin", "obj", "TestResults"];
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "dotnet";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var opened = await new ProjectPathResolver(_scope, fileSystem).OpenProjectAsync(project, cancellationToken);
        if (!opened.IsSuccess) return Outcome<DetectionResult>.Failure(opened.Error!.Code);
        var projectPath = opened.Value!;
        ApplicationErrorCode? firstError = null;

        await foreach (var result in fileSystem.EnumerateChildrenAsync(projectPath, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.IsSuccess)
            {
                firstError ??= result.Error!.Code;
                continue;
            }

            var entry = result.Value!;
            var extension = Path.GetExtension(entry.Path);
            if (!extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".fsproj", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".vbproj", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.Equals(Path.GetDirectoryName(entry.Path), projectPath, StringComparison.OrdinalIgnoreCase) ||
                entry.IsReparsePoint)
            {
                firstError ??= ApplicationErrorCode.SafetyBlocked;
                continue;
            }
            if (entry.Kind != FileSystemEntryKind.File || _scope.IsExcluded(entry.Path)) continue;

            return Outcome<DetectionResult>.Success(new DetectionResult(true,
                new DetectionEvidence(entry.Path, ".NET project file")));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return firstError is { } code
            ? Outcome<DetectionResult>.Failure(code)
            : Outcome<DetectionResult>.Success(new DetectionResult(false, null));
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
        foreach (var name in OutputDirectories)
        {
            var result = await resolver.ResolveAsync(project, name, FileSystemEntryKind.Directory, cancellationToken);
            if (!result.IsSuccess)
            {
                if (result.Error!.Code != ApplicationErrorCode.MissingPath)
                    yield return Outcome<ArtifactProposal>.Failure(result.Error.Code);
                continue;
            }

            var entry = result.Value!;
            if (entry.Fingerprint is null)
            {
                yield return Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.Unavailable);
                continue;
            }
            var recoverability = name == "TestResults" ? Recoverability.Unknown : Recoverability.Regenerable;
            yield return Outcome<ArtifactProposal>.Success(new ArtifactProposal(project.Id, entry.Path,
                ArtifactKind.BuildOutput, recoverability, entry.Size, null, RiskLevel.Medium,
                detection.Value.Evidence!, entry.Fingerprint));
        }
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);

        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Rebuild the project with its .NET SDK. New test runs can produce new results."));
    }
}
