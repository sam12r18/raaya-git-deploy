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
    public bool Succeeded => !Stopped && Items.Any(item => item.Succeeded) && Items.All(item => item.Succeeded || (item.Status==DeploymentItemStatus.Skipped&&item.Operation.ProjectExcluded));
    public int UploadedCount => Items.Count(item => item.Operation.Kind == DeploymentOperationKind.Upload && item.Status == DeploymentItemStatus.Succeeded);
    public int SkippedCount => Items.Count(item => item.Status == DeploymentItemStatus.Skipped);
}

public sealed class DeploymentExecutor(IRemoteTransport transport)
{
    public async Task<DeploymentResult> ExecuteAsync(
        ServerProfile profile,
        DeploymentPlan plan,
        CancellationToken cancellationToken,
        CancellationToken stopAfterCurrent = default,
        IProgress<DeploymentTransferProgress>? progress = null,
        bool preferReusableUploadConnection = false)
    {
        if (plan.IsDryRun)
            throw new InvalidOperationException("A dry-run deployment plan cannot mutate the remote server.");

        var results = new List<DeploymentItemResult>(plan.Operations.Count);
        var indexed = plan.Operations.Select((operation, index) => (Operation: operation, Index: index)).ToArray();
        var uploads = indexed.Where(item => item.Operation.Kind == DeploymentOperationKind.Upload).ToArray();
        var deletes = indexed.Where(item => item.Operation.Kind == DeploymentOperationKind.Delete).ToArray();
        var skips = indexed.Where(item => item.Operation.Kind == DeploymentOperationKind.Skip).ToArray();
        var uploadFailed = false;
        var stopped = false;
        const string stopReason = "Stopped by user before this operation started. Review again before retrying.";

        // Progress is observational. A failed/disposed UI observer must not break an authorized transfer.
        void Notify(int index, DeploymentTransferState state, string? reason = null, TransferByteProgress? bytes = null)
        {
            try { progress?.Report(new DeploymentTransferProgress(index, state, reason, bytes)); }
            catch (Exception) { }
        }
        void Record((DeploymentOperation Operation, int Index) item, DeploymentItemStatus status, string? reason = null,
            bool stoppedByUser = false)
        {
            results.Add(new(item.Operation, status, reason));
            Notify(item.Index, status switch
            {
                DeploymentItemStatus.Succeeded => DeploymentTransferState.Succeeded,
                DeploymentItemStatus.Skipped => DeploymentTransferState.Skipped,
                DeploymentItemStatus.Failed => DeploymentTransferState.Failed,
                _ => stoppedByUser ? DeploymentTransferState.Stopped : DeploymentTransferState.Blocked
            }, reason);
        }

        // Review already identified skips; display them immediately, while preserving historical result order.
        foreach (var item in skips)
            Notify(item.Index, DeploymentTransferState.Skipped, item.Operation.SkipReason ?? "Not transferred by the reviewed deployment plan.");

        // A reusable connection is strictly an opt-in upload-only optimization.
        // Plans with deletes retain the previous per-file connection and phase ordering.
        var tryUploadSession = preferReusableUploadConnection && uploads.Length > 1 && deletes.Length == 0 &&
            profile.Transport is ServerTransportKind.Ftp or ServerTransportKind.Ftps;
        IRemoteUploadSession? uploadSession = null;
        string? uploadSessionInvalidated = null;

        async ValueTask<bool> CloseSessionAsync()
        {
            if (uploadSession is not { } session) return true;
            uploadSession = null;
            // Each successful file has already received the transport's final
            // acknowledgement. A failed QUIT/disposal cannot undo that evidence;
            // however an uncertain close must never permit a new upload session
            // after a failed transfer.
            try { await session.DisposeAsync().ConfigureAwait(false); return true; }
            catch (Exception) { return false; }
        }

        try
        {
            foreach (var item in uploads)
            {
                var operation = item.Operation;
                if (stopAfterCurrent.IsCancellationRequested)
                {
                    stopped = true;
                    Record(item, DeploymentItemStatus.Blocked, stopReason, stoppedByUser: true);
                    continue;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (uploadSessionInvalidated is not null)
                {
                    Record(item, DeploymentItemStatus.Blocked, uploadSessionInvalidated);
                    continue;
                }
                Notify(item.Index, DeploymentTransferState.Uploading);
                try
                {
                    if (tryUploadSession && uploadSession is null)
                    {
                        uploadSession = await transport.OpenUploadSessionAsync(profile, cancellationToken).ConfigureAwait(false);
                        if (uploadSession is null) tryUploadSession = false; // Unsupported, not a connection failure.
                    }

                    var byteProgress = progress is null ? null :
                        new InlineProgress<TransferByteProgress>(bytes => Notify(item.Index, DeploymentTransferState.Uploading, bytes: bytes));
                    if (uploadSession is not null)
                        await uploadSession.UploadAsync(operation.LocalPath, operation.RemotePath, byteProgress, cancellationToken).ConfigureAwait(false);
                    else if (byteProgress is null)
                        await transport.UploadAsync(profile, operation.LocalPath, operation.RemotePath, cancellationToken).ConfigureAwait(false);
                    else
                        await transport.UploadWithProgressAsync(profile, operation.LocalPath, operation.RemotePath, byteProgress,
                            cancellationToken).ConfigureAwait(false);
                    Record(item, DeploymentItemStatus.Succeeded);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    uploadFailed = true;
                    if (exception is RemoteUploadSessionInvalidatedException)
                        uploadSessionInvalidated = "Upload blocked because the saved target or credentials changed. Review again before retrying.";
                    Record(item, DeploymentItemStatus.Failed, exception.Message);
                    // Never replay a file after an ambiguous failure. Retire this
                    // connection; a later independently reviewed file may open one.
                    if (!await CloseSessionAsync().ConfigureAwait(false))
                        uploadSessionInvalidated ??= "Upload blocked because the failed transfer connection could not be retired safely. Review again before retrying.";
                }
            }
        }
        finally { _ = await CloseSessionAsync().ConfigureAwait(false); }

        foreach (var item in skips)
            results.Add(new(item.Operation, DeploymentItemStatus.Skipped,
                item.Operation.SkipReason ?? "Not transferred by the reviewed deployment plan."));

        if (uploadFailed || skips.Length > 0)
        {
            foreach (var item in deletes)
                Record(item, DeploymentItemStatus.Blocked, stopAfterCurrent.IsCancellationRequested ? stopReason : uploadFailed ?
                    "Delete blocked because at least one upload failed." : "Delete deferred because the deployment contains unmapped or skipped paths.",
                    stoppedByUser: stopAfterCurrent.IsCancellationRequested);
            if (deletes.Length > 0 && stopAfterCurrent.IsCancellationRequested) stopped = true;
            return new DeploymentResult(results, stopped);
        }

        foreach (var item in deletes)
        {
            if (stopAfterCurrent.IsCancellationRequested)
            {
                stopped = true;
                Record(item, DeploymentItemStatus.Blocked, stopReason, stoppedByUser: true);
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            Notify(item.Index, DeploymentTransferState.Deleting);
            try
            {
                await transport.DeleteAsync(profile, item.Operation.RemotePath, cancellationToken).ConfigureAwait(false);
                Record(item, DeploymentItemStatus.Succeeded);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Record(item, DeploymentItemStatus.Failed, exception.Message);
            }
        }

        return new DeploymentResult(results, stopped);
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
