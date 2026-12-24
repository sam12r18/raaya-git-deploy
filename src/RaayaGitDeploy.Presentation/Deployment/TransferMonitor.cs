using System.Collections.Concurrent;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Deployment;

public sealed class TransferMonitorRow(DeploymentOperation operation, string root) : ObservableObject
{
    private DeploymentTransferState _state;
    private string? _reason;
    private TransferByteProgress? _bytes;
    public DeploymentOperation Operation { get; } = operation;
    public string LocalPath { get; } = Path.GetRelativePath(root, operation.LocalPath);
    public string RemotePath => string.IsNullOrEmpty(Operation.RemotePath) ? "Not transferred" : Operation.RemotePath;
    public DeploymentTransferState State { get => _state; private set => SetProperty(ref _state, value); }
    public string? Reason { get => _reason; private set => SetProperty(ref _reason, value); }
    public TransferByteProgress? Bytes { get => _bytes; private set { if (SetProperty(ref _bytes, value)) OnPropertyChanged(nameof(ByteText)); } }
    public string ByteText => Bytes is { } bytes
        ? $"{bytes.TransferredBytes:N0}" + (bytes.TotalBytes is { } total ? $" / {total:N0} B" + (total > 0 ? $" ({Math.Clamp(bytes.TransferredBytes * 100d / total, 0, 100):0}%)" : "") : " B") +
            (bytes.BytesPerSecond is { } speed ? $" • {speed / 1024:N1} KiB/s" : "")
        : "";
    internal bool IsFinished => State is not (DeploymentTransferState.Pending or DeploymentTransferState.Uploading or DeploymentTransferState.Deleting);
    internal void Update(DeploymentTransferProgress update)
    {
        if (IsFinished) return;
        State = update.State;
        if (update.Bytes is not null) Bytes = update.Bytes;
        if (IsFinished && Bytes is { } measured)
            Bytes = update.State == DeploymentTransferState.Succeeded && measured.TotalBytes is { } length
                ? new TransferByteProgress(length, length, null) : measured with { BytesPerSecond = null };
        if (update.Reason is not null) Reason = update.Reason;
    }
}

public sealed class TransferMonitor
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    public TransferMonitor(string root, IReadOnlyList<DeploymentOperation> operations)
    {
        Rows = operations.Select(operation => new TransferMonitorRow(operation, root)).ToArray();
    }
    public IReadOnlyList<TransferMonitorRow> Rows { get; }
    public int Finished { get; private set; }
    public int EligibleTotal=>Rows.Count(row=>row.Operation.Kind!=DeploymentOperationKind.Skip);
    public int EligibleProcessed=>Rows.Count(row=>row.Operation.Kind!=DeploymentOperationKind.Skip&&row.IsFinished);
    public int EligibleRemaining=>Math.Max(0,EligibleTotal-EligibleProcessed);
    public int EligibleCompleted=>Rows.Count(row=>row.Operation.Kind!=DeploymentOperationKind.Skip&&row.State==DeploymentTransferState.Succeeded);
    public int ProjectExcluded=>Rows.Count(row=>row.Operation.ProjectExcluded&&row.Operation.Kind==DeploymentOperationKind.Skip);
    public int OtherSkipped=>Rows.Count(row=>row.Operation.Kind==DeploymentOperationKind.Skip&&!row.Operation.ProjectExcluded);
    public int Uploaded { get; private set; }
    public int Skipped { get; private set; }
    public int Failed { get; private set; }
    public int Blocked { get; private set; }
    public TransferMonitorRow? Current { get; private set; }
    public TimeSpan Elapsed => _clock.Elapsed;
    public bool IsRunning => _clock.IsRunning;
    public void Apply(DeploymentTransferProgress update)
    {
        if ((uint)update.OperationIndex >= (uint)Rows.Count) return;
        var row = Rows[update.OperationIndex];
        if (row.IsFinished) return;
        row.Update(update);
        if (row.IsFinished)
        {
            Finished++;
            if (row.State == DeploymentTransferState.Succeeded && row.Operation.Kind == DeploymentOperationKind.Upload) Uploaded++;
            else if (row.State == DeploymentTransferState.Skipped) Skipped++;
            else if (row.State == DeploymentTransferState.Failed) Failed++;
            else if (row.State is DeploymentTransferState.Stopped or DeploymentTransferState.Blocked) Blocked++;
            if (ReferenceEquals(Current, row)) Current = null;
        }
        else if (row.State is DeploymentTransferState.Uploading or DeploymentTransferState.Deleting) Current = row;
    }
    public void Finish(DeploymentResult result)
    {
        var indices = Rows.Select((row, i) => (row.Operation, i)).GroupBy(x => x.Operation)
            .ToDictionary(g => g.Key, g => new Queue<int>(g.Select(x => x.i)));
        foreach (var item in result.Items)
        {
            if (!indices.TryGetValue(item.Operation, out var positions) || positions.Count == 0) continue;
            Apply(new(positions.Dequeue(), item.Status switch
            {
                DeploymentItemStatus.Succeeded => DeploymentTransferState.Succeeded,
                DeploymentItemStatus.Skipped => DeploymentTransferState.Skipped,
                DeploymentItemStatus.Failed => DeploymentTransferState.Failed,
                _ => item.Error?.StartsWith("Stopped by user", StringComparison.Ordinal) == true ? DeploymentTransferState.Stopped : DeploymentTransferState.Blocked
            }, item.Error));
        }
        _clock.Stop();
        Current = null;
    }
    public void Abort(string reason)
    {
        for (var i = 0; i < Rows.Count; i++)
            Apply(new(i, DeploymentTransferState.Blocked, reason));
        _clock.Stop();
        Current = null;
    }
}

/// <summary>Coalesce byte callbacks while retaining every ordered file-state transition; drain on UI thread.</summary>
public sealed class TransferProgressBuffer : IProgress<DeploymentTransferProgress>
{
    private readonly ConcurrentQueue<DeploymentTransferProgress> _states = new();
    private readonly ConcurrentDictionary<int, DeploymentTransferProgress> _bytes = new();
    public void Report(DeploymentTransferProgress value)
    {
        if (value.Bytes is not null) _bytes[value.OperationIndex] = value;
        else _states.Enqueue(value);
    }
    public void DrainTo(TransferMonitor monitor)
    {
        while (_states.TryDequeue(out var state)) monitor.Apply(state);
        foreach (var key in _bytes.Keys)
            if (_bytes.TryRemove(key, out var bytes)) monitor.Apply(bytes);
    }
}
