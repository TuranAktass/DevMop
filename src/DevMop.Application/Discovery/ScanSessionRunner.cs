using System.Collections.Immutable;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public enum ScanPhase { Projects, Storage, Providers, Finished }

public sealed record ScanProgress(ScanPhase Phase, long EntriesVisited, int Projects, int Proposals, int Warnings,
    DiscoveryWarning? LatestWarning);

public sealed record ScanRunResult(ScanStatus Status, DiscoveryResult Discovery, StorageAggregation? Storage,
    ImmutableArray<ArtifactProposal> Proposals, ImmutableArray<DiscoveryWarning> Warnings);

/// <summary>Runs the shared read-only scan and retains observations when the caller cancels.</summary>
public sealed class ScanSessionRunner(IReadOnlyFileSystem fileSystem)
{
    private readonly IReadOnlyFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public Task<ScanRunResult> RunAsync(ScanScope scope, ProviderRegistry registry,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => RunCoreAsync(scope, registry, progress, cancellationToken));

    private async Task<ScanRunResult> RunCoreAsync(ScanScope scope, ProviderRegistry registry,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(registry);
        var walker = new SafeDirectoryWalker(_fileSystem);
        var warnings = new HashSet<DiscoveryWarning>();
        var warningList = ImmutableArray.CreateBuilder<DiscoveryWarning>();
        var proposals = ImmutableArray.CreateBuilder<ArtifactProposal>();
        long entriesVisited = 0;
        int projectCount = 0;
        var phase = ScanPhase.Projects;
        StorageAggregation? storage = null;

        void Report(DiscoveryWarning? warning = null) =>
            progress?.Report(new ScanProgress(phase, entriesVisited, projectCount, proposals.Count, warningList.Count, warning));

        void Warn(DiscoveryWarning warning)
        {
            if (!warnings.Add(warning)) return;
            warningList.Add(warning);
            Report(warning);
        }

        Report();
        var discovery = await new ProjectDiscovery(walker).DiscoverPartialAsync(scope, observation =>
        {
            entriesVisited = observation.EntriesVisited;
            if (observation.Warning is { } warning) Warn(warning);
            else Report();
        }, cancellationToken);
        projectCount = discovery.Projects.Length;

        if (!cancellationToken.IsCancellationRequested)
        {
            phase = ScanPhase.Storage;
            Report();
            var result = await StorageAggregator.AggregateAsync(ObserveStorageAsync());
            if (result.IsSuccess)
            {
                storage = result.Value!;
                foreach (var warning in storage.Warnings) Warn(warning);
            }
            else
            {
                Warn(new DiscoveryWarning(scope.Roots.FirstOrDefault()?.Path ?? string.Empty, result.Error!.Code));
            }
        }

        try
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                phase = ScanPhase.Providers;
                Report();
                var providers = registry.Providers;
                foreach (var project in discovery.Projects)
                {
                    var descriptor = new ProjectDescriptor(project.Id, project.Path);
                    foreach (var provider in providers)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await foreach (var result in provider.DiscoverArtifactsAsync(descriptor, _fileSystem, cancellationToken)
                            .WithCancellation(cancellationToken))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!result.IsSuccess)
                            {
                                Warn(new DiscoveryWarning(project.Path, result.Error!.Code));
                                continue;
                            }
                            proposals.Add(result.Value!);
                            Report();
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller receives all proposals and warnings emitted before cancellation.
        }

        var status = cancellationToken.IsCancellationRequested ? ScanStatus.Cancelled :
            warningList.Count > 0 ? ScanStatus.Partial : ScanStatus.Completed;
        phase = ScanPhase.Finished;
        Report();
        return new ScanRunResult(status, discovery, storage, proposals.ToImmutable(), warningList.ToImmutable());

        async IAsyncEnumerable<WalkRecord> ObserveStorageAsync()
        {
            foreach (var root in scope.Roots)
            {
                if (cancellationToken.IsCancellationRequested) yield break;
                await using var records = walker.WalkAsync(root.Path,
                    isExcluded: path => scope.IsExcluded(path) ||
                        Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase),
                    cancellationToken: cancellationToken).GetAsyncEnumerator();

                while (!cancellationToken.IsCancellationRequested)
                {
                    bool hasRecord;
                    try
                    {
                        hasRecord = await records.MoveNextAsync();
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        hasRecord = false;
                    }
                    if (!hasRecord) break;
                    var record = records.Current;
                    if (record.ErrorCode is { } code) Warn(new DiscoveryWarning(record.Path, code));
                    else if (++entriesVisited % 128 == 0) Report();
                    yield return record;
                }
            }
        }
    }
}
