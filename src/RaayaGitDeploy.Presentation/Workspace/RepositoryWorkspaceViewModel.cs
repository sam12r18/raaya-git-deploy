using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Core.Review;

namespace RaayaGitDeploy.Presentation.Workspace;

public partial class RepositoryWorkspaceViewModel : ObservableObject
{
    public const long MaxTextPreviewBytes = 256 * 1024;
    private const int RecentCommitLimit = 100;

    private readonly IGitRepositoryService _repositoryService;
    private ReviewSession? _reviewSession;

    [ObservableProperty] private WorkspaceSection selectedSection = WorkspaceSection.Changes;
    [ObservableProperty] private string? repositoryPath;
    [ObservableProperty] private string? branchName;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AbbreviatedHeadSha))] private string? headSha;
    [ObservableProperty] private string? baseRef;
    [ObservableProperty] private string? selectedDiffText;
    [ObservableProperty] private string historyRef = "HEAD";
    [ObservableProperty] private GitCommitInfo? selectedCommit;
    [ObservableProperty] private GitChange? selectedCommitFile;
    [ObservableProperty] private string? selectedCommitDiffText;
    [ObservableProperty] private DeploymentPlan? dryRunPlan;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string? errorMessage;

    public RepositoryWorkspaceViewModel(IGitRepositoryService repositoryService) =>
        _repositoryService = repositoryService ?? throw new ArgumentNullException(nameof(repositoryService));

    public PendingGitRange? PendingRange { get; private set; }
    public ObservableCollection<ChangeItemViewModel> Changes { get; } = new();
    public ObservableCollection<GitCommitInfo> Commits { get; } = new();
    public ObservableCollection<string> HistoryRefs { get; } = new() { "HEAD" };
    public ObservableCollection<GitChange> CommitChanges { get; } = new();

    public string? AbbreviatedHeadSha => string.IsNullOrEmpty(HeadSha) ? null : HeadSha[..Math.Min(8, HeadSha.Length)];
    public bool CanCompareFromSelectedCommit => SelectedCommit is not null && !IsBusy;
    public IReadOnlyList<GitChange> DeploymentQueueChanges => Changes.Where(static item => item.IsSelectedForDeployment).Select(static item => new GitChange(item.Path, item.Kind, item.OriginalPath)).ToArray();
    public IReadOnlyList<DeploymentQueueItem> DeploymentQueueItems => DeploymentQueueChanges.SelectMany(ToDeploymentQueueItems).ToArray();
    public IReadOnlyList<string> DeploymentQueuePaths => DeploymentQueueChanges.Select(static change => change.Path).ToArray();
    public int DeploymentQueueCount => DeploymentQueueChanges.Count;
    public bool HasDeploymentQueueItems => DeploymentQueueCount > 0;
    public bool HasDryRunPlan => DryRunPlan is not null;
    public int DryRunUploadCount => DryRunPlan?.Operations.Count(static operation => operation.Kind == DeploymentOperationKind.Upload) ?? 0;
    public int DryRunDeleteCount => DryRunPlan?.Operations.Count(static operation => operation.Kind == DeploymentOperationKind.Delete) ?? 0;
    public bool DryRunHasDestructiveOperations => DryRunDeleteCount > 0;

    partial void OnSelectedCommitChanged(GitCommitInfo? value) => OnPropertyChanged(nameof(CanCompareFromSelectedCommit));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanCompareFromSelectedCommit));
    partial void OnDryRunPlanChanged(DeploymentPlan? value) => NotifyDryRunChanged();

    public void ClearError() => ErrorMessage = null;
    public void ReportError(Exception exception) { ArgumentNullException.ThrowIfNull(exception); ErrorMessage = exception.Message; }
    public Task LoadRepositoryAsync(string path, CancellationToken cancellationToken = default) => OpenRepositoryAsync(path, cancellationToken);

    public Task RefreshCurrentRepositoryAsync(CancellationToken cancellationToken = default) => OpenRepositoryAsync(GetRequiredRepositoryPath(), cancellationToken);

    public DeploymentPlan BuildDeploymentPlan(string remoteRoot, bool dryRun = true)
    {
        var repositoryRoot = GetRequiredRepositoryPath();
        if (!HasDeploymentQueueItems)
            throw new InvalidOperationException("Select at least one pending change before building a deployment plan.");
        return new DeploymentPlanner().Plan(repositoryRoot, remoteRoot, DeploymentQueueItems, dryRun);
    }

    public DeploymentPlan PrepareDryRun(string remoteRoot)
    {
        DryRunPlan = BuildDeploymentPlan(remoteRoot, dryRun: true);
        return DryRunPlan;
    }

    public async Task OpenRepositoryAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await ExecuteAsync(async () =>
        {
            var context = await _repositoryService.GetContextAsync(path, cancellationToken);
            var changes = await _repositoryService.GetWorkingTreeChangesAsync(context.RootPath, cancellationToken);
            var commits = await _repositoryService.GetRecentCommitsAsync(context.RootPath, RecentCommitLimit, cancellationToken);
            var refs = await _repositoryService.GetHistoryRefsAsync(context.RootPath, cancellationToken);
            ClearRepositoryState(); RepositoryPath = context.RootPath; BranchName = context.BranchName; HeadSha = context.HeadSha;
            SetWorkingTreeChanges(changes);
            foreach (var reference in refs) HistoryRefs.Add(reference);
            foreach (var commit in commits) Commits.Add(commit);
        }, cancellationToken);
    }

    /// <summary>Review a known deployed commit; never infer deployment from the previous pull.</summary>
    public async Task<GitUpdateResult?> PullAndReviewAsync(IGitUpdateService updater, string deployedSha, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updater);
        var root = GetRequiredRepositoryPath();
        var baseline = deployedSha.Trim();
        GitUpdateResult? result = null;
        await ExecuteAsync(async () =>
        {
            if (baseline.Length is not (40 or 64) || !baseline.All(Uri.IsHexDigit))
                throw new InvalidOperationException("Enter the full commit SHA known to be deployed on this host.");

            var before = await _repositoryService.GetContextAsync(root, cancellationToken);
            var recent = await _repositoryService.GetRecentCommitsAsync(root, 200, cancellationToken);
            var known = recent.FirstOrDefault(commit => string.Equals(commit.Sha, baseline, StringComparison.OrdinalIgnoreCase));
            if (!string.Equals(before.HeadSha, baseline, StringComparison.OrdinalIgnoreCase) && known is null)
                throw new InvalidOperationException("The deployed commit must be reachable in the current branch's last 200 commits. No Pull was performed.");

            var fromHead = known?.Sha ?? before.HeadSha;
            BaseRef = null;
            PendingRange = null;
            SelectedDiffText = null;
            ClearChanges();
            var update = await updater.UpdateFastForwardOnlyAsync(root, cancellationToken);
            var current = await _repositoryService.GetContextAsync(root, cancellationToken);
            if (!string.Equals(current.HeadSha, update.NewHead, StringComparison.Ordinal) ||
                !string.Equals(current.BranchName, update.Branch, StringComparison.Ordinal))
                throw new InvalidOperationException("The repository changed during Pull. Refresh and review again.");

            if ((await _repositoryService.GetWorkingTreeChangesAsync(root, cancellationToken)).Count != 0)
                throw new InvalidOperationException("The working tree changed during Pull. Refresh and resolve local changes before reviewing a deployment.");
            var changes = await _repositoryService.GetChangesBetweenAsync(root, fromHead, current.HeadSha, cancellationToken);
            var commits = await _repositoryService.GetRecentCommitsAsync(root, RecentCommitLimit, cancellationToken);
            var refs = await _repositoryService.GetHistoryRefsAsync(root, cancellationToken);
            var finalContext = await _repositoryService.GetContextAsync(root, cancellationToken);
            if (current != finalContext) throw new InvalidOperationException("The repository changed during review. Refresh and review again.");
            ClearRepositoryState();
            RepositoryPath = current.RootPath;
            BranchName = current.BranchName;
            HeadSha = current.HeadSha;
            BaseRef = fromHead;
            SetChanges(changes);
            PendingRange = new PendingGitRange(current.RootPath, current.BranchName, fromHead, current.HeadSha, changes.SelectMany(ToDeploymentQueueItems).ToArray());
            foreach (var reference in refs) HistoryRefs.Add(reference);
            foreach (var commit in commits) Commits.Add(commit);
            result = update;
        }, cancellationToken);
        return result;
    }

    public async Task BrowseHistoryRefAsync(string reference, CancellationToken cancellationToken = default)
    {
        var root = GetRequiredRepositoryPath();
        if (!HistoryRefs.Contains(reference)) throw new InvalidOperationException("Select a repository ref from the branch list.");
        await ExecuteAsync(async () =>
        {
            var commits = await _repositoryService.GetRecentCommitsForRefAsync(root, reference, RecentCommitLimit, cancellationToken);
            ClearCommitSelection();
            Commits.Clear();
            foreach (var commit in commits) Commits.Add(commit);
            HistoryRef = reference;
        }, cancellationToken);
    }

    public async Task SelectCommitAsync(GitCommitInfo commit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit); var path = GetRequiredRepositoryPath(); ClearCommitSelection(); SelectedCommit = commit;
        await ExecuteAsync(async () => { var changes = await _repositoryService.GetCommitChangesAsync(path, commit.Sha, cancellationToken); foreach (var change in changes) CommitChanges.Add(change); }, cancellationToken);
    }

    public Task CompareFromSelectedCommitAsync(CancellationToken cancellationToken = default)
    { var commit = SelectedCommit ?? throw new InvalidOperationException("Select a commit before comparing pending changes."); SelectedSection = WorkspaceSection.Changes; return CompareSinceAsync(commit.Sha, cancellationToken); }

    public void SelectAllPendingForDeployment() { foreach (var item in Changes) item.IsSelectedForDeployment = true; NotifyDeploymentQueueChanged(); }
    public void ClearDeploymentSelection() { foreach (var item in Changes) item.IsSelectedForDeployment = false; NotifyDeploymentQueueChanged(); }

    public async Task SelectCommitFileAsync(GitChange file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file); var path = GetRequiredRepositoryPath(); var commit = SelectedCommit ?? throw new InvalidOperationException("Select a commit before loading its diff.");
        SelectedCommitFile = null; SelectedCommitDiffText = null;
        await ExecuteAsync(async () => { SelectedCommitDiffText = await _repositoryService.GetCommitFileDiffAsync(path, commit.Sha, file.Path, cancellationToken); SelectedCommitFile = file; }, cancellationToken);
    }

    public async Task CompareSinceAsync(string baseRef, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseRef); var path = GetRequiredRepositoryPath(); var normalized = baseRef.Trim();
        await ExecuteAsync(async () => { BaseRef = null; PendingRange = null; SelectedDiffText = null; ClearChanges(); var changes = await _repositoryService.GetChangesSinceAsync(path, new GitComparisonRequest(normalized), cancellationToken); BaseRef = normalized; SetChanges(changes); }, cancellationToken);
    }

    public async Task LoadDiffAsync(ChangeItemViewModel item, CancellationToken cancellationToken = default)
    { ArgumentNullException.ThrowIfNull(item); var path = GetRequiredRepositoryPath(); await ExecuteAsync(async () => { SelectedDiffText = null; SelectedDiffText = await _repositoryService.GetDiffAsync(path, item.Path, BaseRef, MaxTextPreviewBytes, cancellationToken); }, cancellationToken); }

    private async Task ExecuteAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        if (IsBusy) return; IsBusy = true; ErrorMessage = null;
        try { await operation(); } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; } catch (Exception exception) { ErrorMessage = exception.Message; } finally { IsBusy = false; }
    }

    private void ClearRepositoryState() { PendingRange = null; RepositoryPath = null; BranchName = null; HeadSha = null; BaseRef = null; SelectedDiffText = null; DryRunPlan = null; ClearChanges(); Commits.Clear(); HistoryRefs.Clear(); HistoryRefs.Add("HEAD"); HistoryRef = "HEAD"; ClearCommitSelection(); }
    private void ClearCommitSelection() { SelectedCommit = null; CommitChanges.Clear(); SelectedCommitFile = null; SelectedCommitDiffText = null; }
    private void SetWorkingTreeChanges(IReadOnlyList<GitWorkingTreeChange> changes)
    { var domainChanges = changes.Select(static change => new GitChange(change.Path, change.Kind, change.OriginalPath)).ToArray(); var flagsByPath = changes.ToDictionary(static change => change.Path, static change => (change.IsStaged, change.IsUnstaged), StringComparer.Ordinal); SetChanges(domainChanges, item => flagsByPath.TryGetValue(item.Path, out var flags) ? flags : default); }

    private void SetChanges(IReadOnlyList<GitChange> changes, Func<ReviewItem, (bool IsStaged, bool IsUnstaged)>? flagsProvider = null)
    {
        _reviewSession = ReviewSession.Create(changes); Changes.Clear();
        foreach (var item in _reviewSession.Items) { var flags = flagsProvider?.Invoke(item) ?? default; var viewModel = new ChangeItemViewModel(_reviewSession, item, flags.IsStaged, flags.IsUnstaged); viewModel.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ChangeItemViewModel.IsSelectedForDeployment)) NotifyDeploymentQueueChanged(); }; Changes.Add(viewModel); }
        NotifyDeploymentQueueChanged();
    }

    private static IEnumerable<DeploymentQueueItem> ToDeploymentQueueItems(GitChange change)
    {
        switch (change.Kind)
        {
            case GitChangeKind.Deleted: yield return new DeploymentQueueItem(change.Path, DeploymentQueueSource.GitSelection, Action: DeploymentQueueAction.Delete); yield break;
            case GitChangeKind.Renamed:
                if (string.IsNullOrWhiteSpace(change.OriginalPath)) throw new InvalidOperationException($"Renamed Git change is missing its original path: {change.Path}");
                yield return new DeploymentQueueItem(change.OriginalPath, DeploymentQueueSource.GitSelection, Action: DeploymentQueueAction.Delete); yield return new DeploymentQueueItem(change.Path, DeploymentQueueSource.GitSelection); yield break;
            case GitChangeKind.Conflicted: throw new InvalidOperationException($"Resolve the Git conflict before deploying: {change.Path}");
            default: yield return new DeploymentQueueItem(change.Path, DeploymentQueueSource.GitSelection); yield break;
        }
    }

    private void NotifyDeploymentQueueChanged() { DryRunPlan = null; OnPropertyChanged(nameof(DeploymentQueueChanges)); OnPropertyChanged(nameof(DeploymentQueueItems)); OnPropertyChanged(nameof(DeploymentQueuePaths)); OnPropertyChanged(nameof(DeploymentQueueCount)); OnPropertyChanged(nameof(HasDeploymentQueueItems)); }
    private void NotifyDryRunChanged() { OnPropertyChanged(nameof(HasDryRunPlan)); OnPropertyChanged(nameof(DryRunUploadCount)); OnPropertyChanged(nameof(DryRunDeleteCount)); OnPropertyChanged(nameof(DryRunHasDestructiveOperations)); }
    private void ClearChanges() { _reviewSession = null; Changes.Clear(); NotifyDeploymentQueueChanged(); }
    private string GetRequiredRepositoryPath() => !string.IsNullOrWhiteSpace(RepositoryPath) ? RepositoryPath : throw new InvalidOperationException("Open a Git repository before running this operation.");
}

public sealed record PendingGitRange(string RepositoryPath, string Branch, string FromHead, string ToHead, IReadOnlyList<DeploymentQueueItem> RequiredItems);
