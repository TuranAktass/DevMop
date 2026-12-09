using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

/// <summary>Recognizes Python project markers and proposes project-local caches and verified Windows environments.</summary>
public sealed class PythonProvider(ScanScope scope) : IEcosystemProvider
{
    private const int MaximumConfigurationBytes = 16 * 1024;
    private static readonly ImmutableArray<string> ProjectMarkers = ["pyproject.toml", "requirements.txt", "Pipfile"];
    private static readonly ImmutableArray<string> Environments = [".venv", "venv"];
    private static readonly ImmutableArray<string> Caches = ["__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache"];
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "python";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var opened = await resolver.OpenProjectAsync(project, cancellationToken);
        if (!opened.IsSuccess) return Outcome<DetectionResult>.Failure(opened.Error!.Code);

        ApplicationErrorCode? firstError = null;
        foreach (var name in ProjectMarkers)
        {
            var marker = await resolver.ResolveAsync(project, name, FileSystemEntryKind.File, cancellationToken);
            if (marker.IsSuccess)
                return Outcome<DetectionResult>.Success(new DetectionResult(true,
                    new DetectionEvidence(marker.Value!.Path, "Python project marker")));
            if (marker.Error!.Code != ApplicationErrorCode.MissingPath)
                firstError ??= marker.Error.Code;
        }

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
        foreach (var name in Environments)
        {
            var environment = await VerifyEnvironmentAsync(project, name, resolver, fileSystem, cancellationToken);
            if (environment.IsSuccess)
            {
                yield return Propose(project, environment.Value!, ArtifactKind.DependencyCache, Recoverability.Unknown,
                    new DetectionEvidence(Path.Combine(environment.Value!.Path, "pyvenv.cfg"), "Python virtual environment"));
            }
            else if (environment.Error!.Code != ApplicationErrorCode.MissingPath)
            {
                yield return Outcome<ArtifactProposal>.Failure(environment.Error.Code);
            }
        }

        foreach (var name in Caches)
        {
            var cache = await resolver.ResolveAsync(project, name, FileSystemEntryKind.Directory, cancellationToken);
            if (cache.IsSuccess)
                yield return Propose(project, cache.Value!, ArtifactKind.ToolCache, Recoverability.Regenerable,
                    detection.Value.Evidence!);
            else if (cache.Error!.Code != ApplicationErrorCode.MissingPath)
                yield return Outcome<ArtifactProposal>.Failure(cache.Error.Code);
        }
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);

        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Recreate the virtual environment with the project's Python version and reinstall dependencies from its manifests."));
    }

    private static async ValueTask<Outcome<FileSystemEntry>> VerifyEnvironmentAsync(ProjectDescriptor project, string name,
        ProjectPathResolver resolver, IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var environment = await resolver.ResolveAsync(project, name, FileSystemEntryKind.Directory, cancellationToken);
        if (!environment.IsSuccess) return environment;
        if (environment.Value!.Fingerprint is not { } originalIdentity)
            return Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.Unavailable);

        var config = await resolver.ResolveAsync(project, $"{name}/pyvenv.cfg", FileSystemEntryKind.File, cancellationToken);
        if (!config.IsSuccess) return config;
        var contents = await fileSystem.ReadTextAsync(config.Value!.Path, MaximumConfigurationBytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!contents.IsSuccess) return Outcome<FileSystemEntry>.Failure(contents.Error!.Code);
        if (!HasEnvironmentMetadata(contents.Value!))
            return Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput);

        var launcher = await resolver.ResolveAsync(project, $"{name}/Scripts/python.exe", FileSystemEntryKind.File,
            cancellationToken);
        if (!launcher.IsSuccess) return launcher;
        var packages = await resolver.ResolveAsync(project, $"{name}/Lib/site-packages", FileSystemEntryKind.Directory,
            cancellationToken);
        if (!packages.IsSuccess) return packages;

        var confirmed = await resolver.ResolveAsync(project, name, FileSystemEntryKind.Directory, cancellationToken);
        if (!confirmed.IsSuccess) return confirmed;
        return confirmed.Value!.Fingerprint == originalIdentity
            ? confirmed
            : Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.StaleState);
    }

    private static bool HasEnvironmentMetadata(string text)
    {
        string? home = null;
        bool? includesSystemPackages = null;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            int separator = line.IndexOf('=');
            if (separator < 0) continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (key.Equals("home", StringComparison.OrdinalIgnoreCase))
            {
                if (home is not null || !Path.IsPathFullyQualified(value) || value.Any(char.IsControl)) return false;
                home = value;
            }
            else if (key.Equals("include-system-site-packages", StringComparison.OrdinalIgnoreCase))
            {
                if (includesSystemPackages.HasValue || !bool.TryParse(value, out var includesPackages)) return false;
                includesSystemPackages = includesPackages;
            }
        }
        return home is not null && includesSystemPackages.HasValue;
    }

    private static Outcome<ArtifactProposal> Propose(ProjectDescriptor project, FileSystemEntry entry, ArtifactKind kind,
        Recoverability recoverability, DetectionEvidence evidence) =>
        entry.Fingerprint is { } fingerprint
            ? Outcome<ArtifactProposal>.Success(new ArtifactProposal(project.Id, entry.Path, kind, recoverability,
                entry.Size, null, RiskLevel.Medium, evidence, fingerprint))
            : Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.Unavailable);
}
