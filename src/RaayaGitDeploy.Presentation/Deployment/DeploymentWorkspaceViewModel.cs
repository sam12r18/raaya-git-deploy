using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Deployment;

public sealed class DeploymentWorkspaceViewModel
{
    private readonly DeploymentDryRunViewModel _dryRun;
    private readonly DeploymentPlanner _planner;
    private readonly DeploymentExecutor _executor;
    private readonly IDeploymentHistoryStore _historyStore;
    private readonly IGitRepositoryService? _git;
    private ServerProfile? _previewProfile;
    private DeploymentReviewSnapshot? _previewReview;
    private long _previewQueueVersion = -1;
    private ReviewedUploadFiles? _previewFiles;
    private int _executionInProgress;

    public DeploymentWorkspaceViewModel(DeploymentQueueViewModel queue, ServersViewModel servers, DeploymentDryRunViewModel dryRun, DeploymentPlanner planner, DeploymentExecutor executor, IDeploymentHistoryStore historyStore, IGitRepositoryService? git = null)
    {
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        Servers = servers ?? throw new ArgumentNullException(nameof(servers));
        _dryRun = dryRun ?? throw new ArgumentNullException(nameof(dryRun));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
        _git = git;
    }

    public DeploymentQueueViewModel Queue { get; }
    public ServersViewModel Servers { get; }
    public DeploymentPlan? PreviewPlan { get; private set; }
    public DeploymentReviewSnapshot? PreviewReview => IsReviewCurrent ? _previewReview : null;
    public DeploymentResult? LastResult { get; private set; }
    public bool LastBaselineAdvanced { get; private set; }
    public IReadOnlyList<DeploymentHistoryEntry> History { get; private set; } = Array.Empty<DeploymentHistoryEntry>();
    public bool IsExecuting => Volatile.Read(ref _executionInProgress) != 0;
    public bool IsReviewCurrent => _previewReview is not null && PreviewPlan is not null && _previewProfile is not null && ReferenceEquals(Servers.SelectedProfile, _previewProfile) && Queue.Version == _previewQueueVersion;
    public int MissingUploadCount => _previewFiles?.MissingCount ?? 0;
    public bool CanDeploy => IsReviewCurrent && !IsExecuting && _previewFiles is not null && MissingUploadCount == 0;
    public string ReviewStatusMessage => _previewReview is null
        ? "Run Dry Run to create a reviewed deployment snapshot."
        : IsReviewCurrent
            ? MissingUploadCount > 0 ? $"{MissingUploadCount} upload file(s) were missing during Dry Run. Restore or remove them and run Dry Run again." : "Dry Run review is current and ready for deployment confirmation."
            : "Deployment inputs changed after Dry Run. Run Dry Run again before deploying.";

    public Task LoadServersAsync(CancellationToken cancellationToken) => Servers.LoadAsync(cancellationToken);
    public async Task LoadHistoryAsync(CancellationToken cancellationToken) => History = await _historyStore.LoadAsync(cancellationToken);
    public DeploymentPlan CreateDryRunPreview(string repositoryRoot) => _dryRun.Preview(repositoryRoot, Servers.SelectedProfile, Queue.Items);

    public void RefreshDryRunPreview(string repositoryRoot)
    {
        if (Queue.HistoryContext is not null) throw new InvalidOperationException("Run the pinned history selection Dry Run instead.");
        var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select a server profile before Dry Run.");
        InvalidateReview();
        var plan = CreateDryRunPreview(repositoryRoot);
        var files = ReviewedUploadFiles.Capture(plan);
        PreviewPlan = plan;
        _previewFiles = files;
        _previewProfile = profile;
        _previewQueueVersion = Queue.Version;
        _previewReview = DeploymentReviewSnapshot.From(profile, PreviewPlan);
    }

