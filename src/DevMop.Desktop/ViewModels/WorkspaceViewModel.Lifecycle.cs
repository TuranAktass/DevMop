using System.Windows.Input;
using DevMop.Application.Contracts;
using DevMop.Application.Lifecycle;
using DevMop.Domain;
using DevMop.Platform.Windows;

namespace DevMop.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel
{
    private LifecycleReview? _lifecycleReview;
    private bool _lifecycleApproved;

    public ICommand RefreshLifecycleCommand { get; private set; } = null!;
    public ICommand HibernateOutputsCommand { get; private set; } = null!;
    public ICommand HibernateModelCommand { get; private set; } = null!;
    public ICommand WakeUpCommand { get; private set; } = null!;
    public ICommand ApplyLifecycleCommand { get; private set; } = null!;
    public bool HasLifecycleReview => _lifecycleReview is not null;
    public bool LifecycleApproved { get => _lifecycleApproved; set { if (Set(ref _lifecycleApproved, value)) UpdateCommands(); } }
    public string LifecycleSummary { get; private set; } = "Select a scanned project.";
    public string LifecycleDetails { get; private set; } = "";
    public string LifecyclePlanSummary { get; private set; } = "";
    public IReadOnlyList<string> LifecycleReviewPaths => _lifecycleReview?.ReviewPaths ?? [];

    private void InitializeLifecycleCommands()
    {
        RefreshLifecycleCommand = Command(() => RunAsync(async token =>
        {
            if (SelectedProject is { } project) await LoadLifecycleAsync(project.Id, token);
        }), () => SelectedProject is not null);
        HibernateOutputsCommand = Command(() => PlanLifecycleAsync(LifecycleOperationKind.Hibernate), () => SelectedProject is not null);
        HibernateModelCommand = Command(() => PlanLifecycleAsync(LifecycleOperationKind.Hibernate, useModel: true), () => SelectedProject is not null);
        WakeUpCommand = Command(() => PlanLifecycleAsync(LifecycleOperationKind.WakeUp), () => SelectedProject is not null);
        ApplyLifecycleCommand = Command(() => RunAsync(async token =>
        {
            if (_lifecycleReview is not { } review || !LifecycleApproved) return;
            ClearLifecycleReview();
            var result = await _workspace.ApplyLifecycleAsync(review, token);
            await LoadLifecycleAsync(review.ProjectId, CancellationToken.None);
            if (!result.IsSuccess) { ShowError("Apply lifecycle plan", result.Error!.Code); return; }
            await RefreshHistoryCoreAsync(CancellationToken.None);
        }), () => HasLifecycleReview && LifecycleApproved);
    }

    private Task PlanLifecycleAsync(LifecycleOperationKind kind, bool useModel = false) => RunAsync(async token =>
    {
        if (SelectedProject is not { } project) return;
        ClearLifecycleReview();
        Outcome<LifecycleReview> result;
        if (kind == LifecycleOperationKind.WakeUp)
        {
            result = await _workspace.PlanWakeUpAsync(project.Id, token);
            if (result.Error?.Code == ApplicationErrorCode.Unsupported)
            {
                await LoadLifecycleAsync(project.Id, token);
                return;
            }
        }
        else
        {
            DevMop.Application.Recovery.ModelSourceReference? source = null;
            if (useModel && (!TryModelInput(out source) ||
                !string.Equals(project.Path, RecoveryRoot, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError("Set a model source for the selected project in Recovery", ApplicationErrorCode.InvalidInput);
                return;
            }
            result = await _workspace.PlanHibernateAsync(project, source, token);
        }
        if (!result.IsSuccess) { ShowError("Prepare lifecycle plan", result.Error!.Code); return; }
        var review = result.Value!;
        _lifecycleReview = review;
        LifecyclePlanSummary = (kind == LifecycleOperationKind.Hibernate ? "Permanent removal" : "Restore verified content") +
            $" · {review.ReviewPaths.Length} reviewed paths\n{review.Id}\n{review.ContentHash}\nExpires {review.ExpiresUtc.ToLocalTime():g}" +
            (review.ManifestId is { } manifest ? $"\nRecovery manifest {manifest}" : "");
        LifecycleDetails = FormatRecipes(review.Recipes);
        Refresh(nameof(HasLifecycleReview), nameof(LifecyclePlanSummary), nameof(LifecycleDetails), nameof(LifecycleReviewPaths));
        UpdateCommands();
    });

    private async Task LoadLifecycleAsync(Guid projectId, CancellationToken token)
    {
        var result = await _workspace.ReadLifecycleAsync(projectId, token);
        if (!result.IsSuccess) { ShowError("Read lifecycle state", result.Error!.Code); return; }
        var state = result.Value!;
        LifecycleSummary = $"{state.Status} · {state.Missing.Length} missing · {state.Unverified.Length} unverified";
        if (state.LastRestore is { } restore) LifecycleSummary += $" · Last restore {restore.OperationStatus}";
        if (state.LastHibernate is { } hibernation)
        {
            LifecycleDetails = FormatRecipes(hibernation.Review.Recipes);
            if (hibernation.Review.ManifestId is null && state.Missing.Length > 0)
            {
                var toolchains = await WindowsDependencyToolchains.CheckAsync(hibernation.Review.Recipes,
                    WindowsDependencyToolchains.SearchPath(), token);
                var guidance = string.Join(Environment.NewLine, toolchains.Select(toolchain => toolchain.Guidance));
                LifecycleDetails = "Regenerate the listed outputs using the reviewed toolchain. Refresh state when they exist.\n" +
                    guidance + "\n\n" + LifecycleDetails;
            }
            var issues = state.Missing.Concat(state.Unverified).Select(artifact => artifact.Destination);
            LifecycleDetails += "\n" + string.Join(Environment.NewLine, issues);
        }
        Refresh(nameof(LifecycleSummary), nameof(LifecycleDetails));
    }

    private static string FormatRecipes(IEnumerable<DependencyRecipe> recipes) => string.Join("\n\n", recipes.Select(recipe =>
        $"{recipe.Technology} · {recipe.Toolchain}{(recipe.IsBestEffort ? " · Best effort" : "")}\n" +
        $"{recipe.Instructions}\n{recipe.ScriptWarning}\n" + string.Join(", ", recipe.Inputs.Select(input => input.FileName))));

    private void ClearLifecycleReview()
    {
        _lifecycleReview = null;
        LifecycleApproved = false;
        LifecyclePlanSummary = "";
        Refresh(nameof(HasLifecycleReview), nameof(LifecyclePlanSummary), nameof(LifecycleReviewPaths));
        UpdateCommands();
    }

    private void ChangeLifecycleProject()
    {
        ClearLifecycleReview();
        LifecycleSummary = SelectedProject?.Path ?? "Select a scanned project.";
        LifecycleDetails = "";
        Refresh(nameof(LifecycleSummary), nameof(LifecycleDetails));
    }
}
