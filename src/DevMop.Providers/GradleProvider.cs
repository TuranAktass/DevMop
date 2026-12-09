using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

public sealed class GradleProvider(ScanScope scope) : IEcosystemProvider
{
    private static readonly ImmutableArray<string> Markers =
        ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"];
    private static readonly ImmutableArray<JvmOutputRule> Outputs =
    [
        new("build", ArtifactKind.BuildOutput, "build/tmp/compileJava/previous-compilation-data.bin",
            "build/reports/problems/problems-report.html"),
        new(".gradle", ArtifactKind.ToolCache, ".gradle/buildOutputCleanup/cache.properties")
    ];
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "gradle";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var opened = await resolver.OpenProjectAsync(project, cancellationToken);
        if (!opened.IsSuccess) return Outcome<DetectionResult>.Failure(opened.Error!.Code);
        foreach (var name in Markers)
        {
            var marker = await resolver.ResolveAsync(project, name, FileSystemEntryKind.File, cancellationToken);
            if (marker.IsSuccess)
                return Outcome<DetectionResult>.Success(new DetectionResult(true,
                    new DetectionEvidence(marker.Value!.Path, "Gradle build or settings file")));
            if (marker.Error!.Code != ApplicationErrorCode.MissingPath)
                return Outcome<DetectionResult>.Failure(marker.Error.Code);
        }
        return Outcome<DetectionResult>.Success(new DetectionResult(false, null));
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
        foreach (var output in Outputs)
        {
            var result = await JvmOutputRules.ResolveAsync(project, resolver, output, cancellationToken);
            if (result.IsSuccess || result.Error!.Code != ApplicationErrorCode.MissingPath)
                yield return result;
        }
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);
        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Rebuild the module with the project's Gradle version and JDK."));
    }
}
