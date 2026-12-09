using System.Collections.Immutable;
using System.Diagnostics;
using DevMop.Application.Contracts;
using DevMop.Domain;

namespace DevMop.Application.Discovery;

public enum ScanPhase { Projects, Storage, Providers, Finished }

public sealed record ScanProgress(ScanPhase Phase, long EntriesVisited, int Projects, int Proposals, int Warnings,
    DiscoveryWarning? LatestWarning);

public sealed record ScanRunResult(ScanStatus Status, DiscoveryResult Discovery, StorageAggregation? Storage,
    ImmutableArray<ArtifactProposal> Proposals, ImmutableArray<DiscoveryWarning> Warnings)
{
    public ImmutableArray<ScanIssue> Issues { get; init; } = [];
    public ScanMetrics? Metrics { get; init; }
    public ImmutableArray<ArtifactObservation> ArtifactStorage { get; init; } = [];
    public ImmutableArray<FolderSample> FolderSamples { get; init; } = [];
    public ImmutableArray<FolderSuggestion> Suggestions { get; init; } = [];
    public ImmutableArray<RelationshipSuggestion> RelationshipSuggestions { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<FolderSampleReference> SampleReferences { get; init; } = [];
    public string? SuggestionModelVersion { get; init; }
    public double FeatureExtractionMilliseconds { get; init; }
    public double InferenceMilliseconds { get; init; }
}

public sealed record ArtifactObservation(string Path, long ObservedLogicalBytes);

/// <summary>Runs the shared read-only scan and retains observations when the caller cancels.</summary>
public sealed class ScanSessionRunner(IReadOnlyFileSystem fileSystem)
{
    private readonly IReadOnlyFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public Task<ScanRunResult> RunAsync(ScanScope scope, ProviderRegistry registry,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        RunWithDiscoveryAsync(scope, registry, new DiscoveryOptions(), progress, cancellationToken);

    public Task<ScanRunResult> RunWithDiscoveryAsync(ScanScope scope, ProviderRegistry registry,
        DiscoveryOptions options, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => RunFolderScanAsync(scope, registry, options, progress, cancellationToken));

    public Task<ScanRunResult> RunLegacyAsync(ScanScope scope, ProviderRegistry registry,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => RunCoreAsync(scope, registry, progress, cancellationToken));

    private async Task<ScanRunResult> RunFolderScanAsync(ScanScope scope, ProviderRegistry registry,
        DiscoveryOptions options, IProgress<ScanProgress>? progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);
        var start = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetTotalAllocatedBytes();
        var lastReport = start;
        var measured = new MeasuredFileSystem(_fileSystem);
        var walker = new SafeDirectoryWalker(measured);
        var inventory = new FolderInventory();
        var counter = new StorageCounter();
        var issues = new HashSet<ScanIssue>();
        var warnings = new HashSet<DiscoveryWarning>();
        var proposals = ImmutableArray.CreateBuilder<ArtifactProposal>();
        var artifactStorage = ImmutableArray.CreateBuilder<ArtifactObservation>();
        var discovery = new DiscoveryResult([], [], [], []);
        var phase = ScanPhase.Projects;
        long files = 0, directories = 0, storageTicks = 0;
        double providerMilliseconds = 0;
        bool storageValid = false;
        bool incomplete = false;
        FolderIntelligenceResult? intelligence = null;
        ImmutableArray<RelationshipSuggestion> relationshipSuggestions = [];

        void Report(bool force = false, DiscoveryWarning? latest = null)
        {
            if (progress is null || !force && Stopwatch.GetElapsedTime(lastReport).TotalMilliseconds < 150) return;
            lastReport = Stopwatch.GetTimestamp();
            progress.Report(new(phase, files + directories, discovery.Projects.Length, proposals.Count, warnings.Count, latest));
        }

        void Issue(ScanIssue issue)
        {
            if (!issues.Add(issue)) return;
            if (issue.Kind is ScanIssueKind.ExpectedSkip or ScanIssueKind.UserExclusion or ScanIssueKind.MetadataInvalid) return;
            incomplete = true;
            if (issue.Code is { } code)
            {
                var warning = new DiscoveryWarning(issue.Path, code);
                if (warnings.Add(warning)) Report(warnings.Count == 1, warning);
            }
        }

        var grouping = new FolderDiscoveryEngine(measured, scope, inventory, options, Issue);
        Report(true);
        foreach (var issue in scope.RootIssues) Issue(issue);
        foreach (var excluded in scope.ExcludedPaths.Where(path => scope.Roots.Any(root => ScanScope.IsSameOrDescendant(path, root.Path))))
            Issue(new(excluded, null, ScanIssueKind.UserExclusion));

        try
        {
            foreach (var root in scope.Roots)
            {
                token.ThrowIfCancellationRequested();
                inventory.AddRoot(root);
                directories++;
                bool rootReadable = true;
                await foreach (var record in walker.WalkAsync(root.Path, isExcluded: scope.IsExcludedCanonical,
                    cancellationToken: token, shouldDescend: path => !FolderInventory.IsGitMetadata(path)))
                {
                    var storageStart = Stopwatch.GetTimestamp();
                    if (record.ErrorCode is { } error)
                    {
                        Issue(new(record.Path, error, record.IsReparseSkip ? ScanIssueKind.ProtectedEntry : IssueKind(error),
                            record.IsReparseSkip ? "Reparse target excluded from coverage" : null));
                        if (record.Path.Equals(root.Path, StringComparison.OrdinalIgnoreCase)) rootReadable = false;
                    }
                    if (record.Entry is { } entry)
                    {
                        storageValid = true;
                        inventory.Observe(root, entry);
                        if (FolderInventory.IsGitMetadata(entry.Path))
                        {
                            Issue(new(entry.Path, null, ScanIssueKind.ExpectedSkip, "Git administrative storage excluded"));
                            continue;
                        }
                        if (entry.Kind == FileSystemEntryKind.Directory) directories++;
                        else files++;
                    }
                    counter.Observe(record);
                    storageTicks += Stopwatch.GetTimestamp() - storageStart;
                    if ((files + directories) % 128 == 0) Report();
                }
                storageValid |= rootReadable;
            }

            phase = ScanPhase.Storage;
            Report(true);
            discovery = await grouping.DiscoverAsync(token);
            phase = ScanPhase.Providers;
            Report(true);
            var providerStart = Stopwatch.GetTimestamp();
            var proposalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var protectedFolders = new HashSet<FolderFacts>();
            foreach (var folder in discovery.FolderDecisions.Where(decision => decision.Classification is
                FolderClassification.ProjectRoot or FolderClassification.SourceComponent or FolderClassification.TestComponent or
                FolderClassification.ToolComponent or FolderClassification.LinkedWorkingCopy or FolderClassification.ProjectContainer))
                protectedFolders.UnionWith(FolderInventory.Ancestors(inventory.Folders[folder.Path]));

            var providers = registry.Providers;
            foreach (var probe in grouping.Probes)
            foreach (var provider in providers.Where(provider => MatchesProvider(provider.Id, probe.Technology)))
            {
                token.ThrowIfCancellationRequested();
                var descriptor = new ProjectDescriptor(probe.ProjectId, probe.Path);
                await foreach (var result in provider.DiscoverArtifactsAsync(descriptor, measured, token).WithCancellation(token))
                {
                    if (!result.IsSuccess)
                    {
                        var code = result.Error!.Code;
                        Issue(new(probe.Path, code, IssueKind(code), "Provider artifact inspection failed"));
                        continue;
                    }
                    var proposal = result.Value!;
                    if (inventory.Folders.TryGetValue(proposal.Path, out var folder) && protectedFolders.Contains(folder))
                    {
                        Issue(new(proposal.Path, null, ScanIssueKind.ExpectedSkip, "Artifact overlaps a project boundary or source component"));
                        continue;
                    }
                    if (!proposalPaths.Add(proposal.Path)) continue;
                    proposals.Add(proposal);
                    if (folder is not null) artifactStorage.Add(new(proposal.Path, folder.TotalBytes));
                    Report(proposals.Count == 1);
                }
            }
            providerMilliseconds = Stopwatch.GetElapsedTime(providerStart).TotalMilliseconds;
            if (options.CollectFeatures || options.SuggestionEngine is not null)
                intelligence = FolderIntelligence.Run(inventory, options, token);
            if (options.RelationshipEngine is { } relationshipEngine)
                relationshipSuggestions = RelationshipIntelligence.Suggest(discovery, relationshipEngine, inventory, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OverflowException)
        {
            storageValid = false;
            Issue(new(scope.Roots.FirstOrDefault()?.Path ?? "", ApplicationErrorCode.Unavailable,
                ScanIssueKind.CoverageIncomplete, "Storage counters exceeded supported range"));
        }

        var observedStorage = storageValid ? counter.Snapshot() : null;
        if (observedStorage is not null)
            foreach (var warning in observedStorage.Warnings)
                if (!warnings.Contains(warning)) Issue(new(warning.Path, warning.Code, IssueKind(warning.Code)));
        var status = token.IsCancellationRequested ? ScanStatus.Cancelled : incomplete ? ScanStatus.Partial : ScanStatus.Completed;
        phase = ScanPhase.Finished;
        Report(true);
        using var process = Process.GetCurrentProcess();
        var metrics = new ScanMetrics(Stopwatch.GetElapsedTime(start).TotalMilliseconds, measured.EnumerationMilliseconds,
            measured.MetadataMilliseconds, Stopwatch.GetElapsedTime(0, storageTicks).TotalMilliseconds,
            grouping.TechnologyMilliseconds, grouping.GroupingMilliseconds, providerMilliseconds, directories, files,
            measured.MetadataCalls, measured.DirectoryEnumerations, 0, process.PeakWorkingSet64,
            GC.GetTotalAllocatedBytes() - allocatedBefore);
        return new(status, discovery with { Warnings = warnings.ToImmutableArray() }, observedStorage,
            proposals.ToImmutable(), warnings.ToImmutableArray())
        {
            Issues = issues.ToImmutableArray(), Metrics = metrics, ArtifactStorage = artifactStorage.ToImmutable(),
            FolderSamples = intelligence?.Samples ?? [], Suggestions = intelligence?.Suggestions ?? [],
            RelationshipSuggestions = relationshipSuggestions,
            SampleReferences = intelligence?.References ?? [],
            SuggestionModelVersion = options.SuggestionEngine?.ModelVersion,
            FeatureExtractionMilliseconds = intelligence?.FeatureMilliseconds ?? 0,
            InferenceMilliseconds = intelligence?.InferenceMilliseconds ?? 0
        };
    }

    private static ScanIssueKind IssueKind(ApplicationErrorCode error) => error switch
    {
        ApplicationErrorCode.MissingPath => ScanIssueKind.MissingPath,
        ApplicationErrorCode.AccessDenied => ScanIssueKind.PermissionDenied,
        ApplicationErrorCode.Unsupported => ScanIssueKind.UnsupportedEntry,
        ApplicationErrorCode.SafetyBlocked => ScanIssueKind.ProtectedEntry,
        ApplicationErrorCode.Unavailable or ApplicationErrorCode.StaleState => ScanIssueKind.CoverageIncomplete,
        _ => ScanIssueKind.Failure
    };

    private static bool MatchesProvider(string provider, string technology) => provider.ToLowerInvariant() switch
    {
        "dotnet" => technology == ".NET",
        "python" => technology == "Python",
        "node" => technology is "Node" or "Next.js",
        "next" => technology == "Next.js",
        "flutter" => technology == "Flutter",
        "maven" => technology == "Maven",
        "gradle" => technology == "Gradle",
        _ => true
    };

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
