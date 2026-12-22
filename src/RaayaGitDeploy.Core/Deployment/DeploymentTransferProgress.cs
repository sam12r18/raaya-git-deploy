namespace RaayaGitDeploy.Core.Deployment;

public enum DeploymentTransferState
{
    Pending,
    Uploading,
    Deleting,
    Succeeded,
    Skipped,
    Failed,
    Stopped,
    Blocked
}

/// <summary>Actual bytes/rate reported by a transport; absent when the protocol adapter cannot report them.</summary>
public sealed record TransferByteProgress(long TransferredBytes, long? TotalBytes, double? BytesPerSecond);

/// <summary>Updates identify the original immutable plan row, even when execution must reorder uploads before deletes.</summary>
public sealed record DeploymentTransferProgress(int OperationIndex, DeploymentTransferState State,
    string? Reason = null, TransferByteProgress? Bytes = null);
