using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using RaayaGitDeploy.Presentation.Workspace;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private bool _gitMutationInProgress;

    private RepositoryCommitWorkflow CommitWorkflow =>
        ((App)Application.Current).Services.GetRequiredService<RepositoryCommitWorkflow>();

    private IReadOnlyList<ChangeItemViewModel> SelectedChanges() =>
        ChangesList.SelectedItems.Cast<ChangeItemViewModel>().ToArray();

    private async void StageSelected_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Staging selected paths...")) return;
        try
        {
            var selected = SelectedChanges().Where(change => change.IsUnstaged).ToArray();
            if (selected.Length == 0)
                throw new InvalidOperationException("Select one or more unstaged paths before staging.");

            await CommitWorkflow.StageAsync(selected, CancellationToken.None);
            RefreshGitMutationSurface($"Staged {selected.Length} selected path(s).");
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            EndGitMutation();
        }
    }

    private async void UnstageSelected_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Unstaging selected paths...")) return;
        try
        {
            var selected = SelectedChanges().Where(change => change.IsStaged).ToArray();
            if (selected.Length == 0)
                throw new InvalidOperationException("Select one or more staged paths before unstaging.");

            await CommitWorkflow.UnstageAsync(selected, CancellationToken.None);
            RefreshGitMutationSurface($"Unstaged {selected.Length} selected path(s).");
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            EndGitMutation();
        }
    }

    private async void CommitStaged_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Creating commit...")) return;
        try
        {
            var message = CommitMessageTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(message))
                throw new InvalidOperationException("Enter a commit message before committing staged changes.");

            var sha = await CommitWorkflow.CommitAsync(message, CancellationToken.None);
            CommitMessageTextBox.Text = string.Empty;
            ChangesList.SelectedItems.Clear();
            RefreshGitMutationSurface($"Commit created: {sha[..Math.Min(8, sha.Length)]}");
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            EndGitMutation();
        }
    }

    private async void PullAndReview_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Pulling and calculating changes from the deployed commit...")) return;
        try
        {
            if (_deployment.Queue.Items.Count != 0 || _deployment.CanDeploy)
                throw new InvalidOperationException("Review or clear the existing deployment queue before pulling. No queued files were changed.");

            var updater = ((App)Application.Current).Services.GetRequiredService<IGitUpdateService>();
            var result = await ViewModel.PullAndReviewAsync(updater, BaseRefTextBox.Text, CancellationToken.None);
            if (result is null)
            {
                GitMutationStatus.Text = "Pull/review did not complete. Refresh and check the error before preparing a deployment.";
                return;
            }

            BaseRefTextBox.Text = ViewModel.BaseRef ?? string.Empty;
            ChangesList.SelectedItems.Clear();
            RefreshGitMutationSurface($"Pending changes: {ViewModel.Changes.Count} path(s). Review and queue only the intended files. Nothing was uploaded.");
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            GitMutationStatus.Text = "Pull/review stopped. No files were uploaded.";
        }
        finally
        {
            EndGitMutation();
            RefreshDeploymentSurface();
        }
    }

    private void SelectAllChanges_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy || _gitMutationInProgress || _deployment.IsExecuting) return;
        ChangesList.SelectAll();
        GitMutationStatus.Text = $"Selected {ChangesList.SelectedItems.Count} path(s). Review before adding to Deploy Queue.";
    }

    private bool TryBeginGitMutation(string status)
    {
        if (_gitMutationInProgress || ViewModel.IsBusy || _deployment.IsExecuting || _serverFormBusy)
        {
            GitMutationStatus.Text = "A Git index/commit operation is already running.";
            return false;
        }

        _gitMutationInProgress = true;
        GitMutationStatus.Text = status;
        return true;
    }

    private void EndGitMutation() => _gitMutationInProgress = false;

    private void RefreshGitMutationSurface(string status)
    {
        GitMutationStatus.Text = status;
        ChangesList.ItemsSource = null;
        ChangesList.ItemsSource = ViewModel.Changes;
        CommitsList.ItemsSource = null;
        CommitsList.ItemsSource = ViewModel.Commits;
    }
}
