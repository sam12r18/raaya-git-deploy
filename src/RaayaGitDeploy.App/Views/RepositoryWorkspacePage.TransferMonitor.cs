using Microsoft.UI.Xaml;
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
        TransferTotalProgress.Maximum = Math.Max(1, monitor.Rows.Count);
        TransferTotalProgress.Value = monitor.Finished;
        if(QuickStopButton?.Visibility==Visibility.Visible&&QuickOperationProgress is not null)
        {
            QuickOperationProgress.Visibility=Visibility.Visible;QuickOperationProgress.IsIndeterminate=false;
            QuickOperationProgress.Maximum=Math.Max(1,monitor.Rows.Count);QuickOperationProgress.Value=monitor.Finished;
        }
        TransferCountText.Text = $"{monitor.Finished} / {monitor.Rows.Count} operations resolved • elapsed {monitor.Elapsed:hh\\:mm\\:ss}";
        var current = monitor.Current;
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
        TransferQueueButton.IsEnabled = true;
    }

    private void ShowTransferMonitor()
    {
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
