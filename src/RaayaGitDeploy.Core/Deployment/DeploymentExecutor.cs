namespace RaayaGitDeploy.Core.Deployment;

public enum DeploymentItemStatus
{
    Succeeded,
    Failed,
    Blocked,
    Skipped
}

public sealed record DeploymentItemResult(
    DeploymentOperation Operation,
    DeploymentItemStatus Status,
    string? Error = null)
{
    public bool Succeeded => Status == DeploymentItemStatus.Succeeded;
}

public sealed record DeploymentResult(IReadOnlyList<DeploymentItemResult> Items, bool Stopped = false)
{
    public bool Succeeded => !Stopped && Items.Count > 0 && Items.All(item => item.Succeeded);
    public int UploadedCount => Items.Count(item => item.Operation.Kind == DeploymentOperationKind.Upload && item.Status == DeploymentItemStatus.Succeeded);
    public int SkippedCount => Items.Count(item => item.Status == DeploymentItemStatus.Skipped);
}

public sealed class DeploymentExecutor(IRemoteTransport transport)
{
    public async Task<DeploymentResult> ExecuteAsync(
        ServerProfile profile,
        DeploymentPlan plan,
        CancellationToken cancellationToken,
        CancellationToken stopAfterCurrent = default)
    {
        if (plan.IsDryRun)
            throw new InvalidOperationException("A dry-run deployment plan cannot mutate the remote server.");

        var results = new List<DeploymentItemResult>(plan.Operations.Count);
        var uploads = plan.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Upload).ToArray();
        var deletes = plan.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Delete).ToArray();
        var skips = plan.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Skip).ToArray();
        var uploadFailed = false;
        var stopped = false;
        const string stopReason = "Stopped by user before this operation started. Review again before retrying.";

        foreach (var operation in uploads)
        {
            if (stopAfterCurrent.IsCancellationRequested)
            {
                stopped = true;
                results.Add(new(operation, DeploymentItemStatus.Blocked, stopReason));
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await transport.UploadAsync(profile, operation.LocalPath, operation.RemotePath, cancellationToken);
                results.Add(new(operation, DeploymentItemStatus.Succeeded));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                uploadFailed = true;
                results.Add(new(operation, DeploymentItemStatus.Failed, exception.Message));
            }
        }

        foreach (var operation in skips)
            results.Add(new(operation, DeploymentItemStatus.Skipped, operation.SkipReason ?? "Not transferred by the reviewed deployment plan."));

        if (uploadFailed || skips.Length > 0)
        {
            foreach (var operation in deletes)
                results.Add(new(operation, DeploymentItemStatus.Blocked, stopAfterCurrent.IsCancellationRequested ? stopReason : uploadFailed ? "Delete blocked because at least one upload failed." : "Delete deferred because the deployment contains unmapped or skipped paths."));

            if (deletes.Length > 0 && stopAfterCurrent.IsCancellationRequested) stopped = true;

            return new DeploymentResult(results, stopped);
        }

        foreach (var operation in deletes)
        {
            if (stopAfterCurrent.IsCancellationRequested)
            {
                stopped = true;
                results.Add(new(operation, DeploymentItemStatus.Blocked, stopReason));
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await transport.DeleteAsync(profile, operation.RemotePath, cancellationToken);
                results.Add(new(operation, DeploymentItemStatus.Succeeded));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                results.Add(new(operation, DeploymentItemStatus.Failed, exception.Message));
            }
        }

        return new DeploymentResult(results, stopped);
    }
}
