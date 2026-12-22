using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private HistorySelectionDraft? _historyDraft;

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

    private async void BrowseCommitRef_Click(object sender, RoutedEventArgs e)
    {
        if (HistorySelectionBusy || HistoryRefPicker.SelectedItem is not string reference) return;
        try
        {
            ResetHistorySelection();
            await ViewModel.BrowseHistoryRefAsync(reference, CancellationToken.None);
            if (HistoryCommitPathsTitle is not null) HistoryCommitPathsTitle.Text = "Changed paths • select a commit";
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async void CommitsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistorySelectionBusy || CommitFilesList is null || HistoryCommitPathsTitle is null) return;
        var commit = e.AddedItems.OfType<GitCommitInfo>().LastOrDefault() ??
            CommitsList.SelectedItems.OfType<GitCommitInfo>().LastOrDefault();
        if (commit is null)
        {
            ViewModel.ClearCommitFocus();
            HistoryCommitPathsTitle.Text = "Changed paths • select a commit";
            return;
        }
        CommitFilesList.SelectedItems.Clear();
        CommitsList.IsEnabled = false;
        CommitFilesList.IsEnabled = false;
        try
        {
            await ViewModel.SelectCommitAsync(commit, CancellationToken.None);
            HistoryCommitPathsTitle.Text = $"Changed paths • {commit.ShortSha}";
        }
        finally { CommitsList.IsEnabled = true; CommitFilesList.IsEnabled = true; }
    }

    private async void CommitFilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistorySelectionBusy) return;
        var file = e.AddedItems.OfType<GitChange>().LastOrDefault() ??
            CommitFilesList.SelectedItems.OfType<GitChange>().LastOrDefault();
        if (file is not null) await ViewModel.SelectCommitFileAsync(file, CancellationToken.None);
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
            var files = CommitFilesList.SelectedItems.OfType<GitChange>().ToArray();
            if (commit is null || !CommitsList.SelectedItems.Contains(commit) || files.Length == 0)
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
            ViewModel.SelectedSection = WorkspaceSection.DeployQueue;
            WorkbenchNavigation.SelectedItem = WorkbenchNavigation.MenuItems.OfType<NavigationViewItem>()
                .First(item => string.Equals(item.Tag as string, nameof(WorkspaceSection.DeployQueue), StringComparison.Ordinal));
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); RefreshDeploymentSurface(); }
    }
}
