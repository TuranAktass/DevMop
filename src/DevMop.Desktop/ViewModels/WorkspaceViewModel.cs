using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using DevMop.Application.Analysis;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;

namespace DevMop.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel : INotifyPropertyChanged
{
    private readonly DesktopWorkspace _workspace;
    private readonly List<WorkCommand> _commands = [];
    private CancellationTokenSource? _active;
    private DesktopScan? _scan;
    private CacheDiscoveryResult? _cacheDiscovery;
    private PreparedCleanupPlan? _review;
    private ImmutableArray<Project> _projects = [];
    private ScanRoot? _selectedRoot;
    private Project? _selectedProject;
    private GlobalCacheLocation? _selectedCache;
    private OperationHistoryEntry? _selectedOperation;
    private string _rootInput = "";
    private string _filter = "";
    private string _projectTechnology = "";
    private string _minimumProjectMiB = "";
    private string _minimumArtifactMiB = "";
    private string _suggestionModelPath = "";
    private string _correctionPath = "";
    private string _correctionTarget = "";
    private DiscoveryCorrection _correction;
    private DiscoveryMode _rootMode;
    private DiscoveryOptions _discoveryPreferences = new();
    private bool _ambiguousOnly;
    private bool _copiesOnly;
    private bool _generatedOnly;
    private bool _regenerableOnly;
    private Dictionary<Guid, LogicalProject> _groups = [];
    private Dictionary<Guid, string[]> _technologies = [];
    private HashSet<Guid> _regenerable = [];
    private Dictionary<Guid, long> _artifactBytes = [];
    private HashSet<Guid> _generated = [];
    private string _settingsThreshold = "100";
    private string _exclusionText = "";
    private bool _acknowledged;
    private int _tab;
    private CleanupAction _action = CleanupAction.PermanentlyDelete;
    private long _revision;

