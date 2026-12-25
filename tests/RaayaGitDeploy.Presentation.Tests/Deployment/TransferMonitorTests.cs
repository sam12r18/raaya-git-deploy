using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.Presentation.Tests.Deployment;

public sealed class TransferMonitorTests
{
    private static readonly ServerProfile Target = new("target", "Target", "example.test", 21, "user", "/", ServerAuthenticationMode.ExternalCredentialReference, "ref");

    [Fact]
    public async Task EightySixReviewedFilesShowLiveMeasuredProgressBeforeCompletion()
    {
        var root = Path.GetTempPath();
        var operations = Enumerable.Range(0, 86).Select(index => new DeploymentOperation(DeploymentOperationKind.Upload,
            Path.Combine(root, $"dist-{index}.js"), $"/app/dist-{index}.js")).ToArray();
        var monitor = new TransferMonitor(root, operations);
        var buffer = new TransferProgressBuffer();
        var transport = new DelayedTransport();
        var task = new DeploymentExecutor(transport).ExecuteAsync(Target, new(operations, false), CancellationToken.None, progress: buffer);
        await transport.Started.Task;
        buffer.DrainTo(monitor);
        Assert.Equal(0, monitor.Finished);
        Assert.Equal("/app/dist-0.js", monitor.Current!.RemotePath);
        Assert.Equal(DeploymentTransferState.Uploading, monitor.Rows[0].State);
        Assert.Equal(50L, monitor.Current.Bytes!.TransferredBytes);
        Assert.False(task.IsCompleted);
        transport.Release.TrySetResult();
        var result = await task;
        buffer.DrainTo(monitor);
        monitor.Finish(result);
        Assert.True(result.Succeeded);
        Assert.Equal(86, monitor.Finished);
        Assert.Equal(86, monitor.Uploaded);
        Assert.Equal(86, transport.UploadCalls);
        Assert.All(monitor.Rows, row => Assert.Equal(DeploymentTransferState.Succeeded, row.State));
    }

