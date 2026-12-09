using System.Windows.Input;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using DevMop.Domain;

namespace DevMop.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel
{
    private string _recoveryRoot = "";
    private string _destination = "";
    private string _repository = "";
    private string _revisionInput = "main";
    private string _remoteFile = "";
    private string _manifestId = "";
    private bool _recoveryApproved;
    private DetectedModelSource? _selectedSource;
    private RestorePlan? _restorePlan;
    private ModelCleanupReview? _modelCleanup;

    public string RecoveryRoot { get => _recoveryRoot; set { if (Set(ref _recoveryRoot, value)) ClearRecoveryReview(); } }
    public string ModelDestination { get => _destination; set { if (Set(ref _destination, value)) ClearRecoveryReview(); } }
    public string ModelRepository { get => _repository; set { if (Set(ref _repository, value)) ClearRecoveryReview(); } }
    public string ModelRevision { get => _revisionInput; set { if (Set(ref _revisionInput, value)) ClearRecoveryReview(); } }
    public string RemoteModelFile { get => _remoteFile; set { if (Set(ref _remoteFile, value)) ClearRecoveryReview(); } }
    public string ManifestIdInput { get => _manifestId; set { if (Set(ref _manifestId, value)) ClearRecoveryReview(); } }
    public bool RecoveryApproved { get => _recoveryApproved; set { if (Set(ref _recoveryApproved, value)) UpdateCommands(); } }
    public string RecoverySummary { get; private set; } = "Discover or enter a model source.";
    public string RecoveryReview { get; private set; } = "";
    public string ExportedScript { get; private set; } = "";
    public IReadOnlyList<DetectedModelSource> ModelSources { get; private set; } = [];
    public DetectedModelSource? SelectedModelSource
    {
        get => _selectedSource;
        set
        {
            if (!Set(ref _selectedSource, value) || value is null) return;
            ModelDestination = value.Reference.RelativeDestination;
            ModelRepository = value.Reference.Repository.AbsoluteUri;
            ModelRevision = value.Reference.Revision;
            RemoteModelFile = value.Reference.RemoteFileName;
        }
    }

    public ICommand DiscoverModelsCommand { get; private set; } = null!;
    public ICommand VerifyModelCommand { get; private set; } = null!;
    public ICommand ExportPowerShellCommand { get; private set; } = null!;
    public ICommand ExportPythonCommand { get; private set; } = null!;
    public ICommand ReviewRestoreCommand { get; private set; } = null!;
    public ICommand ReviewModelCleanupCommand { get; private set; } = null!;
    public ICommand ExecuteRecoveryCommand { get; private set; } = null!;

