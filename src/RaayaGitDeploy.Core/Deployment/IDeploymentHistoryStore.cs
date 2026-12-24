namespace RaayaGitDeploy.Core.Deployment;

public enum DeploymentHistoryEventKind
{
    Deployment = 0,
    BaselineMarked = 1
}

public sealed record DeploymentHistoryEntry(
    string Id,
    DateTimeOffset StartedAt,
    string ServerProfileId,
    string ServerDisplayName,
    bool Succeeded,
    IReadOnlyList<DeploymentItemResult> Items,
    string? RepositoryPath = null,
    string? Branch = null,
    string? FromHead = null,
    string? ToHead = null,
    DateTimeOffset? FinishedAt = null,
    DeploymentHistoryEventKind EventKind = DeploymentHistoryEventKind.Deployment,
    string? ServerTargetFingerprint = null,
    bool BaselineAdvanced = false, IReadOnlyList<string>? SelectedCommitShas = null, string? ProjectId = null)
{
    public int UploadedCount => Items.Count(item => item.Operation.Kind == DeploymentOperationKind.Upload && item.Status == DeploymentItemStatus.Succeeded);
    public int SkippedCount => Items.Count(item => item.Status == DeploymentItemStatus.Skipped);
    public int FailedCount => Items.Count(item => item.Status == DeploymentItemStatus.Failed);
    public int BlockedCount => Items.Count(item => item.Status == DeploymentItemStatus.Blocked);
    public string Summary => EventKind == DeploymentHistoryEventKind.BaselineMarked ? "Baseline marked" :
        $"{UploadedCount} uploaded • {SkippedCount} skipped • {FailedCount} failed • {BlockedCount} blocked";
}

public interface IDeploymentHistoryStore
{
    Task<IReadOnlyList<DeploymentHistoryEntry>> LoadAsync(CancellationToken cancellationToken);
    Task AppendAsync(DeploymentHistoryEntry entry, CancellationToken cancellationToken);
}