    [Fact]
    public async Task SkipFailureAndStopHaveDistinctStatesAndNoFalseCompletion()
    {
        var root = Path.GetTempPath();
        var operations = new[]
        {
            new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(root, "first"), "/first"),
            new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(root, "second"), "/second"),
            new DeploymentOperation(DeploymentOperationKind.Skip, Path.Combine(root, "unmapped"), "", "No destination folder mapping"),
            new DeploymentOperation(DeploymentOperationKind.Delete, Path.Combine(root, "old"), "/old")
        };
        var monitor = new TransferMonitor(root, operations);
        var buffer = new TransferProgressBuffer();
        var transport = new DelayedTransport { Fail = true };
        using var stop = new CancellationTokenSource();
        var task = new DeploymentExecutor(transport).ExecuteAsync(Target, new(operations, false), CancellationToken.None, stop.Token, buffer);
        await transport.Started.Task;
        stop.Cancel();
        transport.Release.TrySetResult();
        var result = await task;
        buffer.DrainTo(monitor);
        monitor.Finish(result);
        Assert.False(result.Succeeded);
        Assert.True(result.Stopped);
        Assert.Equal(DeploymentTransferState.Failed, monitor.Rows[0].State);
        Assert.Equal(DeploymentTransferState.Stopped, monitor.Rows[1].State);
        Assert.Equal(DeploymentTransferState.Skipped, monitor.Rows[2].State);
        Assert.Equal(DeploymentTransferState.Stopped, monitor.Rows[3].State);
        Assert.Equal(4, monitor.Finished);
        Assert.Equal(1, transport.UploadCalls);
        Assert.Equal(0, transport.DeleteCalls);
    }

    [Fact]
    public async Task AllUnmappedMonitorShowsSkippedWithoutStartingAnyTransport()
    {
        var root = Path.GetTempPath();
        var operations = new[] { new DeploymentOperation(DeploymentOperationKind.Skip, Path.Combine(root, "docs.md"), "", "No destination folder mapping") };
        var monitor = new TransferMonitor(root, operations);
        var buffer = new TransferProgressBuffer();
        var transport = new DelayedTransport();
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Target, new(operations, false), CancellationToken.None, progress: buffer);
        buffer.DrainTo(monitor);
        monitor.Finish(result);
        Assert.False(result.Succeeded);
        Assert.Equal(0, transport.UploadCalls);
        Assert.Equal(0, transport.DeleteCalls);
        Assert.Equal(1, monitor.Finished);
        Assert.Equal(DeploymentTransferState.Skipped, Assert.Single(monitor.Rows).State);
        Assert.Equal("No destination folder mapping", monitor.Rows[0].Reason);
    }

    [Fact]
    public void HeaderCountsOnlyEligibleOperationsAndLateProgressCannotRestoreACompletedFile()
    {
        var root=Path.GetTempPath();
        var operations=new[]{
            new DeploymentOperation(DeploymentOperationKind.Upload,Path.Combine(root,"app.php"),"/app.php"),
            new DeploymentOperation(DeploymentOperationKind.Skip,Path.Combine(root,"docs","readme.md"),"","Excluded by project rule: docs",true),
            new DeploymentOperation(DeploymentOperationKind.Skip,Path.Combine(root,"unmapped"),"","No destination folder mapping"),
            new DeploymentOperation(DeploymentOperationKind.Upload,Path.Combine(root,"next.php"),"/next.php")
        };
        var monitor=new TransferMonitor(root,operations);
        var buffer=new TransferProgressBuffer();
        buffer.Report(new(1,DeploymentTransferState.Skipped));
        buffer.Report(new(2,DeploymentTransferState.Skipped));
        buffer.Report(new(0,DeploymentTransferState.Uploading));
        buffer.DrainTo(monitor);
        Assert.Equal(2,monitor.EligibleTotal);
        Assert.Equal(0,monitor.EligibleProcessed);
        Assert.Equal(2,monitor.EligibleRemaining);
        Assert.Equal(1,monitor.ProjectExcluded);
        Assert.Equal(1,monitor.OtherSkipped);
        Assert.Equal("app.php",monitor.Current!.LocalPath);
        buffer.Report(new(0,DeploymentTransferState.Succeeded));
        buffer.Report(new(3,DeploymentTransferState.Uploading));
        buffer.Report(new(0,DeploymentTransferState.Uploading,Bytes:new(50,100,null)));
        buffer.DrainTo(monitor);
        Assert.Equal("next.php",monitor.Current!.LocalPath);
        Assert.Equal(1,monitor.EligibleProcessed);Assert.Equal(1,monitor.EligibleCompleted);Assert.Equal(1,monitor.EligibleRemaining);
        monitor.Abort("Stopped");
        buffer.Report(new(3,DeploymentTransferState.Uploading,Bytes:new(90,100,null)));
        buffer.DrainTo(monitor);
        Assert.Null(monitor.Current);Assert.False(monitor.IsRunning);
        Assert.Equal(2,monitor.EligibleProcessed);Assert.Equal(1,monitor.EligibleCompleted);Assert.Equal(0,monitor.EligibleRemaining);Assert.Equal(1,monitor.Blocked);
        var none=new TransferMonitor(root,[operations[1]]);
        Assert.Equal(0,none.EligibleTotal);Assert.Equal(0,none.EligibleRemaining);
    }

    [Fact]
    public void UploadingRowsMoveToTopWithoutChangingReviewedOperationIndices()
    {
        var root = Path.GetTempPath();
        var operations = Enumerable.Range(0, 4)
            .Select(i => new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(root, $"{i}.js"), $"/{i}.js")).ToArray();
        var monitor = new TransferMonitor(root, operations);
        monitor.Apply(new(2, DeploymentTransferState.Uploading, Bytes: new(40, 100, 1024)));
        monitor.Apply(new(3, DeploymentTransferState.Uploading, Bytes: new(20, 100, null)));
        Assert.Equal([operations[2], operations[3], operations[0], operations[1]], monitor.DisplayRows.Select(row => row.Operation).ToArray());
        Assert.Equal(operations, monitor.Rows.Select(row => row.Operation).ToArray());
        Assert.Equal(40d, monitor.Rows[2].ProgressValue);
        Assert.Contains("KiB/s", monitor.Rows[2].StatusText);
        Assert.Contains("40%", monitor.Rows[2].StatusText);
        Assert.False(monitor.Rows[2].IsProgressIndeterminate);
        monitor.Apply(new(3, DeploymentTransferState.Succeeded));
        Assert.Equal([operations[2], operations[0], operations[1], operations[3]], monitor.DisplayRows.Select(row => row.Operation).ToArray());
        Assert.Same(monitor.Rows[2], monitor.Current);
        Assert.Equal(100d, monitor.Rows[3].ProgressValue);
        Assert.Contains("Success", monitor.Rows[3].StatusText);
        Assert.Contains("100%", monitor.Rows[3].StatusText);
        monitor.Apply(new(2, DeploymentTransferState.Succeeded));
        Assert.Equal(operations, monitor.DisplayRows.Select(row => row.Operation).ToArray());
    }

    [Fact]
    public void ShortFilesRetainMeasuredSizeAndFailureKeepsPartialProgressEvenWithoutIntermediateDrain()
    {
        var root = Path.GetTempPath();
        var operations = Enumerable.Range(0, 2)
            .Select(i => new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(root, $"{i}.js"), $"/{i}.js")).ToArray();
        var monitor = new TransferMonitor(root, operations);
        var buffer = new TransferProgressBuffer();
        buffer.Report(new(0, DeploymentTransferState.Uploading));
        buffer.Report(new(0, DeploymentTransferState.Uploading, Bytes: new(75, 100, 1024)));
        buffer.Report(new(0, DeploymentTransferState.Succeeded));
        buffer.Report(new(0, DeploymentTransferState.Uploading, Bytes: new(10, 100, 1024))); // late callback
        buffer.Report(new(1, DeploymentTransferState.Uploading));
        buffer.Report(new(1, DeploymentTransferState.Uploading, Bytes: new(15, 50, null)));
        buffer.Report(new(1, DeploymentTransferState.Failed, "Connection closed"));
        buffer.DrainTo(monitor);
        Assert.Equal(100L, monitor.Rows[0].Bytes!.TransferredBytes);
        Assert.Equal(100L, monitor.Rows[0].Bytes!.TotalBytes);
        Assert.Contains("100%", monitor.Rows[0].StatusText);
        Assert.Equal(15L, monitor.Rows[1].Bytes!.TransferredBytes);
        Assert.Equal(30d, monitor.Rows[1].ProgressValue);
        Assert.Contains("30%", monitor.Rows[1].StatusText);
        Assert.Equal("Connection closed", monitor.Rows[1].Reason);
        Assert.Equal(2, monitor.Finished);
    }

    private sealed class DelayedTransport : IRemoteTransport
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int UploadCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public bool Fail { get; init; }
        public Task TestConnectionAsync(ServerProfile profile, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string path, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task UploadAsync(ServerProfile profile, string local, string remote, CancellationToken token) => throw new InvalidOperationException("Progress overload expected");
        public async Task UploadWithProgressAsync(ServerProfile profile, string local, string remote, IProgress<TransferByteProgress> progress, CancellationToken token)
        {
            UploadCalls++;
            progress.Report(new(50, 100, 1024));
            if (UploadCalls == 1) { Started.TrySetResult(); await Release.Task; }
            if (Fail) throw new IOException("Synthetic failure");
        }
        public Task DeleteAsync(ServerProfile profile, string remote, CancellationToken token) { DeleteCalls++; return Task.CompletedTask; }
    }
}
