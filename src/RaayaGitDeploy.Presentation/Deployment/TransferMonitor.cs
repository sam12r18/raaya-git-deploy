using System.Collections.ObjectModel;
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
    public DeploymentTransferState State
    {
        get => _state;
        private set { if (SetProperty(ref _state, value)) RaiseProgressProperties(); }
    }
    public string? Reason { get => _reason; private set => SetProperty(ref _reason, value); }
    public TransferByteProgress? Bytes
    {
        get => _bytes;
        private set { if (SetProperty(ref _bytes, value)) RaiseProgressProperties(); }
    }

    private string MeasuredByteText => Bytes is { } bytes
        ? $"{bytes.TransferredBytes:N0}" + (bytes.TotalBytes is { } total
            ? $" / {total:N0} B" + (total > 0 ? $" ({Math.Clamp(bytes.TransferredBytes * 100d / total, 0, 100):0}%)" : State == DeploymentTransferState.Succeeded ? " (100%)" : "")
            : " B")
        : "";
    public string ByteText => MeasuredByteText + (Bytes?.BytesPerSecond is { } speed ? $" • {speed / 1024:N1} KiB/s" : "");
    public string StatusText
    {
        get
        {
            var state = State == DeploymentTransferState.Succeeded ? "Success" : State.ToString();
            return string.IsNullOrEmpty(MeasuredByteText) ? state : $"{state} • {MeasuredByteText}";
        }
    }
    public double ProgressValue => State == DeploymentTransferState.Succeeded ? 100d :
        Bytes is { TotalBytes: long total } measured && total > 0
            ? Math.Clamp(measured.TransferredBytes * 100d / total, 0, 100)
            : 0d;
    public bool IsProgressIndeterminate => State == DeploymentTransferState.Uploading && Bytes?.TotalBytes is not > 0;
    public double ProgressOpacity => Operation.Kind == DeploymentOperationKind.Upload ? 1d : 0d;
    internal bool IsActive => State is DeploymentTransferState.Uploading or DeploymentTransferState.Deleting;
    internal bool IsFinished => State != DeploymentTransferState.Pending && !IsActive;
    private void RaiseProgressProperties()
    {
        OnPropertyChanged(nameof(ByteText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ProgressValue));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
    }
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
    private readonly ObservableCollection<TransferMonitorRow> _displayRows;
    public TransferMonitor(string root, IReadOnlyList<DeploymentOperation> operations)
    {
        Rows = operations.Select(operation => new TransferMonitorRow(operation, root)).ToArray();
        _displayRows = new(Rows);
        DisplayRows = new(_displayRows);
    }
    /// <summary>Original immutable plan row order for progress and evidence.</summary>
    public IReadOnlyList<TransferMonitorRow> Rows { get; }
    /// <summary>Active files first, all remaining rows in their original relative order.</summary>
    public ReadOnlyObservableCollection<TransferMonitorRow> DisplayRows { get; }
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
        var wasActive = row.IsActive;
        row.Update(update);
        if (wasActive != row.IsActive)
        {
            // Move only the transitioning row, not every byte update. Rows
            // remains indexed by the reviewed plan for all status callbacks.
            var target = row.IsActive
                ? Rows.Take(update.OperationIndex).Count(candidate => candidate.IsActive)
                : Rows.Count(candidate => candidate.IsActive) + Rows.Take(update.OperationIndex).Count(candidate => !candidate.IsActive);
            var position = _displayRows.IndexOf(row);
            if (position != target) _displayRows.Move(position, target);
        }
        if (row.IsFinished)
        {
            Finished++;
            if (row.State == DeploymentTransferState.Succeeded && row.Operation.Kind == DeploymentOperationKind.Upload) Uploaded++;
            else if (row.State == DeploymentTransferState.Skipped) Skipped++;
            else if (row.State == DeploymentTransferState.Failed) Failed++;
            else if (row.State is DeploymentTransferState.Stopped or DeploymentTransferState.Blocked) Blocked++;
            if (ReferenceEquals(Current, row)) Current = _displayRows.FirstOrDefault(candidate => candidate.IsActive);
        }
        else if (row.IsActive) Current = row;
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

/// <summary>Coalesce byte callbacks while retaining ordered file-state transitions; drain on UI thread.</summary>
public sealed class TransferProgressBuffer : IProgress<DeploymentTransferProgress>
{
    private readonly object _gate = new();
    private readonly Queue<DeploymentTransferProgress> _states = new();
    private readonly Dictionary<int, DeploymentTransferProgress> _bytes = new();
    private readonly HashSet<int> _finished = new();

    public void Report(DeploymentTransferProgress value)
    {
        lock (_gate)
        {
            if (_finished.Contains(value.OperationIndex)) return;
            var terminal = value.State is not (DeploymentTransferState.Pending or DeploymentTransferState.Uploading or DeploymentTransferState.Deleting);
            if (terminal)
            {
                // A tiny file can complete between UI ticks. Preserve its last
                // measured bytes before the terminal state freezes the row.
                if (_bytes.Remove(value.OperationIndex, out var latest)) _states.Enqueue(latest);
                _finished.Add(value.OperationIndex);
                _states.Enqueue(value);
            }
            else if (value.Bytes is not null) _bytes[value.OperationIndex] = value;
            else _states.Enqueue(value);
        }
    }

    public void DrainTo(TransferMonitor monitor)
    {
        DeploymentTransferProgress[] states;
        DeploymentTransferProgress[] bytes;
        lock (_gate)
        {
            states = _states.ToArray();
            _states.Clear();
            bytes = _bytes.Values.ToArray();
            _bytes.Clear();
        }
        foreach (var state in states) monitor.Apply(state);
        foreach (var update in bytes) monitor.Apply(update);
    }
}