    public async Task RefreshPendingDryRunAsync(string repositoryRoot, PendingGitRange range, string targetFingerprint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (Queue.HistoryContext is { } history && (range != history.Range ||
            !string.Equals(targetFingerprint, history.TargetFingerprint, StringComparison.Ordinal)))
            throw new InvalidOperationException("This history queue is pinned to its reviewed HEAD and target. Clear and review it again.");
        var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select the intended server.");
        if (!string.Equals(ServerTargetIdentity.Fingerprint(profile), targetFingerprint, StringComparison.Ordinal) ||
            !string.Equals(Path.GetFullPath(repositoryRoot), Path.GetFullPath(range.RepositoryPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The target or repository changed. Run Pull & review for this destination again.");

        InvalidateReview();
        var context = new DeploymentPlanContext(range.RepositoryPath, range.Branch, range.FromHead, range.ToHead, profile.Id, targetFingerprint);
        await ValidateGitContextAsync(context, cancellationToken);
        var plan = CreateDryRunPreview(repositoryRoot);
        var coversAll = false;
        try
        {
            var expected = _planner.Plan(repositoryRoot, profile, range.RequiredItems, dryRun: true);
            var selected = plan.Operations.ToHashSet();
            coversAll = range.CanAdvanceBaseline && expected.Operations.Count > 0 && expected.Operations.All(selected.Contains);
        }
        catch (ArgumentException) { /* an excluded/unmapped pending path cannot establish full coverage */ }
        catch (InvalidOperationException) { /* an excluded/unmapped pending path cannot establish full coverage */ }

        if (Servers.SelectedProfile != profile)
            throw new InvalidOperationException("Server changed during review. Run Dry Run again.");
        var planWithContext = plan with { Context = context with { CoversAllGitChanges = coversAll } };
        var files = ReviewedUploadFiles.Capture(planWithContext);
        PreviewPlan = planWithContext;
        _previewFiles = files;
        _previewProfile = profile;
        _previewQueueVersion = Queue.Version;
        _previewReview = DeploymentReviewSnapshot.From(profile, planWithContext);
    }

    private async Task ValidateGitContextAsync(DeploymentPlanContext context, CancellationToken cancellationToken)
    {
        var git = _git ?? throw new InvalidOperationException("Git review service is required for a deployment range.");
        var current = await git.GetContextAsync(context.RepositoryPath, cancellationToken);
        if (!string.Equals(current.BranchName, context.Branch, StringComparison.Ordinal) ||
            !string.Equals(current.HeadSha, context.ToHead, StringComparison.Ordinal))
            throw new InvalidOperationException("Git HEAD or branch changed after review. Run Pull & review and Dry Run again.");
        var changes = await git.GetWorkingTreeChangesAsync(context.RepositoryPath, cancellationToken);
        if (changes.Any(change => change.Kind != GitChangeKind.Untracked))
            throw new InvalidOperationException("Tracked files changed after review. Commit or restore them before deploying a Git range.");
        if (Queue.HistoryContext is not null)
        {
            var fileComparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var deletion in Queue.Items.Where(item => item.Action == DeploymentQueueAction.Delete))
            {
                var relative = Path.GetRelativePath(context.RepositoryPath, deletion.LocalPath).Replace('\\', '/');
                if (File.Exists(deletion.LocalPath) || Directory.Exists(deletion.LocalPath) ||
                    changes.Any(change => string.Equals(change.Path, relative, fileComparer) ||
                        change.Path.StartsWith(relative + "/", fileComparer) || relative.StartsWith(change.Path + "/", fileComparer)))
                    throw new InvalidOperationException($"A local file or directory now occupies the selected deletion path: {deletion.LocalPath}. Clear the queue and review again.");
            }
            foreach (var upload in Queue.Items.Where(item => item.Action == DeploymentQueueAction.Upload))
            {
                var relative = Path.GetRelativePath(context.RepositoryPath, upload.LocalPath);
                var local = context.RepositoryPath;
                foreach (var part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.None))
                {
                    if (part is ".." or "." || string.IsNullOrEmpty(part))
                        throw new InvalidOperationException("History upload path escapes the repository.");
                    local = Path.Combine(local, part);
                    if (File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint))
                        throw new InvalidOperationException($"History upload path traverses a symbolic link or junction: {local}.");
                }
            }
            if (await git.GetContextAsync(context.RepositoryPath, cancellationToken) != current)
                throw new InvalidOperationException("Git changed while the history selection was being reviewed.");
        }
    }

    public void ResetForRepositoryChange()
    {
        if (IsExecuting) throw new InvalidOperationException("Wait for the active deployment to finish before switching repositories.");
        Queue.Clear();
        InvalidateReview();
        LastResult = null;
        LastBaselineAdvanced = false;
    }

    public void PrepareRetry(DeploymentHistoryEntry entry, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(repositoryRoot)) throw new InvalidOperationException("Open the repository associated with this deployment before preparing a retry.");
        if (entry.Succeeded) throw new InvalidOperationException("Successful deployments do not need recovery.");