    public WorkspaceViewModel(DesktopWorkspace workspace)
    {
        _workspace = workspace;
        AddRootCommand = Command(AddRootAsync, () => !string.IsNullOrWhiteSpace(RootInput));
        RemoveRootCommand = Command(RemoveRootAsync, () => SelectedRoot is not null);
        SaveDiscoveryModeCommand = Command(SaveDiscoveryModeAsync, () => SelectedRoot is not null);
        SaveDiscoveryCorrectionCommand = Command(SaveDiscoveryCorrectionAsync, () => !string.IsNullOrWhiteSpace(CorrectionPath));
        ScanCommand = Command(ScanAsync, () => Roots.Count > 0);
        InspectProjectCommand = Command(InspectProjectAsync, () => SelectedProject is not null && _scan is not null);
        ReviewCommand = Command(ReviewAsync, () => Candidates.Any(candidate => candidate.IsSelected));
        ApplyCommand = Command(ApplyAsync, () => _review is not null && Acknowledged);
        DiscoverCachesCommand = Command(DiscoverCachesAsync);
        InspectCacheCommand = Command(InspectCacheAsync, () => SelectedCache is not null);
        FindLargeFilesCommand = Command(FindLargeFilesAsync, () => _scan is not null);
        SaveSettingsCommand = Command(SaveSettingsAsync);
        RefreshHistoryCommand = Command(RefreshHistoryAsync);
        InspectOperationCommand = Command(InspectOperationAsync, () => SelectedOperation is not null);
        CancelCommand = new WorkCommand(() =>
        {
            _active?.Cancel();
            return Task.CompletedTask;
        }, () => Busy);
        _commands.Add((WorkCommand)CancelCommand);
        InitializeRecoveryCommands();
        InitializeLifecycleCommands();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand AddRootCommand { get; }
    public ICommand RemoveRootCommand { get; }
    public ICommand SaveDiscoveryModeCommand { get; }
    public ICommand SaveDiscoveryCorrectionCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand InspectProjectCommand { get; }
    public ICommand ReviewCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand DiscoverCachesCommand { get; }
    public ICommand InspectCacheCommand { get; }
    public ICommand FindLargeFilesCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand RefreshHistoryCommand { get; }
    public ICommand InspectOperationCommand { get; }
    public ICommand CancelCommand { get; }
    public IReadOnlyList<CleanupAction> CleanupActions { get; } = [CleanupAction.PermanentlyDelete, CleanupAction.Recycle];

    public bool Busy => _active is not null;
    public bool CanEdit => !Busy;
    public bool CanExportScanReport => !Busy && _scan is not null;
    public bool HasReview => _review is not null;
    public int SelectedTab { get => _tab; set => Set(ref _tab, value); }
    public string RootInput { get => _rootInput; set { if (Set(ref _rootInput, value)) UpdateCommands(); } }
    public ScanRoot? SelectedRoot
    {
        get => _selectedRoot;
        set
        {
            if (!Set(ref _selectedRoot, value)) return;
            SelectedDiscoveryMode = _discoveryPreferences.RootModes.FirstOrDefault(mode =>
                mode.Path.Equals(value?.Path, StringComparison.OrdinalIgnoreCase))?.Mode ?? DiscoveryMode.SmartDiscovery;
            UpdateCommands();
        }
    }
    public Project? SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (!Set(ref _selectedProject, value)) return;
            Candidates = [];
            var group = value is null ? null : _groups.GetValueOrDefault(value.Id);
            ProjectSummary = group is null ? value?.Path ?? "Select a project to inspect." :
                $"{value!.DisplayName} · {Bytes(group.LogicalBytes)} · {group.Components.Length} components · {group.WorkingCopies.Length} working copies" +
                $"\n{string.Join(", ", _technologies.GetValueOrDefault(value.Id, []))}" +
                (group.Ambiguous ? "\nGrouping needs review" : "");
            CorrectionPath = value?.Path ?? "";
            Refresh(nameof(Candidates), nameof(ProjectSummary), nameof(ProjectComponents), nameof(ProjectCopies), nameof(ProjectEvidence));
            InvalidateReview();
            ChangeLifecycleProject();
        }
    }
    public GlobalCacheLocation? SelectedCache { get => _selectedCache; set { if (Set(ref _selectedCache, value)) UpdateCommands(); } }
    public OperationHistoryEntry? SelectedOperation
    {
        get => _selectedOperation;
        set { if (Set(ref _selectedOperation, value)) UpdateCommands(); }
    }
    public string ProjectFilter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) Refresh(nameof(Projects)); }
    }
    public string ThresholdMiB { get => _settingsThreshold; set => Set(ref _settingsThreshold, value); }
    public string SuggestionModelPath { get => _suggestionModelPath; set => Set(ref _suggestionModelPath, value); }
    public string CorrectionPath { get => _correctionPath; set { if (Set(ref _correctionPath, value)) UpdateCommands(); } }
    public string CorrectionTarget { get => _correctionTarget; set => Set(ref _correctionTarget, value); }
    public DiscoveryCorrection SelectedCorrection { get => _correction; set => Set(ref _correction, value); }
    public DiscoveryMode SelectedDiscoveryMode { get => _rootMode; set => Set(ref _rootMode, value); }
    public IReadOnlyList<DiscoveryMode> DiscoveryModes { get; } = Enum.GetValues<DiscoveryMode>();
    public IReadOnlyList<DiscoveryCorrection> DiscoveryCorrections { get; } = Enum.GetValues<DiscoveryCorrection>();
    public string ProjectTechnology { get => _projectTechnology; set { if (Set(ref _projectTechnology, value)) Refresh(nameof(Projects)); } }
    public string MinimumProjectMiB { get => _minimumProjectMiB; set { if (Set(ref _minimumProjectMiB, value)) Refresh(nameof(Projects)); } }
    public string MinimumArtifactMiB { get => _minimumArtifactMiB; set { if (Set(ref _minimumArtifactMiB, value)) Refresh(nameof(Projects)); } }
    public bool AmbiguousOnly { get => _ambiguousOnly; set { if (Set(ref _ambiguousOnly, value)) Refresh(nameof(Projects)); } }
    public bool CopiesOnly { get => _copiesOnly; set { if (Set(ref _copiesOnly, value)) Refresh(nameof(Projects)); } }
    public bool GeneratedOnly { get => _generatedOnly; set { if (Set(ref _generatedOnly, value)) Refresh(nameof(Projects)); } }
    public bool RegenerableOnly { get => _regenerableOnly; set { if (Set(ref _regenerableOnly, value)) Refresh(nameof(Projects)); } }
    public string ExclusionText { get => _exclusionText; set => Set(ref _exclusionText, value); }
    public CleanupAction SelectedAction
    {
        get => _action;
        set { if (Set(ref _action, value)) InvalidateReview(); }
    }
    public bool Acknowledged { get => _acknowledged; set { if (Set(ref _acknowledged, value)) UpdateCommands(); } }

    public IReadOnlyList<ScanRoot> Roots { get; private set; } = [];
    public IEnumerable<Project> Projects => _projects.Where(project =>
        project.Path.Contains(ProjectFilter, StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrWhiteSpace(ProjectTechnology) || _technologies.GetValueOrDefault(project.Id, [])
            .Any(technology => technology.Contains(ProjectTechnology, StringComparison.OrdinalIgnoreCase))) &&
        (!AmbiguousOnly || _groups.GetValueOrDefault(project.Id)?.Ambiguous == true) &&
        (!CopiesOnly || _groups.GetValueOrDefault(project.Id)?.WorkingCopies.Any(copy => copy.Linked) == true) &&
        (!GeneratedOnly || _generated.Contains(project.Id)) && (!RegenerableOnly || _regenerable.Contains(project.Id)) &&
        (_groups.GetValueOrDefault(project.Id)?.LogicalBytes ?? 0) >= MinimumBytes(MinimumProjectMiB) &&
        _artifactBytes.GetValueOrDefault(project.Id) >= MinimumBytes(MinimumArtifactMiB));
    public IEnumerable<ProjectComponent> ProjectComponents => SelectedProject is { } project ? _groups.GetValueOrDefault(project.Id)?.Components ?? [] : [];
    public IEnumerable<WorkingCopy> ProjectCopies => SelectedProject is { } project ? _groups.GetValueOrDefault(project.Id)?.WorkingCopies ?? [] : [];
    public string ProjectEvidence => SelectedProject is { } project ? string.Join("\n", _groups.GetValueOrDefault(project.Id)?.Evidence ?? []) : "";
    public string IntelligenceSummary { get; private set; } = "";
    public IReadOnlyList<CandidateRow> Candidates { get; private set; } = [];
    public IReadOnlyList<GlobalCacheLocation> Caches { get; private set; } = [];
    public IReadOnlyList<LargeFileRow> LargeFiles { get; private set; } = [];
    public IReadOnlyList<ScanHistoryEntry> Scans { get; private set; } = [];
    public IReadOnlyList<OperationHistoryEntry> Operations { get; private set; } = [];
    public IReadOnlyList<OperationItemResult> OperationItems { get; private set; } = [];
    public IReadOnlyList<OperationIssue> OperationIssues { get; private set; } = [];
    public IReadOnlyList<ReviewRow> ReviewItems { get; private set; } = [];

    public string Status { get; private set; } = "Ready";
    public string LogicalSize { get; private set; } = "—";
    public string AllocatedSize { get; private set; } = "—";
    public string ProjectCount { get; private set; } = "0";
    public string ScanSummary { get; private set; } = "Add a folder to start a scan.";
    public string ProjectSummary { get; private set; } = "Select a project to inspect.";
    public string ReviewSummary { get; private set; } = "Select eligible artifacts in Projects to create a review.";
    public string OperationSummary { get; private set; } = "No cleanup operation in this session.";
    public string CacheSummary { get; private set; } = "Discover cache locations to inspect their storage.";
    public string LastWarning { get; private set; } = "";

    public Task InitializeAsync() => RunAsync(async token =>
    {
        await LoadSettingsCoreAsync(token);
        var discovery = await _workspace.ReadDiscoveryPreferencesAsync(token);
        if (discovery.IsSuccess) _discoveryPreferences = discovery.Value!;
        var reconciled = await _workspace.ReconcileAsync(token);
        if (!reconciled.IsSuccess && reconciled.Error!.Code != ApplicationErrorCode.Conflict)
            ShowError("Recover unfinished operation history", reconciled.Error.Code);
        await RefreshHistoryCoreAsync(token);
    });

    public void CancelCurrent() => _active?.Cancel();

    public Task AddRootAsync() => RunAsync(async token =>
    {
        var result = await _workspace.AddRootAsync(RootInput, token);
        if (!result.IsSuccess) { ShowError("Add folder", result.Error!.Code); return; }
        RootInput = "";
        InvalidateReview();
        await LoadSettingsCoreAsync(token);
        SetStatus("Scan folder added.");
    });

    public Task RemoveRootAsync() => RunAsync(async token =>
    {
        var root = SelectedRoot;
        if (root is null) return;
        var result = await _workspace.RemoveRootAsync(root, token);
        if (!result.IsSuccess) { ShowError("Remove folder from scans", result.Error!.Code); return; }
        SelectedRoot = null;
        InvalidateReview();
        await LoadSettingsCoreAsync(token);
        SetStatus("Folder removed from scan settings.");
    });

    public Task ScanAsync() => RunAsync(async token =>
    {
        InvalidateReview();
        SetStatus("Scanning folders…");
        LastWarning = "";
        Refresh(nameof(LastWarning));
        var progress = new Progress<ScanProgress>(update =>
        {
            if (update.Phase == ScanPhase.Finished) return;
            SetStatus($"{update.Phase}: {update.EntriesVisited:N0} entries, {update.Projects} projects");
            if (update.LatestWarning is { } warning)
            {
                LastWarning = $"{warning.Code}: {warning.Path}";
                Refresh(nameof(LastWarning));
            }
        });
        var result = await _workspace.ScanAsync(progress, token, SuggestionModelPath);
        if (!result.IsSuccess) { ShowError("Scan", result.Error!.Code); return; }
        _scan = result.Value!;
        SelectedProject = null;
        _projects = _scan.Result.Discovery.Projects;
        _groups = _scan.Result.Discovery.LogicalProjects.ToDictionary(group => group.ProjectId);
        _technologies = _scan.Result.Discovery.Technologies.GroupBy(technology => technology.ProjectId)
            .ToDictionary(group => group.Key, group => group.Select(technology => technology.Name).ToArray());
        _regenerable = _scan.Result.Proposals.Where(proposal => proposal.Recoverability == Recoverability.Regenerable)
            .Select(proposal => proposal.ProjectId).ToHashSet();
        var observed = _scan.Result.ArtifactStorage.ToDictionary(artifact => artifact.Path, StringComparer.OrdinalIgnoreCase);
        _artifactBytes = _scan.Result.Proposals.Where(proposal => proposal.Recoverability == Recoverability.Regenerable)
            .GroupBy(proposal => proposal.ProjectId).ToDictionary(group => group.Key,
                group => group.Max(proposal => observed.GetValueOrDefault(proposal.Path)?.ObservedLogicalBytes ?? 0));
        var copyOwners = _groups.Values.SelectMany(group => group.WorkingCopies.Select(copy => (copy.Path, group.ProjectId)))
            .ToLookup(item => item.Path, item => item.ProjectId, StringComparer.OrdinalIgnoreCase);
        _generated = [];
        foreach (var decision in _scan.Result.Discovery.FolderDecisions.Where(decision => decision.Classification is
            FolderClassification.GeneratedOutput or FolderClassification.BuildOutput or FolderClassification.BenchmarkFixture))
        {
            for (string? path = decision.Path; path is not null; path = Path.GetDirectoryName(path))
            {
                if (!copyOwners.Contains(path)) continue;
                _generated.UnionWith(copyOwners[path]);
                break;
            }
        }
        IntelligenceSummary = _scan.ModelError is { } modelError ? $"Suggestion model unavailable ({modelError})" :
            _scan.Result.SuggestionModelVersion is null ? "" :
                $"Shadow model {_scan.Result.SuggestionModelVersion} · {_scan.Result.Suggestions.Count(item => item.Prediction is not null)} suggestions · {_scan.Result.Suggestions.Count(item => item.Disagrees)} disagreements";
        var storage = _scan.Result.Storage;
        LogicalSize = Bytes(storage?.LogicalBytes);
        AllocatedSize = Bytes(storage?.AllocatedBytes);
        ProjectCount = _projects.Length.ToString(CultureInfo.InvariantCulture);
        ScanSummary = $"{_scan.Result.Status} · {_scan.Result.Proposals.Length} proposals · {_scan.Result.Warnings.Length} warnings";
        SetStatus(_scan.HistoryError is { } error ? $"Scan results retained for this session. History: {error}." : ScanSummary);
        Refresh(nameof(Projects), nameof(LogicalSize), nameof(AllocatedSize), nameof(ProjectCount), nameof(ScanSummary), nameof(IntelligenceSummary));
        await RefreshHistoryCoreAsync(CancellationToken.None);
    });

    public Task ExportScanReportAsync(Func<Task<string?>> chooseDestination) => RunAsync(async token =>
    {
        if (_scan is not { } scan) return;
        try
        {
            var destination = await chooseDestination();
            token.ThrowIfCancellationRequested();
            if (destination is null) return;
            var result = await ScanReportExporter.SaveAsync(scan, destination, token);
            if (result.IsSuccess)
                SetStatus($"Scan report saved: {Path.GetFileName(destination)}");
            else if (result.Error!.Code == ApplicationErrorCode.Conflict)
                SetStatus("The export file already exists. Choose a new filename.");
            else
                ShowError("Export scan report", result.Error.Code);
        }
        catch (UnauthorizedAccessException)
        {
            ShowError("Export scan report", ApplicationErrorCode.AccessDenied);
        }
        catch (IOException)
        {
            ShowError("Export scan report", ApplicationErrorCode.IoFailure);
        }
    });

    public Task InspectProjectAsync() => RunAsync(async token =>
    {
        var project = SelectedProject;
        if (project is null || _scan is null) return;
        InvalidateReview();
        var result = await _workspace.InspectProjectAsync(_scan, project, token);
        if (project != SelectedProject) return;
        if (!result.IsSuccess) { ShowError("Inspect project", result.Error!.Code); return; }
        var detail = result.Value!;
        _scan = _scan with { ArtifactAssessments = _scan.ArtifactAssessments.SetItems(detail.Candidates.Select(candidate =>
            KeyValuePair.Create(candidate.Proposal.Path, new DiagnosticArtifactAssessment(candidate.Safety, candidate.Storage?.AllocatedBytes)))) };
        Candidates = detail.Candidates.Select(candidate => new CandidateRow(candidate, InvalidateReview)).ToArray();
        var group = _groups.GetValueOrDefault(project.Id);
        var largestEligible = detail.Candidates.Where(candidate => candidate.Safety.Disposition == SafetyDisposition.Eligible)
            .Select(candidate => candidate.Storage?.AllocatedBytes).Max();
        ProjectSummary = $"{project.Path}\nLogical {Bytes(group?.LogicalBytes ?? detail.Storage?.LogicalBytes)} · {group?.Components.Length ?? 0} components" +
            $"\n{Candidates.Count(candidate => candidate.Eligible)} eligible · {Candidates.Count(candidate => !candidate.Eligible)} restricted" +
            (largestEligible is null ? "" : $" · Largest eligible artifact allocated {Bytes(largestEligible)}");
        Refresh(nameof(Candidates), nameof(ProjectSummary));
        SetStatus($"{Candidates.Count} cleanup candidates assessed.");
    });

    private Task SaveDiscoveryModeAsync() => RunAsync(async token =>
    {
        if (SelectedRoot is not { } root) return;
        var saved = await _workspace.SaveDiscoveryModeAsync(root.Path, SelectedDiscoveryMode, token);
        if (!saved.IsSuccess) { ShowError("Discovery mode", saved.Error!.Code); return; }
        var settings = await _workspace.ReadDiscoveryPreferencesAsync(token);
        if (settings.IsSuccess) _discoveryPreferences = settings.Value!;
        InvalidateReview();
        SetStatus("Discovery mode saved. Scan to apply it.");
    });

    private Task SaveDiscoveryCorrectionAsync() => RunAsync(async token =>
    {
        var target = SelectedCorrection is DiscoveryCorrection.Associate or DiscoveryCorrection.Merge ? CorrectionTarget.Trim() : null;
        var saved = await _workspace.SaveDiscoveryOverrideAsync(new(CorrectionPath.Trim(), SelectedCorrection, target), token);
        if (!saved.IsSuccess) { ShowError("Discovery correction", saved.Error!.Code); return; }
        InvalidateReview();
        SetStatus("Discovery correction saved. Scan to apply it.");
    });

    private static long MinimumBytes(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) &&
        size <= long.MaxValue / (1024 * 1024) ? size * 1024 * 1024 : 0;

    public Task ReviewAsync() => RunAsync(async token =>
    {
        var selected = Candidates.Where(candidate => candidate.IsSelected && candidate.Eligible)
            .Select(candidate => new CleanupSelection(Guid.NewGuid(), candidate.Detail.Proposal)).ToImmutableArray();
        InvalidateReview();
        var revision = _revision;
        var result = await _workspace.ReviewAsync(selected, SelectedAction, token);
        if (revision != _revision) return;
        if (!result.IsSuccess) { ShowError("Create cleanup review", result.Error!.Code); return; }
        _review = result.Value!;
        ReviewItems = _review.Targets.Select(target => new ReviewRow(target.Snapshot.Entry.Path,
            target.Descendants.Length + 1, target.Descendants.Select(member => member.Path).Prepend(target.Snapshot.Entry.Path)))
            .ToArray();
        ReviewSummary = $"{_review.Action} · {_review.Targets.Length} targets · valid until {_review.ExpiresUtc.ToLocalTime():HH:mm}\n" +
            $"Review ID {_review.Id}\n{_review.ContentHash}";
        OperationSummary = "Review the listed paths and confirm this exact plan.";
        SelectedTab = 2;
        Refresh(nameof(HasReview), nameof(ReviewItems), nameof(ReviewSummary), nameof(OperationSummary));
    });

    public Task ApplyAsync() => RunAsync(async token =>
    {
        if (_review is not { } plan || !Acknowledged) return;
        SetStatus("Revalidating approved cleanup…");
        OperationIssues = [];
        var progress = new Progress<CleanupExecutionProgress>(update =>
        {
            OperationSummary = $"{update.Finished} / {update.Total} entries · {update.Confirmed} confirmed" +
                (update.Issue is { } issue ? $" · {issue}" : "");
            SetStatus(OperationSummary);
            Refresh(nameof(OperationSummary));
        });
        var result = await _workspace.ApplyAsync(plan, plan.ContentHash, token, progress);
        InvalidateReview();
        if (!result.IsSuccess) { ShowError("Apply cleanup", result.Error!.Code); return; }
        var operation = result.Value!;
        OperationItems = operation.ItemResults;
        var issues = await _workspace.ReadOperationIssuesAsync(operation.Id, CancellationToken.None);
        if (issues.IsSuccess) OperationIssues = issues.Value;
        var confirmed = operation.ItemResults.Count(item => item.Status == OperationItemStatus.Succeeded);
        OperationSummary = $"{operation.Status} · {confirmed} confirmed entries · Reclaimed space: unmeasured";
        SetStatus(OperationSummary);
        Refresh(nameof(OperationItems), nameof(OperationSummary), nameof(OperationIssues));
        await RefreshHistoryCoreAsync(CancellationToken.None);
    });

    public Task DiscoverCachesAsync() => RunAsync(async token =>
    {
        _cacheDiscovery = await _workspace.DiscoverCachesAsync(token);
        SelectedCache = null;
        Caches = _cacheDiscovery.Locations;
        CacheSummary = $"{Caches.Count} cache locations · {_cacheDiscovery.Warnings.Length} warnings";
        Refresh(nameof(Caches), nameof(CacheSummary));
        SetStatus(CacheSummary);
    });

    public Task InspectCacheAsync() => RunAsync(async token =>
    {
        if (SelectedCache is not { } location) return;
        var result = await _workspace.InspectCacheAsync(location, token);
        if (!result.IsSuccess) { ShowError("Analyze cache", result.Error!.Code); return; }
        var storage = result.Value!.Storage;
        CacheSummary = $"{location.Kind} · Logical {Bytes(storage.LogicalBytes)} · Allocated {Bytes(storage.AllocatedBytes)} · " +
            $"{storage.Warnings.Length} warnings";
        Refresh(nameof(CacheSummary));
    });

    public Task FindLargeFilesAsync() => RunAsync(async token =>
    {
        if (_scan is null || !TryThreshold(out var bytes)) return;
        _cacheDiscovery ??= await _workspace.DiscoverCachesAsync(token);
        var observations = await _workspace.FindLargeAsync(_scan, _cacheDiscovery, bytes, token);
        LargeFiles = observations.Select(item => new LargeFileRow(item.Path, item.Category, Bytes(item.Size.LogicalBytes))).ToArray();
        Refresh(nameof(LargeFiles));
        SetStatus($"{LargeFiles.Count} large files reported for review.");
    });

    public Task SaveSettingsAsync() => RunAsync(async token =>
    {
        if (!TryThreshold(out var bytes)) { ShowError("Set a positive whole MiB threshold", ApplicationErrorCode.InvalidInput); return; }
        var paths = ExclusionText.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var result = await _workspace.SaveSettingsAsync(bytes, paths, token);
        if (!result.IsSuccess) { ShowError("Save settings", result.Error!.Code); return; }
        InvalidateReview();
        SetStatus("Settings saved. New cleanup reviews use the updated exclusions.");
    });

    public Task RefreshHistoryAsync() => RunAsync(RefreshHistoryCoreAsync);

    public Task InspectOperationAsync() => RunAsync(async token =>
    {
        if (SelectedOperation is not { } selected) return;
        var result = await _workspace.ReadOperationAsync(selected.Id, token);
        if (!result.IsSuccess) { ShowError("Read operation", result.Error!.Code); return; }
        OperationItems = result.Value!.ItemResults;
        var issues = await _workspace.ReadOperationIssuesAsync(selected.Id, token);
        OperationIssues = issues.IsSuccess ? issues.Value : [];
        OperationSummary = $"{result.Value.Status} · {selected.Confirmed} confirmed · {selected.Unresolved} unknown";
        Refresh(nameof(OperationItems), nameof(OperationSummary), nameof(OperationIssues));
    });

    private async Task LoadSettingsCoreAsync(CancellationToken token)
    {
        var result = await _workspace.LoadSettingsAsync(token);
        if (!result.IsSuccess) { ShowError("Load workspace settings", result.Error!.Code); return; }
        Roots = result.Value!.Roots.Where(root => root.IsEnabled).ToArray();
        ExclusionText = string.Join(Environment.NewLine, result.Value.Exclusions.Select(rule => rule.Pattern));
        ThresholdMiB = Math.Max(1, result.Value.AppSettings.LargeFileThresholdBytes / (1 << 20)).ToString(CultureInfo.InvariantCulture);
        Refresh(nameof(Roots));
    }

    private async Task RefreshHistoryCoreAsync(CancellationToken token)
    {
        var result = await _workspace.ReadHistoryAsync(token);
        if (!result.IsSuccess) { ShowError("Load history", result.Error!.Code); return; }
        Scans = result.Value!.Scans;
        Operations = result.Value.Operations;
        Refresh(nameof(Scans), nameof(Operations));
    }

    private bool TryThreshold(out long bytes)
    {
        bytes = 0;
        if (!long.TryParse(ThresholdMiB, NumberStyles.None, CultureInfo.InvariantCulture, out var mib) ||
            mib <= 0 || mib > long.MaxValue / (1 << 20)) return false;
        bytes = mib * (1 << 20);
        return true;
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (Busy) return;
        using var active = new CancellationTokenSource();
        _active = active;
        Refresh(nameof(Busy), nameof(CanEdit), nameof(CanExportScanReport));
        UpdateCommands();
        try { await work(active.Token); }
        catch (OperationCanceledException) when (active.IsCancellationRequested) { SetStatus("Cancelled."); }
        finally
        {
            _active = null;
            Refresh(nameof(Busy), nameof(CanEdit), nameof(CanExportScanReport));
            UpdateCommands();
        }
    }

    private void InvalidateReview()
    {
        _revision++;
        _review = null;
        Acknowledged = false;
        ReviewItems = [];
        ReviewSummary = "Select eligible artifacts in Projects to create a review.";
        Refresh(nameof(HasReview), nameof(ReviewItems), nameof(ReviewSummary));
        UpdateCommands();
    }

    private WorkCommand Command(Func<Task> execute, Func<bool>? canExecute = null)
    {
        var command = new WorkCommand(execute, () => !Busy && (canExecute?.Invoke() ?? true));
        _commands.Add(command);
        return command;
    }

    private void UpdateCommands()
    {
        foreach (var command in _commands) command.Changed();
    }

    private static string Bytes(long? value) => value is { } length
        ? length >= 1L << 30 ? $"{length / (double)(1L << 30):N2} GiB"
        : length >= 1 << 20 ? $"{length / (double)(1 << 20):N2} MiB"
        : $"{length:N0} B"
        : "Unknown";

    private void SetStatus(string value)
    {
        Status = value;
        Refresh(nameof(Status));
    }

    private void ShowError(string action, ApplicationErrorCode code) => SetStatus($"{action}: {code}.");

    private void Refresh(params string[] properties)
    {
        foreach (var property in properties) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Refresh(property);
        return true;
    }

    public sealed class CandidateRow(CandidateDetail detail, Action changed) : INotifyPropertyChanged
    {
        private bool _selected;
        public CandidateDetail Detail { get; } = detail;
        public string Path => Detail.Proposal.Path;
        public string Kind => Detail.Proposal.Kind.ToString();
        public bool Eligible => Detail.Safety.Disposition == SafetyDisposition.Eligible;
        public string Disposition => Detail.Safety.Disposition.ToString();
        public string Findings => string.Join(", ", Detail.Safety.Findings.Select(finding => finding.Code));
        public string Size => Bytes(Detail.Storage?.LogicalBytes);
        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (value && !Eligible || _selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                changed();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record ReviewRow(string Path, int EntryCount, IEnumerable<string> Paths);
    public sealed record LargeFileRow(string Path, LargeFileCategory Category, string Size);

    private sealed class WorkCommand(Func<Task> run, Func<bool> canRun) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => canRun();
        public async void Execute(object? parameter) { if (canRun()) await run(); }
        public void Changed() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
