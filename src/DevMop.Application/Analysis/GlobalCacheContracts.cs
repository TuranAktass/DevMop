using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Analysis;

public enum GlobalCacheKind
{
    NuGetPackages, NuGetHttp, NuGetTemporary, Pip, Npm, Pnpm, Maven, Gradle, Pub, HuggingFace, PyTorch
}

public enum CacheLocationSource { ExplicitConfiguration, Environment, Tool, PlatformDefault }
public enum CacheCleanupScope { ReportOnly, SelectedChildren }

public sealed record GlobalCacheLocation(GlobalCacheKind Kind, string Path, CacheLocationSource Source,
    CacheCleanupScope CleanupScope, bool MayShareFiles);

public sealed record GlobalCacheAnalysis(GlobalCacheLocation Location, StorageAggregation Storage);

public interface IGlobalCacheProvider
{
    string Id { get; }
    IAsyncEnumerable<Outcome<GlobalCacheLocation>> DiscoverAsync(GlobalCacheEnvironment environment,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken);
}

/// <summary>Supplies only the path settings required by cache discovery.</summary>
public sealed record GlobalCacheEnvironment(
    string UserDirectory, string LocalDataDirectory, string TemporaryDirectory,
    IReadOnlyDictionary<string, string> Overrides, IReadOnlyDictionary<string, string> Variables)
{
    public string? Override(string name) => Overrides.GetValueOrDefault(name);
    public string? Variable(string name) => Variables.GetValueOrDefault(name);
}

/// <summary>Analyzes observed cache locations and creates proposals only for explicitly reviewed scopes.</summary>
public sealed class GlobalCacheAnalyzer(IReadOnlyFileSystem fileSystem)
{
    public async ValueTask<Outcome<GlobalCacheAnalysis>> AnalyzeAsync(GlobalCacheLocation location,
        CancellationToken cancellationToken = default)
    {
        var scope = await OpenAsync(location, cancellationToken);
        if (!scope.IsSuccess) return Outcome<GlobalCacheAnalysis>.Failure(scope.Error!.Code);
        var root = scope.Value!.Roots.Single().Path;
        var walker = new SafeDirectoryWalker(fileSystem);
        var storage = await StorageAggregator.AggregateAsync(walker.WalkAsync(root,
            isExcluded: path => Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase),
            cancellationToken: cancellationToken), cancellationToken);
        return storage.IsSuccess
            ? Outcome<GlobalCacheAnalysis>.Success(new GlobalCacheAnalysis(location with { Path = root }, storage.Value!))
            : Outcome<GlobalCacheAnalysis>.Failure(storage.Error!.Code);
    }

    public async ValueTask<Outcome<ArtifactProposal>> ProposeAsync(GlobalCacheLocation location, string reviewedRoot,
        string childPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(location);
        cancellationToken.ThrowIfCancellationRequested();
        if (location.CleanupScope != CacheCleanupScope.SelectedChildren || location.MayShareFiles ||
            !CleanupPathBoundary.TryCanonicalize(location.Path, out var cacheRoot) ||
            !CleanupPathBoundary.TryCanonicalize(reviewedRoot, out var approved) ||
            !string.Equals(cacheRoot, approved, StringComparison.OrdinalIgnoreCase))
            return Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.SafetyBlocked);

        var boundary = CleanupPathBoundary.Create([cacheRoot], cancellationToken);
        if (!boundary.IsSuccess) return Outcome<ArtifactProposal>.Failure(boundary.Error!.Code);
        var scoped = boundary.Value!.Validate(childPath, cancellationToken);
        if (!scoped.IsSuccess) return Outcome<ArtifactProposal>.Failure(scoped.Error!.Code);
        var scope = await OpenAsync(location, cancellationToken);
        if (!scope.IsSuccess) return Outcome<ArtifactProposal>.Failure(scope.Error!.Code);
        // Physical identity and the central safety assessment are required before the proposal can become a plan.
        var canonical = scoped.Value!.Path;
        var parent = Path.GetDirectoryName(canonical)!;
        var error = await ScanRootResolver.ValidateDirectoryPathAsync(fileSystem, parent, cancellationToken);
        if (error is { } code) return Outcome<ArtifactProposal>.Failure(code);
        var read = await fileSystem.GetEntryAsync(canonical, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!read.IsSuccess) return Outcome<ArtifactProposal>.Failure(read.Error!.Code);
        var entry = read.Value!;
        if (entry.IsReparsePoint || entry.Fingerprint is not { } fingerprint || !Enum.IsDefined(entry.Kind) ||
            !string.Equals(entry.Path, canonical, StringComparison.OrdinalIgnoreCase))
            return Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.SafetyBlocked);

        return Outcome<ArtifactProposal>.Success(new ArtifactProposal(Guid.Empty, canonical, ArtifactKind.ToolCache,
            Recoverability.Regenerable, entry.Size, null, RiskLevel.Medium,
            new DetectionEvidence(cacheRoot, "Reviewed global cache scope"), fingerprint));
    }

    private ValueTask<Outcome<ScanScope>> OpenAsync(GlobalCacheLocation location, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(location);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ProjectPathResolver.TryNormalizeProjectPath(location.Path, out var path) ||
            Path.GetPathRoot(path) == path)
            return ValueTask.FromResult(Outcome<ScanScope>.Failure(ApplicationErrorCode.InvalidInput));
        return new ScanRootResolver(fileSystem).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), path, DateTimeOffset.UtcNow)], ImmutableArray<ExclusionRule>.Empty, cancellationToken);
    }
}
