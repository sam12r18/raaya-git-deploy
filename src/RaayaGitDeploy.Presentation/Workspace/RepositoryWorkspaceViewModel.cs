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
    private string? _diffTarget;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanQueueReviewedChanges)), NotifyPropertyChangedFor(nameof(CanMutateLocalChanges))]
    private GitReviewMode reviewMode = GitReviewMode.Local;
    [ObservableProperty] private string reviewDetail = "Open a repository to begin.";
    [ObservableProperty] private int localChangeCount;
    public bool CanQueueReviewedChanges => !IsBusy && ReviewMode is GitReviewMode.Pulled or GitReviewMode.Deployed;
    public bool CanMutateLocalChanges => !IsBusy && ReviewMode == GitReviewMode.Local;

    [ObservableProperty] private WorkspaceSection selectedSection = WorkspaceSection.Changes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RepositoryDisplayPath))] private string? repositoryPath;
    [ObservableProperty] private string? branchName;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AbbreviatedHeadSha))] private string? headSha;
    [ObservableProperty] private string? baseRef;
    [ObservableProperty] private string? selectedDiffText;
    [ObservableProperty] private string historyRef = "HEAD";
    [ObservableProperty] private GitHistoryRefStatus? historyRefStatus;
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
    public IReadOnlyList<GitCommitInfo> SelectedHistoryCommits { get; private set; } = [];

    private readonly Dictionary<string, IReadOnlyList<HistoryChangedPathSource>> _historySources = new(StringComparer.Ordinal);
    private GitRepositoryContext? _historySelectionContext;
    private string? _historySelectionRef;
    public GitCommitInfo? SelectedCommitDiffCommit { get; private set; }

    public string RepositoryDisplayPath => string.IsNullOrWhiteSpace(RepositoryPath) ? "No repository selected" : RepositoryPath;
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

    partial void OnHistoryRefChanged(string value) => HistoryRefStatus=null;
    partial void OnSelectedCommitChanged(GitCommitInfo? value) => OnPropertyChanged(nameof(CanCompareFromSelectedCommit));
    partial void OnIsBusyChanged(bool value) { OnPropertyChanged(nameof(CanCompareFromSelectedCommit)); OnPropertyChanged(nameof(CanQueueReviewedChanges)); OnPropertyChanged(nameof(CanMutateLocalChanges)); }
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
            var refStatus=await ReadHistoryRefStatusAsync(context.RootPath,"HEAD",cancellationToken);
            ClearRepositoryState(); SetRepositoryIdentity(context.RootPath); BranchName = context.BranchName; HeadSha = context.HeadSha;
            SetWorkingTreeChanges(changes);
            LocalChangeCount = changes.Count; ReviewMode = GitReviewMode.Local; ReviewDetail = $"Local working tree: {changes.Count} path(s). For committing only, not for deployment.";
            foreach (var reference in refs) HistoryRefs.Add(reference);
            ReplaceHistory(commits,"HEAD",refStatus);
        }, cancellationToken);
    }

    public void ShowDeploymentOverview()
    {
        if (IsBusy) return;
        BeginReview(GitReviewMode.Overview, $"Ready to Fetch or Pull. {LocalChangeCount} local path(s) excluded from deployment review.");
    }

    private void BeginReview(GitReviewMode mode, string detail)
    {
        PendingRange = null; BaseRef = null; _diffTarget = null;
        SelectedDiffText = null; ClearChanges(); ReviewMode = mode; ReviewDetail = detail;
    }

    public async Task FetchReviewAsync(IGitUpdateService updater, CancellationToken token = default)
    {
        var root = GetRequiredRepositoryPath();
        await ExecuteAsync(async () =>
        {
            BeginReview(GitReviewMode.Overview, "Fetching upstream metadata...");
            var fetched = await updater.FetchAsync(root, token);
            var changes = await _repositoryService.GetChangesBetweenAsync(root, fetched.MergeBase, fetched.UpstreamHead, token);
            var context = await _repositoryService.GetContextAsync(root, token);
            if (context.HeadSha != fetched.Head || context.BranchName != fetched.Branch)
                throw new InvalidOperationException("Repository changed during Fetch. Refresh and retry.");
            BranchName = context.BranchName; HeadSha = context.HeadSha;
            BaseRef = fetched.MergeBase; _diffTarget = fetched.UpstreamHead;
            ReviewMode = GitReviewMode.Incoming;
            ReviewDetail = $"Incoming from {fetched.UpstreamRef}: {fetched.Behind} commit(s) behind, {fetched.Ahead} ahead; {changes.Count} path(s). Preview only — Pull to receive files.";
            SetChanges(changes);
        }, token);
    }

    public async Task PullLatestAsync(IGitUpdateService updater, CancellationToken token = default)
    {
        var root = GetRequiredRepositoryPath();
        await ExecuteAsync(async () =>
        {
            BeginReview(GitReviewMode.Overview, "Pulling fast-forward only...");
            var result = await updater.PullInteractiveAsync(root, token);
            var current = await _repositoryService.GetContextAsync(root, token);
            HeadSha = current.HeadSha; BranchName = current.BranchName;
            if (current.HeadSha != result.NewHead || current.BranchName != result.Branch)
                throw new InvalidOperationException("Repository changed during Pull. Refresh and retry.");
            var changes = await _repositoryService.GetChangesBetweenAsync(root, result.OldHead, result.NewHead, token);
            var local = await _repositoryService.GetWorkingTreeChangesAsync(root, token);
            var commits = await _repositoryService.GetRecentCommitsAsync(root, RecentCommitLimit, token);
            var refs = await _repositoryService.GetHistoryRefsAsync(root, token);
            var refStatus=await ReadHistoryRefStatusAsync(root,"HEAD",token);
            if (current != await _repositoryService.GetContextAsync(root, token))
                throw new InvalidOperationException("Repository changed during review. Refresh and retry.");
            LocalChangeCount = local.Count; ClearCommitSelection(); Commits.Clear(); HistoryRefs.Clear(); HistoryRefs.Add("HEAD"); HistoryRef = "HEAD";
            foreach (var reference in refs) HistoryRefs.Add(reference);
            ReplaceHistory(commits,"HEAD",refStatus);
            BaseRef = result.OldHead; _diffTarget = result.NewHead;
            ReviewMode = GitReviewMode.Pulled;
            ReviewDetail = $"Received {changes.Count} committed path(s); {LocalChangeCount} local path(s) excluded. For all undeployed changes, compare a registered deployed SHA.";
            SetChanges(changes);
            PendingRange = new PendingGitRange(root, result.Branch, result.OldHead, result.NewHead, changes.SelectMany(ToDeploymentQueueItems).ToArray(), false);
        }, token);
    }

    public async Task ReviewDeployedAsync(string deployedSha, bool registered, CancellationToken token = default)
    {
        var root = GetRequiredRepositoryPath();
        await ExecuteAsync(async () =>
        {
            BeginReview(GitReviewMode.Overview, "Comparing with deployed commit...");
            var sha = deployedSha.Trim();
            if (sha.Length is not (40 or 64) || !sha.All(Uri.IsHexDigit))
                throw new InvalidOperationException("Enter the full SHA actually deployed on the selected target.");
            var context = await _repositoryService.GetContextAsync(root, token);
            if (!await _repositoryService.IsAncestorAsync(root, sha, context.HeadSha, token))
                throw new InvalidOperationException("The deployed SHA is not an ancestor of the current HEAD.");
            var changes = await _repositoryService.GetChangesBetweenAsync(root, sha, context.HeadSha, token);
            if (context != await _repositoryService.GetContextAsync(root, token))
                throw new InvalidOperationException("Repository changed during comparison. Refresh and retry.");
            HeadSha = context.HeadSha; BranchName = context.BranchName;
            BaseRef = sha; _diffTarget = context.HeadSha; ReviewMode = GitReviewMode.Deployed;
            ReviewDetail = $"Deployment comparison: {changes.Count} committed path(s). " + (registered ? "Registered baseline; advances only after complete verified transfer." : "Unregistered baseline; will not advance automatically.");
            SetChanges(changes);
            PendingRange = new PendingGitRange(root, context.BranchName, sha, context.HeadSha, changes.SelectMany(ToDeploymentQueueItems).ToArray(), registered);
        }, token);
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
            SetRepositoryIdentity(current.RootPath);
            BranchName = current.BranchName;
            HeadSha = current.HeadSha;
            BaseRef = fromHead;
            ReviewMode = GitReviewMode.Deployed; ReviewDetail = "Committed changes since the deployed version."; _diffTarget = current.HeadSha;
            SetChanges(changes);
            PendingRange = new PendingGitRange(current.RootPath, current.BranchName, fromHead, current.HeadSha, changes.SelectMany(ToDeploymentQueueItems).ToArray());
            foreach (var reference in refs) HistoryRefs.Add(reference);
            foreach (var commit in commits) Commits.Add(commit);
            result = update;
        }, cancellationToken);
        return result;
    }

    // Read-only UI predicates may run synchronously while repository identity is being replaced.
    public bool HasCompleteRepositoryContext => !string.IsNullOrWhiteSpace(RepositoryPath) &&
        BranchName is not null && HeadSha is not null;

    public GitRepositoryContext GetHistoryContext() => new(GetRequiredRepositoryPath(),
        BranchName ?? throw new InvalidOperationException("Open a Git branch first."),
        HeadSha ?? throw new InvalidOperationException("Open a Git commit first."));

    public Task<HistoryDeploymentPreview> ReviewHistoryDeploymentAsync(
        GitRepositoryContext expected, IReadOnlyList<HistoryCommitSelection> selections, CancellationToken token = default, bool directUpload = false)
    {
        if (expected != GetHistoryContext())
            throw new InvalidOperationException("The history selection belongs to a different repository or HEAD.");
        return new HistoryDeploymentSelection(_repositoryService).ReviewAsync(expected, selections, token, directUpload);
    }

    public async Task<HistoryDeploymentPreview> ReviewCurrentUploadAsync(IReadOnlyList<ChangeItemViewModel> items, CancellationToken token)
    {
        if (!CanQueueReviewedChanges || PendingRange is not { } range || items.Count == 0 ||
            items.Any(item => !Changes.Contains(item)))
            throw new InvalidOperationException("Pull or compare committed changes and select files first.");
        var context = GetHistoryContext();
        if (range.ToHead != context.HeadSha || range.Branch != context.BranchName ||
            await _repositoryService.GetContextAsync(context.RootPath, token) != context)
            throw new InvalidOperationException("HEAD changed. Refresh the review.");
        var tree = (await _repositoryService.GetTreeEntriesAsync(context.RootPath, context.HeadSha, token)).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var changes = items.SelectMany(item => item.Kind == GitChangeKind.Renamed && item.OriginalPath is not null
            ? new[] { new GitChange(item.OriginalPath, GitChangeKind.Deleted), new GitChange(item.Path, GitChangeKind.Modified) }
            : new[] { new GitChange(item.Path, item.Kind == GitChangeKind.Deleted ? GitChangeKind.Deleted : GitChangeKind.Modified) }).Distinct().ToArray();
        foreach (var change in changes.Where(change => change.Kind != GitChangeKind.Deleted))
            if (!tree.TryGetValue(change.Path, out var entry) || !entry.IsRegularFile)
                throw new InvalidOperationException($"Only regular committed files can be uploaded: {change.Path}.");
        return new HistoryDeploymentPreview(context, changes, 0);
    }

    public void ClearCommitFocus() { if (!IsBusy) ClearCommitSelection(); }

    /// <summary>Fetch every configured remote and refresh the history selector without changing the working tree or review range.</summary>
    public async Task FetchHistoryRefsAsync(IGitUpdateService updater, CancellationToken token = default)
    {
        var root = GetRequiredRepositoryPath();
        await ExecuteAsync(async () =>
        {
            var before = await _repositoryService.GetContextAsync(root, token);
            await updater.FetchHistoryRefsAsync(root, token);
            var refs = await _repositoryService.GetHistoryRefsAsync(root, token);
            var reference = refs.Contains(HistoryRef) ? HistoryRef : "HEAD";
            var commits = await _repositoryService.GetRecentCommitsForRefAsync(root, reference, RecentCommitLimit, token);
            var refStatus=await ReadHistoryRefStatusAsync(root,reference,token);
            if (before != await _repositoryService.GetContextAsync(root, token))
                throw new InvalidOperationException("Repository changed during Fetch. Refresh before continuing.");
            ClearCommitSelection();
            HistoryRefs.Clear(); HistoryRefs.Add("HEAD");
            foreach (var item in refs) if (item != "HEAD") HistoryRefs.Add(item);
            ReplaceHistory(commits,reference,refStatus);
        }, token);
    }

    /// <summary>Switch an explicitly selected branch, then refresh both history and the current working tree.</summary>
    public async Task<GitBranchSwitchResult?> SwitchHistoryRefAsync(IGitUpdateService updater, string reference, bool requireUpstream, CancellationToken token = default)
    {
        var root = GetRequiredRepositoryPath();
        if (!HistoryRefs.Contains(reference)) throw new InvalidOperationException("Select a repository ref from the branch list.");
        GitBranchSwitchResult? completed = null;
        await ExecuteAsync(async () =>
        {
            var result = await updater.SwitchHistoryRefAsync(root, reference, requireUpstream, token);
            BranchName = result.Branch; HeadSha = result.Head;
            BeginReview(GitReviewMode.Overview, "Refreshing the checked-out branch...");
            ClearCommitSelection(); Commits.Clear(); HistoryRefs.Clear(); HistoryRefs.Add("HEAD"); HistoryRef = "HEAD";
            var context = await _repositoryService.GetContextAsync(root, token);
            if (context.BranchName != result.Branch || context.HeadSha != result.Head)
                throw new InvalidOperationException("Repository changed during checkout. Refresh before continuing.");
            var changes = await _repositoryService.GetWorkingTreeChangesAsync(root, token);
            var commits = await _repositoryService.GetRecentCommitsAsync(root, RecentCommitLimit, token);
            var refs = await _repositoryService.GetHistoryRefsAsync(root, token);
            var refStatus=await ReadHistoryRefStatusAsync(root,"HEAD",token);
            if (context != await _repositoryService.GetContextAsync(root, token))
                throw new InvalidOperationException("Repository changed while refreshing checkout.");
            SetWorkingTreeChanges(changes); LocalChangeCount = changes.Count; ReviewMode = GitReviewMode.Local;
            ReviewDetail = $"Checked out {result.Branch}; {changes.Count} local path(s) are not deployment changes.";
            foreach (var item in refs) if (item != "HEAD") HistoryRefs.Add(item);
            ReplaceHistory(commits,"HEAD",refStatus);
            completed = result;
        }, token);
        return completed;
    }

    public async Task BrowseHistoryRefAsync(string reference, CancellationToken cancellationToken = default)
    {
        var root = GetRequiredRepositoryPath();
        if (!HistoryRefs.Contains(reference)) throw new InvalidOperationException("Select a repository ref from the branch list.");
        var expected=GetHistoryContext();
        await ExecuteAsync(async () =>
        {
            if(await _repositoryService.GetContextAsync(root,cancellationToken)!=expected)
                throw new InvalidOperationException("Repository changed before browsing. Refresh and retry.");
            var commits = await _repositoryService.GetRecentCommitsForRefAsync(root, reference, RecentCommitLimit, cancellationToken);
            var refStatus=await ReadHistoryRefStatusAsync(root,reference,cancellationToken);
            if(await _repositoryService.GetContextAsync(root,cancellationToken)!=expected||GetHistoryContext()!=expected)
                throw new InvalidOperationException("Repository changed while browsing. Refresh and retry.");
            ReplaceHistory(commits,reference,refStatus);
        }, cancellationToken);
    }

    private async Task<GitHistoryRefStatus?> ReadHistoryRefStatusAsync(string root,string reference,CancellationToken token)
    {
        try{return await _repositoryService.GetHistoryRefStatusAsync(root,reference,RecentCommitLimit,token);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch{return new(reference,null,null,null,null,[],"Local/remote comparison unavailable; incoming status unknown.");}
    }

    private void ReplaceHistory(IReadOnlyList<GitCommitInfo> commits,string reference,GitHistoryRefStatus? status)
    {
        if(status?.RefHead is {} expectedHead&&commits.Count>0&&!string.Equals(commits[0].Sha,expectedHead,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected ref changed while loading history. Browse it again.");
        ClearCommitSelection();Commits.Clear();
        var incoming=status?.IncomingCommitShas.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownLocal=status?.KnownLocalCommitShas?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var localRef=reference=="HEAD"||reference.StartsWith("refs/heads/",StringComparison.Ordinal);
        // Only local refs and commits proven against the corresponding local branch get a local band.
        // Old service implementations may supply a complete incoming set without the local list.
        var completeIncoming=status?.IsCompared==true&&status.Behind==incoming?.Count;
        foreach(var commit in commits)
        {
            var presence=localRef?CommitHistoryPresence.Local:
                status?.IsCompared!=true?CommitHistoryPresence.Unknown:
                incoming?.Contains(commit.Sha)==true?CommitHistoryPresence.Incoming:
                knownLocal?.Contains(commit.Sha)==true||(knownLocal is null&&completeIncoming)?CommitHistoryPresence.Local:
                CommitHistoryPresence.Unknown;
            Commits.Add(commit with{IsIncoming=presence==CommitHistoryPresence.Incoming,HistoryPresence=presence});
        }
        HistoryRef=reference;HistoryRefStatus=status;
    }

    public Task SelectCommitAsync(GitCommitInfo commit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        return SelectCommitsAsync([commit], cancellationToken);
    }

    /// <summary>Load the full selection atomically; the tree contains one row per exact Git path.</summary>
    public async Task SelectCommitsAsync(IEnumerable<GitCommitInfo> commits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commits);
        if (IsBusy) return;
        var requested = commits.Select(commit => commit.Sha).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ClearCommitSelection();
        if (requested.Count == 0) return;
        var context = GetHistoryContext();
        var reference = HistoryRef;
        var selected = Commits.Where(commit => requested.Contains(commit.Sha)).DistinctBy(commit => commit.Sha, StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length != requested.Count)
            throw new InvalidOperationException("The selected commits are no longer in the displayed history.");
        await ExecuteAsync(async () =>
        {
            var sources = new Dictionary<string, List<HistoryChangedPathSource>>(StringComparer.Ordinal);
            foreach (var commit in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var changes = await _repositoryService.GetCommitChangesAsync(context.RootPath, commit.Sha, cancellationToken);
                foreach (var change in changes)
                {
                    if (!sources.TryGetValue(change.Path, out var list)) sources.Add(change.Path, list = []);
                    list.Add(new HistoryChangedPathSource(commit, change));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (context != GetHistoryContext() || reference != HistoryRef || selected.Any(commit => !Commits.Contains(commit)))
                throw new InvalidOperationException("History changed while loading the selected commits. Select them again.");

            _historySelectionContext = context;
            _historySelectionRef = reference;
            SelectedHistoryCommits = selected;
            foreach (var (path, list) in sources) _historySources.Add(path, list.Distinct().ToArray());
            SelectedCommit = selected.Length == 1 ? selected[0] : null;
            // Keep the representative for the existing tree only. All operations use provenance below.
            foreach (var (_, list) in _historySources) CommitChanges.Add(list[0].Change);
        }, cancellationToken);
    }

    public bool HistorySelectionMatches(IEnumerable<GitCommitInfo> commits)
    {
        var ids = commits.Select(commit => commit.Sha).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ids.Count == SelectedHistoryCommits.Count &&
            ids.SetEquals(SelectedHistoryCommits.Select(commit => commit.Sha)) &&
            (ids.Count == 0 || HistorySnapshotIsCurrent());
    }

    private bool HistorySnapshotIsCurrent() => _historySelectionContext is not null && HasCompleteRepositoryContext &&
        _historySelectionContext == GetHistoryContext() && _historySelectionRef == HistoryRef &&
        SelectedHistoryCommits.All(Commits.Contains);

    public IReadOnlyList<HistoryChangedPathSource> ResolveHistoryChanges(string path) =>
        HistorySnapshotIsCurrent() && _historySources.TryGetValue(path, out var sources) ? sources : [];

    public string HistoryPathKind(GitChange change)
    {
        var sources = ResolveHistoryChanges(change.Path);
        var count = sources.Select(source => source.Commit.Sha).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return count > 1 ? $"{count} commits" : sources.Count > 1 ? "Multiple changes" : change.Kind.ToString();
    }

    public GitChangeKind HistoryPathVisualKind(GitChange change)
    {
        var distinct=ResolveHistoryChanges(change.Path).Select(source=>source.Change.Kind).Distinct().ToArray();
        return distinct.Length==1?distinct[0]:distinct.Length==0?change.Kind:GitChangeKind.Modified;
    }

    public string HistoryPathTooltip(GitChange change)
    {
        var sources = ResolveHistoryChanges(change.Path);
        return change.Path + (sources.Count == 0 ? "" : Environment.NewLine +
            string.Join(Environment.NewLine, sources.Select(source => source.Label)));
    }

    /// <summary>Every selected path contributes its change in every originating commit to the existing HEAD planner.</summary>
    public IReadOnlyList<HistoryCommitSelection> BuildHistoryFileSelections(IEnumerable<GitChange> files)
    {
        if (!HistorySnapshotIsCurrent()) throw new InvalidOperationException("History changed. Select changed paths again.");
        var selectedFiles = files.Distinct().ToArray();
        if (selectedFiles.Length == 0 || selectedFiles.Any(file => !CommitChanges.Contains(file)))
            throw new InvalidOperationException("Select changed files or folders from the current commit selection.");
        return selectedFiles.SelectMany(file => ResolveHistoryChanges(file.Path))
            .GroupBy(source => source.Commit.Sha, StringComparer.OrdinalIgnoreCase)
            .Select(group => new HistoryCommitSelection(group.Key, group.Select(source => source.Change.Path).Distinct(StringComparer.Ordinal).ToArray()))
            .ToArray();
    }

    public Task CompareFromSelectedCommitAsync(CancellationToken cancellationToken = default)
    { var commit = SelectedCommit ?? throw new InvalidOperationException("Select a commit before comparing pending changes."); SelectedSection = WorkspaceSection.Changes; return CompareSinceAsync(commit.Sha, cancellationToken); }

    public void SelectAllPendingForDeployment() { foreach (var item in Changes) item.IsSelectedForDeployment = true; NotifyDeploymentQueueChanged(); }
    public void ClearDeploymentSelection() { foreach (var item in Changes) item.IsSelectedForDeployment = false; NotifyDeploymentQueueChanged(); }

    public async Task SelectCommitFileAsync(GitChange file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ClearCommitDiff();
        var sources = ResolveHistoryChanges(file.Path);
        if (!CommitChanges.Contains(file) || sources.Count != 1)
            throw new InvalidOperationException("Select a changed file and its exact originating commit to load a diff.");
        await SelectCommitFileAsync(sources[0].Commit, sources[0].Change, cancellationToken);
    }

    public async Task SelectCommitFileAsync(GitCommitInfo commit, GitChange file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit); ArgumentNullException.ThrowIfNull(file);
        if (IsBusy) return;
        ClearCommitDiff();
        var path = GetRequiredRepositoryPath();
        var source = new HistoryChangedPathSource(commit, file);
        if (!ResolveHistoryChanges(file.Path).Contains(source))
            throw new InvalidOperationException("Select a changed file and its exact originating commit to load a diff.");
        var selection = SelectedHistoryCommits;
        await ExecuteAsync(async () =>
        {
            var diff = await _repositoryService.GetCommitChangeDiffAsync(path, commit.Sha, file, cancellationToken);
            if (!ReferenceEquals(selection, SelectedHistoryCommits) || !ResolveHistoryChanges(file.Path).Contains(source))
                throw new InvalidOperationException("The selected commit or file changed while loading the diff.");
            SelectedCommitDiffText = diff;
            SelectedCommitFile = file;
            SelectedCommitDiffCommit = commit;
        }, cancellationToken);
    }

    public async Task<GitCommitFilePreview> GetSelectedCommitFilePreviewAsync(GitCommitInfo commit, GitChange file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(file);
        if (IsBusy) throw new InvalidOperationException("Wait for the current Git operation to finish.");
        var root = GetRequiredRepositoryPath();
        var source = new HistoryChangedPathSource(commit, file);
        if (!ResolveHistoryChanges(file.Path).Contains(source))
            throw new InvalidOperationException("Select a changed file and its exact originating commit to view the full file.");
        var selection = SelectedHistoryCommits;
        var reference = HistoryRef;
        var preview = await _repositoryService.GetCommitFilePreviewAsync(root, commit.Sha, file, MaxTextPreviewBytes, cancellationToken);
        if (RepositoryPath != root || HistoryRef != reference ||
            !ReferenceEquals(selection, SelectedHistoryCommits) || !ResolveHistoryChanges(file.Path).Contains(source))
            throw new InvalidOperationException("The selected commit or file changed while loading its content.");
        return preview;
    }

    public async Task CompareSinceAsync(string baseRef, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseRef); var path = GetRequiredRepositoryPath(); var normalized = baseRef.Trim();
        await ExecuteAsync(async () => { BaseRef = null; PendingRange = null; SelectedDiffText = null; ClearChanges(); var changes = await _repositoryService.GetChangesSinceAsync(path, new GitComparisonRequest(normalized), cancellationToken); BaseRef = normalized; _diffTarget = null; ReviewMode = GitReviewMode.CommitComparison; ReviewDetail = "Historical comparison only. Compare the deployed SHA to prepare a deployment."; SetChanges(changes); }, cancellationToken);
    }

    public async Task LoadDiffAsync(ChangeItemViewModel item, CancellationToken cancellationToken = default)
    { ArgumentNullException.ThrowIfNull(item); var path = GetRequiredRepositoryPath(); await ExecuteAsync(async () => { SelectedDiffText = null; SelectedDiffText = _diffTarget is not null && BaseRef is not null ? await _repositoryService.GetDiffBetweenAsync(path, BaseRef, _diffTarget, item.Path, cancellationToken) : await _repositoryService.GetDiffAsync(path, item.Path, BaseRef, MaxTextPreviewBytes, cancellationToken); }, cancellationToken); }

    private async Task ExecuteAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        // ObservableProperty setters synchronously notify UI observers. Include
        // setup in the protected region so even a failed observer releases busy.
        try
        {
            IsBusy = true;
            ErrorMessage = null;
            await operation();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) { ErrorMessage = exception.Message; }
        finally { IsBusy = false; }
    }

    // A transient null identity is a project switch to the desktop loading gate.
    // Refreshing or pulling the same checkout must not reset project-scoped state.
    private void SetRepositoryIdentity(string root)
    {
        if (!string.Equals(RepositoryPath, root, StringComparison.OrdinalIgnoreCase)) RepositoryPath = root;
    }

    private void ClearRepositoryState()
    {
        // Collection and property change handlers inspect commit provenance immediately.
        // Invalidate it before exposing a transient branch/HEAD or empty commit list.
        ClearCommitSelection();
        _diffTarget = null; PendingRange = null; BranchName = null; HeadSha = null; BaseRef = null;
        SelectedDiffText = null; DryRunPlan = null; ClearChanges(); Commits.Clear();
        HistoryRefs.Clear(); HistoryRefs.Add("HEAD"); HistoryRef = "HEAD"; HistoryRefStatus=null;
    }
    private void ClearCommitDiff() { SelectedCommitFile = null; SelectedCommitDiffText = null; SelectedCommitDiffCommit = null; }
    private void ClearCommitSelection()
    {
        _historySelectionContext = null;
        _historySelectionRef = null;
        SelectedHistoryCommits = [];
        _historySources.Clear();
        SelectedCommit = null;
        ClearCommitDiff();
        CommitChanges.Clear();
    }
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

public sealed record PendingGitRange(string RepositoryPath, string Branch, string FromHead, string ToHead, IReadOnlyList<DeploymentQueueItem> RequiredItems, bool CanAdvanceBaseline = true);