    private void InitializeRecoveryCommands()
    {
        DiscoverModelsCommand = Command(() => RunAsync(async token =>
        {
            if (!Path.IsPathFullyQualified(RecoveryRoot)) { ShowError("Choose an absolute project root", ApplicationErrorCode.InvalidInput); return; }
            var result = await _workspace.DiscoverModelsAsync(RecoveryRoot, token);
            if (!result.IsSuccess) { ShowError("Discover model sources", result.Error!.Code); return; }
            ModelSources = result.Value;
            RecoverySummary = $"{ModelSources.Count} unverified source references found.";
            Refresh(nameof(ModelSources), nameof(RecoverySummary));
        }));
        VerifyModelCommand = Command(() => RunAsync(async token =>
        {
            if (!TryModelInput(out var source)) return;
            var result = await _workspace.VerifyModelAsync(RecoveryRoot, source!, token);
            if (!result.IsSuccess) { ShowError("Verify model bytes", result.Error!.Code); return; }
            ManifestIdInput = result.Value!.Id.ToString();
            var verified = result.Value.Artifacts[0];
            RecoverySummary = $"Content verified · {verified.SizeBytes:N0} bytes\nCommit {verified.ImmutableRevision}\nSHA-256 {verified.Sha256}";
            Refresh(nameof(RecoverySummary));
        }));
        ExportPowerShellCommand = Command(() => ExportAsync(RestoreScriptFormat.PowerShell), () => Guid.TryParse(ManifestIdInput, out _));
        ExportPythonCommand = Command(() => ExportAsync(RestoreScriptFormat.Python), () => Guid.TryParse(ManifestIdInput, out _));
        ReviewRestoreCommand = Command(() => RunAsync(async token =>
        {
            if (!Guid.TryParse(ManifestIdInput, out var id) || !Path.IsPathFullyQualified(RecoveryRoot)) return;
            ClearRecoveryReview();
            var result = await _workspace.PrepareModelRestoreAsync(id, RecoveryRoot, token);
            if (!result.IsSuccess) { ShowError("Create restore review", result.Error!.Code); return; }
            _restorePlan = result.Value!;
            RecoveryReview = $"Restore without overwriting · {_restorePlan.Id}\n{_restorePlan.ContentHash}\n" +
                string.Join(Environment.NewLine, _restorePlan.Targets.Select(target => target.Destination));
            Refresh(nameof(RecoveryReview));
        }), () => Guid.TryParse(ManifestIdInput, out _));
        ReviewModelCleanupCommand = Command(() => RunAsync(async token =>
        {
            if (!TryModelInput(out var source)) return;
            ClearRecoveryReview();
            var result = await _workspace.ReviewModelCleanupAsync(RecoveryRoot, source!, token);
            if (!result.IsSuccess) { ShowError("Review verified model cleanup", result.Error!.Code); return; }
            ManifestIdInput = result.Value!.Manifest.Id.ToString();
            _modelCleanup = result.Value;
            RecoveryReview = $"Permanently remove one verified model · manifest {_modelCleanup.Manifest.Id}\n" +
                $"{_modelCleanup.Plan.ContentHash}\n{_modelCleanup.Plan.Targets[0].Snapshot.Entry.Path}";
            Refresh(nameof(RecoveryReview));
        }));
        ExecuteRecoveryCommand = Command(() => RunAsync(async token =>
        {
            if (!RecoveryApproved) return;
            Outcome<OperationExecution>? outcome = _restorePlan is { } restore ? await _workspace.RestoreModelAsync(restore, token)
                : _modelCleanup is { } cleanup ? await _workspace.ApplyModelCleanupAsync(RecoveryRoot, cleanup, token) : null;
            ClearRecoveryReview();
            if (outcome is null) return;
            if (!outcome.IsSuccess) { ShowError("Execute approved recovery action", outcome.Error!.Code); return; }
            RecoverySummary = $"{outcome.Value!.Status} · {outcome.Value.ItemResults.Count(item => item.Status == OperationItemStatus.Succeeded)} confirmed.";
            Refresh(nameof(RecoverySummary));
            await RefreshHistoryCoreAsync(CancellationToken.None);
        }), () => RecoveryApproved && (_restorePlan is not null || _modelCleanup is not null));
    }

    private Task ExportAsync(RestoreScriptFormat format) => RunAsync(async token =>
    {
        if (!Guid.TryParse(ManifestIdInput, out var manifest)) return;
        var result = await _workspace.ExportModelRestoreAsync(manifest, format, token);
        if (!result.IsSuccess) { ShowError("Export recovery script", result.Error!.Code); return; }
        ExportedScript = result.Value!;
        Refresh(nameof(ExportedScript));
    });

    private bool TryModelInput(out ModelSourceReference? source)
    {
        var result = ModelSourceDiscovery.Manual(ModelDestination, ModelRepository, ModelRevision, RemoteModelFile);
        source = result.Value?.Reference;
        if (result.IsSuccess && Path.IsPathFullyQualified(RecoveryRoot)) return true;
        ShowError("Enter an absolute root and a valid model reference", ApplicationErrorCode.InvalidInput);
        return false;
    }

    private void ClearRecoveryReview()
    {
        _restorePlan = null;
        _modelCleanup = null;
        RecoveryApproved = false;
        RecoveryReview = "";
        Refresh(nameof(RecoveryReview));
        UpdateCommands();
    }
}
