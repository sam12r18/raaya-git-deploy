using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private async void HistoryPrepareRetry_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (HistorySelectionBusy || _deployClickInProgress || HistoryList.SelectedItem is not RaayaGitDeploy.Presentation.Deployment.DeploymentHistoryRow row)
                throw new InvalidOperationException("Select a failed deployment first.");
            var entry = row.Entry;
            var root = ViewModel.RepositoryPath;
            if (string.IsNullOrWhiteSpace(root) || !RaayaGitDeploy.Presentation.Deployment.ProjectDeploymentHistory.SameRepository(root, entry.RepositoryPath))
                throw new InvalidOperationException("Open the repository associated with this deployment before preparing a retry.");

            var retryableCount = entry.Items.Count(item =>
                item.Operation.Kind == DeploymentOperationKind.Upload &&
                item.Status is DeploymentItemStatus.Failed or DeploymentItemStatus.Blocked);
            if (retryableCount == 0)
                throw new InvalidOperationException("The selected deployment has no failed or blocked uploads that can be retried safely.");

            var queueVersion = _deployment.Queue.Version;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Prepare deployment retry",
                Content = $"Requeue {retryableCount} failed/blocked upload(s) to {entry.ServerDisplayName}? Successful operations will not be repeated. You must review a new Dry Run before deploying again." + (_deployment.Queue.Items.Count > 0 ? " This replaces the existing queue." : ""),
                PrimaryButtonText = "Prepare retry",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            if (HistorySelectionBusy || _deployClickInProgress || queueVersion != _deployment.Queue.Version || !RaayaGitDeploy.Presentation.Deployment.ProjectDeploymentHistory.SameRepository(root, ViewModel.RepositoryPath))
                throw new InvalidOperationException("Project changed. Select the intended transfer again.");
            _deployment.PrepareRetry(entry, root);
            ResetTransferMonitor();
            RefreshDeploymentSurface();
            HistoryRecoveryText.Text = $"Retry prepared for {_deployment.Queue.Items.Count} failed/blocked upload(s). Review the server and run a new Dry Run before deploying.";
            NavigateToSection(WorkspaceSection.DeployQueue);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void NavigateToSection(WorkspaceSection section)
    {
        // The settings screen is a dedicated project route, opened only by the project gear.
        if (section == WorkspaceSection.ProjectSettings)
        {
            WorkbenchNavigation.SelectedItem = null;
            ViewModel.SelectedSection = section;
            UpdateSectionSurface();
            return;
        }
        if (_projectSettingsOpen) return;
        // Local review and transfer are contextual routes, not parallel top-level destinations.
        if (section is WorkspaceSection.Changes or WorkspaceSection.DeployQueue)
        {
            WorkbenchNavigation.SelectedItem = null;
            ViewModel.SelectedSection = section;
            UpdateSectionSurface();
            // Preserve the server-loading behavior previously triggered by sidebar selection.
            if (section == WorkspaceSection.DeployQueue) _ = LoadDeploymentAsync();
            return;
        }
        var tag = section.ToString();
        var item = WorkbenchNavigation.Items
            .OfType<ListViewItem>()
            .FirstOrDefault(candidate => string.Equals(candidate.Tag?.ToString(), tag, StringComparison.Ordinal));

        if (item is null)
            throw new InvalidOperationException($"Navigation item for {section} is not available.");

        ViewModel.SelectedSection = section;
        WorkbenchNavigation.SelectedItem = item;
        UpdateSectionSurface();
    }
}
