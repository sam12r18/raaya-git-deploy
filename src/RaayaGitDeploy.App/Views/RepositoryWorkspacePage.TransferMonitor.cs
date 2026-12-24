using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private TransferMonitor? _transferMonitor;
    private TransferProgressBuffer? _transferProgress;
    private DispatcherTimer? _transferMonitorTimer;

    private TransferProgressBuffer BeginTransferMonitor(DeploymentReviewSnapshot review, ServerProfile target)
    {
        _transferMonitorTimer?.Stop();
        _transferMonitor = new TransferMonitor(RequiredRepository(), review.Operations);
        _transferProgress = new TransferProgressBuffer();
        TransferMonitorTarget.Text = $"{target.DisplayName} • {target.Transport} • {target.Host}:{target.Port} • {target.RemoteRoot}";
        TransferRowsList.ItemsSource = _transferMonitor.Rows;
        TransferMonitorButton.IsEnabled = true;
        TransferQueueButton.IsEnabled = false;
        ShowTransferMonitor();
        _transferMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        _transferMonitorTimer.Tick += (_, _) => RefreshTransferMonitor();
        _transferMonitorTimer.Start();
        RefreshTransferMonitor();
        return _transferProgress;
    }

    private void RefreshTransferMonitor()
    {
        if (_transferMonitor is not { } monitor) return;
        _transferProgress?.DrainTo(monitor);
        TransferTotalProgress.Maximum = Math.Max(1, monitor.EligibleTotal);
        TransferTotalProgress.Value = monitor.EligibleProcessed;
        var current = monitor.Current;
        if(QuickStopButton?.Visibility==Visibility.Visible&&QuickOperationProgress is not null&&monitor.IsRunning)
        {
            QuickOperationProgress.Visibility=Visibility.Visible;QuickOperationProgress.IsIndeterminate=false;
            QuickOperationProgress.Maximum=Math.Max(1,monitor.EligibleTotal);
            QuickOperationProgress.Value=monitor.EligibleProcessed;
            ShowQuickOperationDetails(current is null?"Preparing / waiting for next file":$"{(current.Operation.Kind==DeploymentOperationKind.Delete?"Deleting":"Uploading")}: {current.LocalPath.Replace('\\','/')}",
                $"{monitor.EligibleProcessed}/{monitor.EligibleTotal} processed • {monitor.EligibleCompleted} completed • {monitor.EligibleRemaining} remaining • {monitor.ProjectExcluded} excluded • {monitor.OtherSkipped} other skipped • {monitor.Failed} failed • {monitor.Blocked} blocked");
        }
        TransferCountText.Text = $"{monitor.EligibleProcessed}/{monitor.EligibleTotal} processed • {monitor.EligibleCompleted} completed • {monitor.EligibleRemaining} remaining • {monitor.ProjectExcluded} excluded • {monitor.OtherSkipped} other skipped • elapsed {monitor.Elapsed:hh\\:mm\\:ss}";
        TransferCurrentText.Text = current is null
            ? monitor.IsRunning ? "Preparing reviewed files / waiting for next operation…" : "Transfer finished. Review each result below."
            : $"{current.State}: {current.LocalPath} → {current.RemotePath}";
        TransferSpeedText.Text = current?.ByteText is { Length: > 0 } bytes ? bytes :
            current is not null ? "Byte progress unavailable or connecting…" : "";
        TransferFileProgress.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        if (current?.Bytes is { TotalBytes: long total } measured && total > 0)
        {
            TransferFileProgress.IsIndeterminate = false;
            TransferFileProgress.Value = Math.Clamp(measured.TransferredBytes * 100d / total, 0, 100);
        }
        else TransferFileProgress.IsIndeterminate = true;
        TransferOutcomeText.Text = $"{monitor.Uploaded} uploaded • {monitor.Skipped} skipped • {monitor.Failed} failed • {monitor.Blocked} blocked/stopped";
    }

    private void FinishTransferMonitor(DeploymentResult? result, string? error = null)
    {
        if (_transferMonitor is not { } monitor) return;
        _transferProgress?.DrainTo(monitor);
        if (result is not null) monitor.Finish(result);
        else monitor.Abort(error ?? "Transfer stopped before these operations completed.");
        _transferMonitorTimer?.Stop();
        RefreshTransferMonitor();
        _transferProgress = null;
        HideQuickOperationDetails();
        TransferQueueButton.IsEnabled = true;
    }

    private void ShowQuickOperationDetails(string path,string counts)
    {
        if(QuickOperationDetails is null)return;
        QuickOperationDetails.Visibility=Visibility.Visible;
        QuickOperationCurrentPath.Text=path;
        ToolTipService.SetToolTip(QuickOperationCurrentPath,path);
        QuickOperationCounts.Text=counts;
    }

    private void HideQuickOperationDetails()
    {
        if(QuickOperationDetails is null)return;
        QuickOperationDetails.Visibility=Visibility.Collapsed;
        QuickOperationCurrentPath.Text="";
        QuickOperationCounts.Text="";
        ToolTipService.SetToolTip(QuickOperationCurrentPath,null);
    }

    private void UpdateQuickPublicationProgress(PublicationPathProgress p)
    {
        QuickOperationProgress.Visibility=Visibility.Visible;
        QuickOperationProgress.IsIndeterminate=false;
        QuickOperationProgress.Maximum=Math.Max(1,p.Total);
        QuickOperationProgress.Value=Math.Min(p.Completed,p.Total);
        ShowQuickOperationDetails(p.Path is {} path?$"Checking host: {path}":p.Total==0?"No comparable files for this commit":"Checking host / waiting for next file",
            $"Commit {p.CommitIndex}/{p.CommitCount} • {p.Completed}/{p.Total} checked • {Math.Max(0,p.Total-p.Completed)} remaining • {p.Skipped} excluded/skipped • {p.Uncertain} uncertain");
    }

    private void ResetTransferMonitor()
    {
        _transferMonitorTimer?.Stop();
        _transferMonitorTimer = null;
        _transferMonitor = null;
        _transferProgress = null;
        TransferRowsList.ItemsSource = null;
        TransferMonitorTarget.Text = TransferCountText.Text = TransferOutcomeText.Text = TransferCurrentText.Text = TransferSpeedText.Text = "";
        TransferTotalProgress.Value = 0;
        TransferFileProgress.Visibility = Visibility.Collapsed;
        TransferMonitorButton.IsEnabled = false;
        TransferQueueButton.IsEnabled = true;
        TransferMonitorPane.Visibility = Visibility.Collapsed;
        DeploymentReviewPanes.Visibility = Visibility.Visible;
    }

    private void ShowTransferMonitor()
    {
        if (_transferMonitor is null) return;
        DeploymentReviewPanes.Visibility = Visibility.Collapsed;
        TransferMonitorPane.Visibility = Visibility.Visible;
    }
    private void TransferMonitor_Click(object sender, RoutedEventArgs e) => ShowTransferMonitor();
    private void TransferQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_deployment.IsExecuting || _stopDeployment is not null) return;
        TransferMonitorPane.Visibility = Visibility.Collapsed;
        DeploymentReviewPanes.Visibility = Visibility.Visible;
    }
}
