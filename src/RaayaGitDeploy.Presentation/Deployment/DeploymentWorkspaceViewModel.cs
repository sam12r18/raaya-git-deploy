using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Deployment;

public sealed class DeploymentWorkspaceViewModel
{
    private readonly DeploymentDryRunViewModel _dryRun;
    private readonly DeploymentPlanner _planner;
    private readonly DeploymentExecutor _executor;
    private readonly IDeploymentHistoryStore _historyStore;
    private ServerProfile? _previewProfile;
    private DeploymentReviewSnapshot? _previewReview;
    private long _previewQueueVersion = -1;
    private ReviewedUploadFiles? _previewFiles;
    private int _executionInProgress;

    public DeploymentWorkspaceViewModel(DeploymentQueueViewModel queue, ServersViewModel servers, DeploymentDryRunViewModel dryRun, DeploymentPlanner planner, DeploymentExecutor executor, IDeploymentHistoryStore historyStore)
    {
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        Servers = servers ?? throw new ArgumentNullException(nameof(servers));
        _dryRun = dryRun ?? throw new ArgumentNullException(nameof(dryRun));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
    }

    public DeploymentQueueViewModel Queue { get; }
    public ServersViewModel Servers { get; }
    public DeploymentPlan? PreviewPlan { get; private set; }
    public DeploymentReviewSnapshot? PreviewReview => IsReviewCurrent ? _previewReview : null;
    public DeploymentResult? LastResult { get; private set; }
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

    public void ResetForRepositoryChange()
    {
        if (IsExecuting) throw new InvalidOperationException("Wait for the active deployment to finish before switching repositories.");
        Queue.Clear();
        InvalidateReview();
        LastResult = null;
    }

    public void PrepareRetry(DeploymentHistoryEntry entry, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(repositoryRoot)) throw new InvalidOperationException("Open the repository associated with this deployment before preparing a retry.");
        if (entry.Succeeded) throw new InvalidOperationException("Successful deployments do not need recovery.");

        var profile = Servers.Profiles.FirstOrDefault(item => item.Id == entry.ServerProfileId) ?? throw new InvalidOperationException("The server profile used by this deployment is no longer available. Restore or select the intended profile before retrying.");
        var retryablePaths = entry.Items.Where(item => item.Status is DeploymentItemStatus.Failed or DeploymentItemStatus.Blocked).Where(item => item.Operation.Kind == DeploymentOperationKind.Upload).Select(item => item.Operation.LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (retryablePaths.Length == 0) throw new InvalidOperationException("This failed deployment has no upload operations that can be safely re-queued automatically.");

        var normalizedRoot = Path.GetFullPath(repositoryRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (retryablePaths.Any(path => !Path.GetFullPath(path).StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("This deployment history contains files outside the currently open repository. Open the original repository before preparing a retry.");

        Queue.Clear();
        foreach (var localPath in retryablePaths) Queue.AddFile(localPath);
        Servers.SelectedProfile = profile;
        InvalidateReview();
        LastResult = null;
    }

    public async Task<DeploymentResult> ExecuteAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _executionInProgress, 1, 0) != 0) throw new InvalidOperationException("A deployment is already in progress.");
        try
        {
            var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select a server profile before deployment.");
            var preview = PreviewPlan ?? throw new InvalidOperationException("Run Dry Run before deployment.");
            if (!IsReviewCurrent) throw new InvalidOperationException("Deployment inputs changed after Dry Run. Run Dry Run again and review the updated plan before deploying.");

            var plan = _planner.Plan(repositoryRoot, profile.RemoteRoot, Queue.Items, dryRun: false);
            if (!preview.Operations.SequenceEqual(plan.Operations)) throw new InvalidOperationException("Deployment inputs changed after Dry Run. Run Dry Run again and review the updated plan before deploying.");

            IDisposable lease;
            try { lease = (_previewFiles ?? throw new InvalidOperationException("Run Dry Run again.")).AcquireValidated(cancellationToken); }
            catch { InvalidateReview(); throw; }
            using var reviewedFilesLease = lease;
            var startedAt = DateTimeOffset.UtcNow;
            var result = await _executor.ExecuteAsync(profile, plan, cancellationToken);
            LastResult = result;
            var entry = new DeploymentHistoryEntry(Guid.NewGuid().ToString("N"), startedAt, profile.Id, profile.DisplayName, result.Succeeded, result.Items);
            await _historyStore.AppendAsync(entry, cancellationToken);
            History = await _historyStore.LoadAsync(cancellationToken);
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

public sealed record DeploymentReviewSnapshot(string ServerProfileId, string ServerProfileName, string RemoteRoot, IReadOnlyList<DeploymentOperation> Operations, int UploadCount, int DeleteCount, IReadOnlyList<string> DestructiveRemotePaths)
{
    public bool RequiresExplicitConfirmation => DeleteCount > 0;
    public static DeploymentReviewSnapshot From(ServerProfile profile, DeploymentPlan plan)
    {
        var operations = plan.Operations.ToArray();
        var destructivePaths = operations.Where(operation => operation.Kind == DeploymentOperationKind.Delete).Select(operation => operation.RemotePath).Distinct(StringComparer.Ordinal).ToArray();
        return new DeploymentReviewSnapshot(profile.Id, profile.DisplayName, profile.RemoteRoot, operations, operations.Count(operation => operation.Kind == DeploymentOperationKind.Upload), destructivePaths.Length, destructivePaths);
    }
}
