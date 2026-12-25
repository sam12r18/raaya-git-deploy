using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Workspace;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private bool _gitMutationInProgress;
    private string? _pendingTargetFingerprint;

    private RepositoryCommitWorkflow CommitWorkflow =>
        ((App)Application.Current).Services.GetRequiredService<RepositoryCommitWorkflow>();

    private IReadOnlyList<ChangeItemViewModel> SelectedChanges() =>
        ChangedPathTree.SelectFiles<ChangeItemViewModel>(ChangesList.SelectedItems.OfType<ChangedPathRow>());

    private async void StageSelected_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanMutateLocalChanges) return;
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
        if (!ViewModel.CanMutateLocalChanges) return;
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
        if (!ViewModel.CanMutateLocalChanges) return;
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
            await ReadQuickGitStatusAsync();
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

    private string RequiredRepository() => ViewModel.RepositoryPath
        ?? throw new InvalidOperationException("Open a repository first.");

    private ServerProfile RequiredDeploymentTarget() => _deployment.Servers.SelectedProfile
        ?? throw new InvalidOperationException("Select the intended server profile in Servers first.");

    private async void LoadDeployedBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Looking up the recorded deployed commit...")) return;
        try
        {
            var root = RequiredRepository();
            var profile = RequiredDeploymentTarget();
            var baselineService = ((App)Application.Current).Services.GetRequiredService<DeploymentBaselineService>();
            var baseline = await baselineService.GetLastForTargetAsync(root, profile, CancellationToken.None);
            if (_deployment.Servers.SelectedProfile != profile || ViewModel.RepositoryPath != root)
                throw new InvalidOperationException("Repository or server changed. Load the baseline again.");
            if (baseline is null)
            {
                DeploymentBaselineStatus.Text = "No verified baseline for this exact target. Enter the full SHA known to be deployed, then register it explicitly.";
                return;
            }
            BaseRefTextBox.Text = baseline.ToHead!;
            DeploymentBaselineStatus.Text = $"Recorded deployed commit: {baseline.ToHead} • {profile.DisplayName}";
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); }
    }

    private async void MarkDeployedBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Reviewing the deployed baseline...")) return;
        try
        {
            if (_deployment.Queue.Items.Count != 0)
                throw new InvalidOperationException("Clear the deployment queue before registering a deployed baseline. This does not delete remote files.");
            var root = RequiredRepository();
            var profile = RequiredDeploymentTarget();
            var sha = BaseRefTextBox.Text.Trim();
            if (sha.Length is not (40 or 64) || !sha.All(Uri.IsHexDigit))
                throw new InvalidOperationException("Enter the full SHA that you have actually deployed.");
            var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = "Register the already-deployed commit?",
                Content = $"Target: {profile.DisplayName} • {profile.Host}:{profile.Port} • {profile.RemoteRoot}\nCommit: {sha}\nOnly confirm if the host really matches this version. No remote file will be uploaded or deleted.",
                PrimaryButtonText = "Register baseline", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            if (_deployment.Servers.SelectedProfile != profile || ViewModel.RepositoryPath != root)
                throw new InvalidOperationException("Repository or server changed. Review again.");
            var onboarding = ((App)Application.Current).Services.GetRequiredService<DeploymentBaselineOnboardingService>();
            var entry = await onboarding.MarkRecentCommitAsync(root, profile, sha, CancellationToken.None);
            if (_deployment.Servers.SelectedProfile != profile || ViewModel.RepositoryPath != root) return;
            BaseRefTextBox.Text = entry.ToHead!;
            DeploymentBaselineStatus.Text = $"Recorded deployed commit: {entry.ToHead} • {profile.DisplayName}";
            await LoadHistoryAsync();
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); }
    }

    private void RequireEmptyReviewQueue()
    {
        if (_deployment.Queue.Items.Count != 0 || _deployment.CanDeploy)
            throw new InvalidOperationException("Clear or finish the existing deployment queue before changing the Git review.");
    }

    private async void Fetch_Click(object sender, RoutedEventArgs e) =>
        await ChangeGitReviewAsync("Fetching...", async () =>
        {
            await ViewModel.FetchReviewAsync(((App)Application.Current).Services.GetRequiredService<IGitUpdateService>());
        });

    private async void Pull_Click(object sender, RoutedEventArgs e) =>
        await ChangeGitReviewAsync("Pulling fast-forward only...", async () =>
        {
            await ViewModel.PullLatestAsync(((App)Application.Current).Services.GetRequiredService<IGitUpdateService>());
        });

    private async void LocalChanges_Click(object sender, RoutedEventArgs e)
    {
        if (GitMutationBlockReason() is null) ShowChangesReviewHome();
        await ChangeGitReviewAsync("Loading local changes...", () => ViewModel.RefreshCurrentRepositoryAsync());
    }

    private async void Compare_Click(object sender, RoutedEventArgs e) =>
        await ChangeGitReviewAsync("Comparing committed files...", async () =>
        {
            var root = RequiredRepository();
            var profile = RequiredDeploymentTarget();
            var stored = await ((App)Application.Current).Services.GetRequiredService<DeploymentBaselineService>().GetLastForTargetAsync(root, profile, CancellationToken.None);
            var sha = string.IsNullOrWhiteSpace(BaseRefTextBox.Text) ? stored?.ToHead : BaseRefTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(sha)) throw new InvalidOperationException("Enter or register the known deployed commit.");
            if (_deployment.Servers.SelectedProfile != profile || ViewModel.RepositoryPath != root) throw new InvalidOperationException("Repository or target changed.");
            await ViewModel.ReviewDeployedAsync(sha, string.Equals(stored?.ToHead, sha, StringComparison.OrdinalIgnoreCase));
            if (ViewModel.ErrorMessage is null && ViewModel.PendingRange is not null)
            {
                _pendingTargetFingerprint = ServerTargetIdentity.Fingerprint(profile);
                BaseRefTextBox.Text = sha;
                ChangesBaselineExpander.IsExpanded = false;
            }
        });

    private async Task ChangeGitReviewAsync(string status, Func<Task> action)
    {
        if (!TryBeginGitMutation(status)) return;
        try
        {
            RequireEmptyReviewQueue();
            RequiredRepository();
            _pendingTargetFingerprint = null;
            ChangesList.SelectedItems.Clear();
            await action();
            RefreshGitMutationSurface(ViewModel.ErrorMessage ?? ViewModel.ReviewDetail);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); RefreshDeploymentSurface(); }
    }

    private async void PullAndReview_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Pulling and calculating changes from the deployed commit...")) return;
        try
        {
            if (_deployment.Queue.Items.Count != 0 || _deployment.CanDeploy)
                throw new InvalidOperationException("Review or clear the existing deployment queue before pulling. No queued files were changed.");

            var services = ((App)Application.Current).Services;
            var root = RequiredRepository();
            var profile = RequiredDeploymentTarget();
            var sha = BaseRefTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(sha))
            {
                var stored = await services.GetRequiredService<DeploymentBaselineService>()
                    .GetLastForTargetAsync(root, profile, CancellationToken.None);
                if (stored?.ToHead is null) throw new InvalidOperationException("No recorded baseline for this target. Register the known deployed commit first.");
                sha = stored.ToHead;
            }
            if (_deployment.Servers.SelectedProfile != profile || ViewModel.RepositoryPath != root)
                throw new InvalidOperationException("Repository or server changed. Review again.");
            var updater = services.GetRequiredService<IGitUpdateService>();
            var result = await ViewModel.PullAndReviewAsync(updater, sha, CancellationToken.None);
            if (result is null)
            {
                GitMutationStatus.Text = "Pull/review did not complete. Refresh and check the error before preparing a deployment.";
                return;
            }

            _pendingTargetFingerprint = ServerTargetIdentity.Fingerprint(profile);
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
        GitMutationStatus.Text = $"Selected {ChangesList.SelectedItems.Count} row(s). Review before taking action.";
    }

    private string? GitMutationBlockReason()
    {
        if (_projectInitializing) return "The project is still loading. Wait for it to finish.";
        if (_gitMutationInProgress) return "Another Git or project operation is already running.";
        if (_historyBrowsing || _historySelectionLoading) return "Commit history is still loading. Wait for it to finish.";
        if (ViewModel.IsBusy) return "The repository is busy reading or changing Git data. Wait for it to finish.";
        if (_deployment.IsExecuting) return "A deployment is running. Stop it or wait for it to finish.";
        if (_serverFormBusy) return "Server settings are being processed. Wait for them to finish.";
        return null;
    }

    private void ReportGitMutationSetupError(Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Git operation UI setup failed: {0}", exception.GetType().Name);
        if (GitMutationStatus is not null) GitMutationStatus.Text = exception.Message;
        if (HistorySyncStatus is not null) HistorySyncStatus.Text = exception.Message;
        ShowError(exception.Message);
    }

    private bool TryBeginGitMutation(string status)
    {
        if (GitMutationBlockReason() is {} blocked)
        {
            GitMutationStatus.Text = blocked;
            if(HistorySyncStatus is not null)HistorySyncStatus.Text = blocked;
            return false;
        }

        _gitMutationInProgress = true;
        try
        {
            HideQuickOperationDetails();
            UpdateHistoryRefActions();
            GitMutationStatus.Text = status;
            if(HistorySyncStatus is not null)HistorySyncStatus.Text = status;
            if(QuickOperationProgress is not null){QuickOperationProgress.Visibility=Visibility.Visible;QuickOperationProgress.IsIndeterminate=true;}
            RefreshQuickProjectSurface();
            return true;
        }
        catch(Exception ex)
        {
            // Callers enter their try/finally only on success. Never retain the
            // gate if a synchronous dependency-property/UI callback fails here.
            EndGitMutation();
            ReportGitMutationSetupError(ex);
            return false;
        }
    }

    private void EndGitMutation()
    {
        _gitMutationInProgress = false;
        try
        {
            UpdateHistoryRefActions();
            if(QuickOperationProgress is not null)QuickOperationProgress.Visibility=Visibility.Collapsed;
            HideQuickOperationDetails();
            RefreshQuickProjectSurface();
        }
        catch(Exception ex) { ReportGitMutationSetupError(ex); }
    }

    private void UpdateChangesModeSurface()
    {
        var local = ViewModel.ReviewMode == GitReviewMode.Local;
        var deploy = ViewModel.ReviewMode is GitReviewMode.Pulled or GitReviewMode.Deployed;
        ChangesLocalActions.Visibility = ChangesLocalCommitPane.Visibility =
            local ? Visibility.Visible : Visibility.Collapsed;
        ChangesDeploymentActions.Visibility = deploy ? Visibility.Visible : Visibility.Collapsed;
        ChangesReadOnlyHint.Visibility = !local && !deploy ? Visibility.Visible : Visibility.Collapsed;
        ChangesModeText.Text = ViewModel.ReviewMode switch
        {
            GitReviewMode.Local => "Working tree",
            GitReviewMode.Pulled => "Pulled changes",
            GitReviewMode.Deployed => "Deployed comparison",
            GitReviewMode.Incoming => "Incoming preview",
            GitReviewMode.CommitComparison => "Historical preview",
            _ => "Review overview"
        };
    }

    private void RefreshGitMutationSurface(string status)
    {
        GitMutationStatus.Text = status;
        RefreshChangedPathTree(ChangesList);
        CommitsList.ItemsSource = null;
        CommitsList.ItemsSource = ViewModel.Commits;
    }
}
