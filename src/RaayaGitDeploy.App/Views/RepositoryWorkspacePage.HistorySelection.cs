using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private HistorySelectionDraft? _historyDraft;
    private bool _historyDiffOpen;

    private void ResetHistorySelection()
    {
        _historyDraft = null;
        if (HistorySelectionStatus is not null) HistorySelectionStatus.Text = "No commits or files collected.";
    }

    private HistorySelectionDraft CurrentHistoryDraft()
    {
        var context = ViewModel.GetHistoryContext();
        if (_historyDraft is null) _historyDraft = new HistorySelectionDraft(context, ViewModel.HistoryRef);
        if (_historyDraft.Context != context || _historyDraft.Reference != ViewModel.HistoryRef)
        {
            ResetHistorySelection();
            throw new InvalidOperationException("The repository or history reference changed. Collect the files again.");
        }
        return _historyDraft;
    }

    private bool HistorySelectionBusy => ViewModel.IsBusy || _gitMutationInProgress || _serverFormBusy || _deployment.IsExecuting;

    private void HistoryRefPicker_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHistoryRefActions();

    private void UpdateHistoryRefActions()
    {
        if (HistoryRefPicker is null || HistoryBrowseButton is null || HistoryFetchButton is null ||
            HistorySwitchButton is null || HistoryPullButton is null) return;
        var reference = HistoryRefPicker.SelectedItem as string;
        var open = ViewModel.RepositoryPath is not null && !HistorySelectionBusy;
        var isRemote = reference?.StartsWith("refs/remotes/", StringComparison.Ordinal) == true;
        var isCurrent = reference == "HEAD" || reference == "refs/heads/" + ViewModel.BranchName;
        var selectable = reference is not null && ViewModel.HistoryRefs.Contains(reference);
        HistoryBrowseButton.IsEnabled = open && selectable;
        HistoryFetchButton.IsEnabled = open;
        HistorySwitchButton.IsEnabled = open && selectable && !isCurrent;
        HistorySwitchButton.Content = isRemote ? "Track / switch" : "Switch";
        HistoryPullButton.IsEnabled = open && selectable;
        HistoryPullButton.Content = isCurrent ? "Git Pull" : (isRemote ? "Track / switch & pull" : "Switch & pull");
    }

    private async void HistoryFetchRefs_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Fetching all remote branches...")) return;
        var selected = HistoryRefPicker.SelectedItem as string;
        try
        {
            RequiredRepository();
            ResetHistorySelection();
            HistorySyncStatus.Text = "Fetching remote refs...";
            var updater = ((App)Application.Current).Services.GetRequiredService<IGitUpdateService>();
            await ViewModel.FetchHistoryRefsAsync(updater, CancellationToken.None);
            if (ViewModel.ErrorMessage is { } error) throw new InvalidOperationException(error);
            HistoryRefPicker.SelectedItem = selected is not null && ViewModel.HistoryRefs.Contains(selected) ? selected : ViewModel.HistoryRef;
            UpdateHistoryCounts();
            HistorySyncStatus.Text = "Fetched all remotes. Select a branch to browse, switch or pull; working files are unchanged.";
            await ReadQuickGitStatusAsync();
            ShowQuickNotice("Fetch completed. " + (_currentProject?.GitSummary ?? "Remote refs refreshed."), false);
        }
        catch (Exception ex) { HistorySyncStatus.Text = ex.Message; ShowError(ex.Message); }
        finally { EndGitMutation(); UpdateHistoryRefActions(); }
    }

    private async void HistorySwitchRef_Click(object sender, RoutedEventArgs e) => await HistorySwitchOrPullAsync(false);
    private async void HistoryPullRef_Click(object sender, RoutedEventArgs e) => await HistorySwitchOrPullAsync(true);

    private async Task HistorySwitchOrPullAsync(bool pull)
    {
        if (HistoryRefPicker.SelectedItem is not string reference || !TryBeginGitMutation(pull ? "Preparing selected branch and Pull..." : "Checking out selected branch...")) return;
        try
        {
            RequireEmptyReviewQueue();
            RequiredRepository();
            ResetHistorySelection();
            HistorySyncStatus.Text = pull ? "Checking selected branch and upstream..." : "Checking out selected branch...";
            var updater = ((App)Application.Current).Services.GetRequiredService<IGitUpdateService>();
            var switched = await ViewModel.SwitchHistoryRefAsync(updater, reference, pull, CancellationToken.None);
            if (switched is null)
            {
                var error = ViewModel.ErrorMessage ?? "Checkout did not complete.";
                await ViewModel.RefreshCurrentRepositoryAsync(); // reflect the actual branch even if checkout partially succeeded
                throw new InvalidOperationException(error);
            }
            ClearBaselineInput(); _pendingTargetFingerprint = null; ResetProjectFiles();
            var checkoutMessage = switched.Created ? $"Created and checked out {switched.Branch} tracking the selected remote." : $"Checked out {switched.Branch}.";
            if (pull)
            {
                HistorySyncStatus.Text = checkoutMessage + " Pulling fast-forward only...";
                await ViewModel.PullLatestAsync(updater, CancellationToken.None);
                if (ViewModel.ErrorMessage is { } error)
                {
                    await ViewModel.RefreshCurrentRepositoryAsync();
                    throw new InvalidOperationException(checkoutMessage + " Pull did not complete: " + error);
                }
            }
            var activeRef = "refs/heads/" + ViewModel.BranchName;
            HistoryRefPicker.SelectedItem = ViewModel.HistoryRefs.Contains(activeRef) ? activeRef : "HEAD";
            RefreshGitMutationSurface(pull ? ViewModel.ReviewDetail : checkoutMessage);
            UpdateHistoryCounts();
            HistorySyncStatus.Text = pull ? checkoutMessage + " " + ViewModel.ReviewDetail : checkoutMessage;
            await ReadQuickGitStatusAsync();
            ShowQuickNotice(pull ? "Pull completed. " + ViewModel.ReviewDetail : checkoutMessage, false);
        }
        catch (Exception ex) { HistorySyncStatus.Text = ex.Message; ShowError(ex.Message); }
        finally { EndGitMutation(); UpdateHistoryRefActions(); RefreshDeploymentSurface(); }
    }

    private async void BrowseCommitRef_Click(object sender, RoutedEventArgs e)
    {
        if (HistorySelectionBusy || HistoryRefPicker.SelectedItem is not string reference) return;
        try
        {
            ResetHistorySelection();
            await ViewModel.BrowseHistoryRefAsync(reference, CancellationToken.None);
            UpdateHistoryCounts();
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void UpdateHistoryCounts()
    {
        if (HistoryCommitCount is null || HistoryCommitPathsTitle is null || HistoryFileCount is null || CommitsList is null || CommitFilesList is null) return;
        var commit = ViewModel.SelectedCommit;
        HistoryCommitCount.Text = $"{CommitsList.SelectedItems.Count} selected / {ViewModel.Commits.Count} commits";
        HistoryCommitPathsTitle.Text = commit is null ? "Select a commit" : $"{commit.ShortSha} • {ViewModel.CommitChanges.Count} changed paths";
        ToolTipService.SetToolTip(HistoryCommitPathsTitle, commit is null ? "" : $"{commit.Subject}\n{commit.Sha}");
        var count = ChangedPathTree.SelectFiles<GitChange>(CommitFilesList.SelectedItems.OfType<ChangedPathRow>()).Count;
        HistoryFileCount.Text = $"{count} selected";
        RefreshQuickProjectSurface();
    }

    private async void CommitsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistorySelectionBusy || CommitFilesList is null || HistoryCommitPathsTitle is null) return;
        var commit = e.AddedItems.OfType<GitCommitInfo>().LastOrDefault() ??
            CommitsList.SelectedItems.OfType<GitCommitInfo>().LastOrDefault();
        if (commit is null)
        {
            ViewModel.ClearCommitFocus();
            UpdateHistoryCounts();
            return;
        }
        if (ViewModel.SelectedCommit == commit) { UpdateHistoryCounts(); return; }
        CommitFilesList.SelectedItems.Clear();
        CommitsList.IsEnabled = false;
        CommitFilesList.IsEnabled = false;
        _collapsedHistoryPaths.Clear();
        try { await ViewModel.SelectCommitAsync(commit, CancellationToken.None); }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { CommitsList.IsEnabled = true; CommitFilesList.IsEnabled = true; UpdateHistoryCounts(); }
    }

    private void CommitFilesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHistoryCounts();

    private async void HistoryViewDiff_Click(object sender, RoutedEventArgs e)
    {
        var selected = CommitFilesList.SelectedItems.OfType<ChangedPathRow>().Where(row => !row.IsFolder).ToArray();
        if (selected.Length != 1 || CommitFilesList.SelectedItems.Count != 1) { ShowError("Select exactly one changed file to view its diff."); return; }
        await OpenHistoryDiffAsync(selected[0]);
    }

    private async Task OpenHistoryDiffAsync(ChangedPathRow row)
    {
        if (_historyDiffOpen || HistorySelectionBusy || row.IsFolder ||
            row.Files.OfType<GitChange>().SingleOrDefault() is not { } file ||
            ViewModel.SelectedCommit is not { } commit) return;
        if (!ViewModel.CommitChanges.Contains(file) || !CommitsList.SelectedItems.Contains(commit))
        { ShowError("Select a file from the currently displayed commit."); return; }
        _historyDiffOpen = true;
        CommitsList.IsEnabled = false;
        CommitFilesList.IsEnabled = false;
        try
        {
            await ViewModel.SelectCommitFileAsync(file, CancellationToken.None);
            if (ViewModel.SelectedSection != WorkspaceSection.Commits || ViewModel.SelectedCommit != commit || ViewModel.SelectedCommitFile != file || ViewModel.SelectedCommitDiffText is not { } diff)
                return;
            var scroll = new ScrollViewer
            {
                MaxHeight = Math.Max(180, Math.Min(520, ActualHeight - 230)),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                IsTabStop = true,
                Content = new TextBlock { Text = string.IsNullOrEmpty(diff) ? "No textual diff for this commit and file." : diff,
                    FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap, IsTextSelectionEnabled = true }
            };
            var content = new StackPanel { Width = Math.Max(260, Math.Min(840, ActualWidth - 120)), Spacing = 8 };
            content.Children.Add(new TextBlock { Text = $"{commit.Sha}\n{file.Kind} • {file.Path}" +
                (file.OriginalPath is null ? "" : $"\nPrevious path: {file.OriginalPath}"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            content.Children.Add(scroll);
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = $"Commit diff • {commit.ShortSha}", Content = content,
                CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close, MaxWidth = 920 };
            dialog.Opened += (_, _) => scroll.Focus(FocusState.Programmatic);
            dialog.KeyDown += (_, args) =>
            {
                if (args.Key != Windows.System.VirtualKey.Escape) return;
                args.Handled = true;
                dialog.Hide();
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _historyDiffOpen = false;
            CommitsList.IsEnabled = true;
            CommitFilesList.IsEnabled = true;
            CommitFilesList.Focus(FocusState.Programmatic);
        }
    }

    private void HistoryCollectCommits_Click(object sender, RoutedEventArgs e)
    {
        if (HistorySelectionBusy) return;
        try
        {
            var commits = CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
            if (commits.Length == 0) throw new InvalidOperationException("Select one or more commits first.");
            var draft = CurrentHistoryDraft();
            foreach (var commit in commits) draft.AddCommit(commit.Sha);
            HistorySelectionStatus.Text = draft.Summary;
            ShowError(string.Empty);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void HistoryCollectFiles_Click(object sender, RoutedEventArgs e)
    {
        if (HistorySelectionBusy) return;
        try
        {
            var commit = ViewModel.SelectedCommit;
            var files = ChangedPathTree.SelectFiles<GitChange>(CommitFilesList.SelectedItems.OfType<ChangedPathRow>());
            if (commit is null || !CommitsList.SelectedItems.Contains(commit) || files.Count == 0)
                throw new InvalidOperationException("Select a commit and one or more of its changed files first.");
            var draft = CurrentHistoryDraft();
            draft.AddPaths(commit.Sha, files.Select(file => file.Path));
            HistorySelectionStatus.Text = draft.Summary;
            ShowError(string.Empty);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void HistoryClearSelection_Click(object sender, RoutedEventArgs e)
    {
        if (!HistorySelectionBusy) ResetHistorySelection();
    }

    private async void HistoryReviewQueue_Click(object sender, RoutedEventArgs e)
    {
        HistoryQueueFlyout?.Hide();
        if (!TryBeginGitMutation("Reviewing history selection...")) return;
        try
        {
            if (_deployment.Queue.Items.Count != 0)
                throw new InvalidOperationException("Clear the existing Deploy Queue before adding a history selection.");
            var draft = CurrentHistoryDraft();
            if (draft.CommitCount == 0) throw new InvalidOperationException("Collect commits or individual files before review.");
            await _deployment.LoadServersAsync(CancellationToken.None);
            var profile = RequiredDeploymentTarget();
            var fingerprint = ServerTargetIdentity.Fingerprint(profile);
            var requests = draft.Snapshot();
            var preview = await ViewModel.ReviewHistoryDeploymentAsync(draft.Context, requests, CancellationToken.None);
            var uploadCount = preview.Changes.Count(change => change.Kind != GitChangeKind.Deleted);
            var deleteCount = preview.Changes.Count - uploadCount;
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock {
                Text = $"{profile.DisplayName} • {profile.Host}:{profile.Port} • {profile.RemoteRoot}\n{preview.Context.BranchName} @ {preview.Context.HeadSha}\n{preview.CommitCount} commit(s), {uploadCount} upload(s), {deleteCount} delete(s).\nUploads use CURRENT checked-out HEAD files. Review each final path below. The deployed baseline will not advance.",
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            });
            content.Children.Add(new ScrollViewer { MaxHeight = 350,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    Text = string.Join("\n", preview.Changes.Select(change => $"{(change.Kind == GitChangeKind.Deleted ? "DELETE" : "UPLOAD")}  {change.Path}")) } });
            var confirmation = new ContentDialog { XamlRoot = XamlRoot, Title = "Queue reviewed history files?",
                Content = content, PrimaryButtonText = "Queue selected", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            if (ViewModel.HistoryRef != draft.Reference || _deployment.Servers.SelectedProfile != profile)
                throw new InvalidOperationException("The history reference or server changed. Review the selection again.");
            var checkedPreview = await ViewModel.ReviewHistoryDeploymentAsync(draft.Context, requests, CancellationToken.None);
            if (checkedPreview.Context != preview.Context || !checkedPreview.Changes.SequenceEqual(preview.Changes))
                throw new InvalidOperationException("The selected history paths changed. Review again.");
            _deployment.Queue.AddHistorySelection(checkedPreview, fingerprint);
            ResetHistorySelection();
            DeployResultText.Text = $"Queued {checkedPreview.Changes.Count} history operation(s). Run Dry Run, then confirm deployment.";
            RefreshDeploymentSurface();
            NavigateToSection(WorkspaceSection.DeployQueue);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); RefreshDeploymentSurface(); }
    }
}
