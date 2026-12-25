using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly ProjectDeploymentHistoryScope _projectHistory = new();
    private bool _projectInitializing;

    private void ResetProjectDeploymentSurface()
    {
        if (!_projectHistory.SelectProject(ViewModel.RepositoryPath)) return;
        _projectInitializing = ViewModel.RepositoryPath is not null;
        ResetProjectHeaderIcon();
        ResetTestConsoleForProject();
        _deployment.Servers.ConfigureProjectDestination(_ => null); // never inherit another project's destination
        ResetTransferMonitor();
        DeployInputPath.Text = "";
        DeployResultText.Text = "";
        DeployTargetText.Text = "Loading this project’s destination…";
        DeployQueueCount.Text = "No files queued";
        DryRunSummaryText.Text = "Run Dry Run to review the exact remote operations.";
        DestructiveDryRunInfo.IsOpen = SkippedDryRunInfo.IsOpen = false;
        DeployQueueList.ItemsSource = null;
        DryRunList.ItemsSource = null;
        DeployButton.IsEnabled = false;
        DeployReportButton.IsEnabled = false;
        HistorySearch.Text = "";
        HistoryStateFilter.SelectedIndex = 0;
        RefreshHistorySurface();
        UpdateDeploymentProjectHeader();
    }

    private void UpdateDeploymentProjectHeader()
    {
        if (DeployProjectText is null || HistoryProjectText is null) return;
        var root = ViewModel.RepositoryPath;
        var name = string.IsNullOrEmpty(root) ? "No project selected" : Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        DeployProjectText.Text = HistoryProjectText.Text = name;
        ToolTipService.SetToolTip(DeployProjectText, root);
        ToolTipService.SetToolTip(HistoryProjectText, root);
        var available = root is not null && !_projectInitializing;
        DeployInputPath.IsEnabled = DeployBuildButton.IsEnabled = DeployAddPathButton.IsEnabled = DeploySelectedButton.IsEnabled = DeployAddChangesButton.IsEnabled = DeployDryRunButton.IsEnabled = available;
        HistoryRefreshButton.IsEnabled = root is not null && !_projectInitializing;
        DeployReportButton.IsEnabled = root is not null && !_projectInitializing;
    }

    private async Task LoadProjectHistoryAsync()
    {
        var root = ViewModel.RepositoryPath;
        if (root is null || _projectInitializing) return;
        _projectHistory.SelectProject(root);
        var version = _projectHistory.BeginRead();
        HistoryCountText.Text = "Loading history…";
        try
        {
            var records = await _deployment.ReadProjectHistoryAsync(root, CancellationToken.None);
            if (!_projectHistory.Apply(version, records)) return;
            RefreshHistorySurface();
        }
        catch (Exception ex)
        {
            if (_projectHistory.Apply(version, []))
            {
                RefreshHistorySurface();
                HistoryCountText.Text = "Could not load history. Refresh to retry.";
                ShowError(ex.Message);
            }
        }
    }

    private void RefreshHistorySurface()
    {
        if (HistoryList is null || HistorySearch is null || HistoryStateFilter is null || HistoryCountText is null || HistoryEmptyText is null) return;
        var prior = (HistoryList.SelectedItem as DeploymentHistoryRow)?.Id;
        var query = HistorySearch.Text.Trim();
        var rows = _projectHistory.Entries.Select(item => new DeploymentHistoryRow(item))
            .Where(item => (HistoryStateFilter.SelectedIndex switch
            {
                1 => item.Entry.EventKind == DeploymentHistoryEventKind.Deployment && item.Entry.Succeeded,
                2 => item.Entry.EventKind == DeploymentHistoryEventKind.Deployment && !item.Entry.Succeeded,
                3 => item.Entry.EventKind == DeploymentHistoryEventKind.BaselineMarked,
                _ => true
            }) && (query.Length == 0 || item.Target.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.FullRevision.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Revision.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Entry.Items.Any(file => file.Operation.LocalPath.Contains(query, StringComparison.OrdinalIgnoreCase) || file.Operation.RemotePath.Contains(query, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
        HistoryList.ItemsSource = rows;
        HistoryList.SelectedItem = rows.FirstOrDefault(row => row.Id == prior) ?? rows.FirstOrDefault();
        HistoryCountText.Text = $"{rows.Length} of {_projectHistory.Entries.Count} transfers / records";
        HistoryEmptyText.Text = _projectHistory.RepositoryPath is null ? "Select a project to see its transfers." :
            _projectHistory.Entries.Count == 0 ? "No recorded transfers for this project. Older records without a repository identifier are not assigned automatically." : "No matching transfers.";
        HistoryEmptyText.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshHistoryDetail();
    }

    private void RefreshHistoryDetail()
    {
        if (HistoryDetailsList is null || HistoryRetryButton is null || HistoryList is null || HistoryRecoveryText is null || HistorySelectedTitle is null || HistorySelectedSummary is null) return;
        var row = HistoryList.SelectedItem as DeploymentHistoryRow;
        var root = _projectHistory.RepositoryPath;
        if (row is null || root is null || !ProjectDeploymentHistory.SameRepository(row.Entry.RepositoryPath, root))
        {
            HistoryDetailsList.ItemsSource = null;
            HistorySelectedTitle.Text = "Select a transfer";
            HistorySelectedSummary.Text = "";
            HistoryRecoveryText.Text = "";
            HistoryRetryButton.IsEnabled = false;
            return;
        }
        HistoryDetailsList.ItemsSource = row.Entry.Items.Select(item => new DeploymentHistoryFileRow(item, root)).ToArray();
        HistorySelectedTitle.Text = $"{row.Status} · {row.Target}";
        HistorySelectedSummary.Text = $"{row.Date} · {row.Revision} · {row.Baseline}\n{row.Summary}";
        HistoryRecoveryText.Text = row.Retryable > 0 ? $"{row.Retryable} failed/blocked upload(s) can be requeued. A new Dry Run is required." :
            row.Entry.EventKind == DeploymentHistoryEventKind.BaselineMarked ? "This entry records a baseline, not a file transfer." : "No retryable uploads in this record.";
        HistoryRetryButton.IsEnabled = !row.Entry.Succeeded && row.Retryable > 0 && !_projectInitializing && !HistorySelectionBusy && !_deployClickInProgress;
    }

    private void HistorySearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistorySurface();
    private void HistoryStateFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshHistorySurface();

    private void HistoryStatus_Loaded(object sender, RoutedEventArgs e) { if (sender is TextBlock block) ApplyHistoryStatusStyle(block); }
    private void HistoryStatus_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs e) { if (sender is TextBlock block) ApplyHistoryStatusStyle(block); }
    private void ApplyHistoryStatusStyle(TextBlock block)
    {
        var status = block.DataContext switch { DeploymentHistoryRow row => row.Status, DeploymentHistoryFileRow file => file.Status, _ => "" };
        block.Style = (Style)Resources[status switch { "Succeeded" => "HistorySuccessStyle", "Partial" or "Incomplete" or "Failed" or "Blocked" => "HistoryFailureStyle", _ => "HistoryNeutralStyle" }];
    }
}