        var profile = Servers.Profiles.FirstOrDefault(item => item.Id == entry.ServerProfileId) ?? throw new InvalidOperationException("The server profile used by this deployment is no longer available. Restore or select the intended profile before retrying.");
        if (entry.ServerTargetFingerprint is not null && !string.Equals(entry.ServerTargetFingerprint, ServerTargetIdentity.Fingerprint(profile), StringComparison.Ordinal))
            throw new InvalidOperationException("The original server destination or folder mapping has changed. Prepare a fresh deployment plan instead of retrying.");
        var retryablePaths = entry.Items.Where(item => item.Status is DeploymentItemStatus.Failed or DeploymentItemStatus.Blocked).Where(item => item.Operation.Kind == DeploymentOperationKind.Upload).Select(item => item.Operation.LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (retryablePaths.Length == 0) throw new InvalidOperationException("This failed deployment has no upload operations that can be safely re-queued automatically.");

        var normalizedRoot = Path.GetFullPath(repositoryRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (retryablePaths.Any(path => !Path.GetFullPath(path).StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("This deployment history contains files outside the currently open repository. Open the original repository before preparing a retry.");

        // A history selection records the same pinned HEAD as both endpoints. Keep this pin during recovery.
        if (entry.FromHead is not null && entry.FromHead == entry.ToHead && entry.Branch is not null && entry.RepositoryPath is not null)
        {
            if (!string.Equals(Path.GetFullPath(repositoryRoot), Path.GetFullPath(entry.RepositoryPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Open the original history-selection repository before retrying.");
            Queue.Clear();
            Queue.AddHistorySelection(new HistoryDeploymentPreview(
                new GitRepositoryContext(entry.RepositoryPath, entry.Branch, entry.FromHead),
                retryablePaths.Select(localPath => new GitChange(Path.GetRelativePath(repositoryRoot, localPath).Replace('\\', '/'), GitChangeKind.Modified)).ToArray(), 1),
                ServerTargetIdentity.Fingerprint(profile));
        }
        else
        {
            Queue.Clear();
            foreach (var localPath in retryablePaths) Queue.AddFile(localPath);
        }
        Servers.SelectedProfile = profile;
        InvalidateReview();
        LastResult = null;
        LastBaselineAdvanced = false;
    }

    public async Task<DeploymentResult> ExecuteAsync(string repositoryRoot, CancellationToken cancellationToken, CancellationToken stopAfterCurrent = default)
    {
        if (Interlocked.CompareExchange(ref _executionInProgress, 1, 0) != 0) throw new InvalidOperationException("A deployment is already in progress.");
        try
        {
            var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select a server profile before deployment.");
            var preview = PreviewPlan ?? throw new InvalidOperationException("Run Dry Run before deployment.");
            if (!IsReviewCurrent) throw new InvalidOperationException("Deployment inputs changed after Dry Run. Run Dry Run again and review the updated plan before deploying.");

            LastBaselineAdvanced = false;
            var plan = _planner.Plan(repositoryRoot, profile, Queue.Items, dryRun: false);
            if (preview.Context is { } reviewedContext)
            {
                if (!string.Equals(reviewedContext.RepositoryPath, repositoryRoot, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(reviewedContext.ServerTargetFingerprint, ServerTargetIdentity.Fingerprint(profile), StringComparison.Ordinal))
                    throw new InvalidOperationException("The reviewed destination changed. Run Dry Run again.");
                await ValidateGitContextAsync(reviewedContext, cancellationToken);
                plan = plan with { Context = reviewedContext };
            }
            if (!preview.Operations.SequenceEqual(plan.Operations)) throw new InvalidOperationException("Deployment inputs changed after Dry Run. Run Dry Run again and review the updated plan before deploying.");

            IDisposable lease;
            try { lease = (_previewFiles ?? throw new InvalidOperationException("Run Dry Run again.")).AcquireValidated(cancellationToken); }
            catch { InvalidateReview(); throw; }
            using var reviewedFilesLease = lease;
            var startedAt = DateTimeOffset.UtcNow;
            var result = await _executor.ExecuteAsync(profile, plan, cancellationToken, stopAfterCurrent);
            LastResult = result;
            var context = plan.Context;
            var advance = false;
            if (result.Succeeded && context is { CoversAllGitChanges: true } completeContext)
            {
                try { await ValidateGitContextAsync(completeContext, CancellationToken.None); advance = true; }
                catch (Exception) { /* remote operations finished, but the Git baseline is no longer provable */ }
            }
            var entry = new DeploymentHistoryEntry(Guid.NewGuid().ToString("N"), startedAt, profile.Id, profile.DisplayName, result.Succeeded, result.Items,
                context?.RepositoryPath, context?.Branch, context?.FromHead, context?.ToHead, DateTimeOffset.UtcNow,
                ServerTargetFingerprint: ServerTargetIdentity.Fingerprint(profile), BaselineAdvanced: advance);
            await _historyStore.AppendAsync(entry, CancellationToken.None);
            LastBaselineAdvanced = advance;
            History = await _historyStore.LoadAsync(CancellationToken.None);
            return result;
        }
        finally { Interlocked.Exchange(ref _executionInProgress, 0); }
    }

    private void InvalidateReview()
    {
        PreviewPlan = null;
        _previewReview = null;
        _previewProfile = null;
        _previewQueueVersion = -1;
        _previewFiles = null;
    }
}

public sealed record DeploymentReviewSnapshot(string ServerProfileId, string ServerProfileName, string RemoteRoot, IReadOnlyList<DeploymentOperation> Operations, int UploadCount, int DeleteCount, IReadOnlyList<string> DestructiveRemotePaths, DeploymentPlanContext? Context = null)
{
    public bool RequiresExplicitConfirmation => DeleteCount > 0;
    public static DeploymentReviewSnapshot From(ServerProfile profile, DeploymentPlan plan)
    {
        var operations = plan.Operations.ToArray();
        var destructivePaths = operations.Where(operation => operation.Kind == DeploymentOperationKind.Delete).Select(operation => operation.RemotePath).Distinct(StringComparer.Ordinal).ToArray();
        return new DeploymentReviewSnapshot(profile.Id, profile.DisplayName, profile.RemoteRoot, operations, operations.Count(operation => operation.Kind == DeploymentOperationKind.Upload), destructivePaths.Length, destructivePaths, plan.Context);
    }
}
