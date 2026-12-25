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
    private string? _previewTargetFingerprint;
    private DeploymentReviewSnapshot? _previewReview;
    private long _previewQueueVersion = -1;
    private ReviewedUploadFiles? _previewFiles;
    private int _executionInProgress;
    private string? _manualBrowserRoot;
    private IReadOnlyList<string>? _manualBrowserFiles;
    private bool _manualBrowserSensitiveApproved;
    private IReadOnlyList<DeploymentOperation> _directExclusions = [];
    private IReadOnlyList<string> _projectExclusions=[];

    public void ConfigureProjectExclusions(IEnumerable<string>? rules)
    {
        if(IsExecuting)throw new InvalidOperationException("Wait until deployment finishes before changing exclusion rules.");
        var normalized=ProjectPathExclusions.Normalize(rules);
        if(_projectExclusions.SequenceEqual(normalized,StringComparer.OrdinalIgnoreCase))return;
        _projectExclusions=normalized;InvalidateReview();
    }

    private bool SameProjectExclusions(DeploymentWorkspaceViewModel other)=>_projectExclusions.SequenceEqual(other._projectExclusions,StringComparer.OrdinalIgnoreCase);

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
    public bool IsReviewCurrent => _previewReview is not null && PreviewPlan is not null && _previewProfile is not null && ReferenceEquals(Servers.SelectedProfile, _previewProfile) && TargetMatchesReview() && Queue.Version == _previewQueueVersion;
    private bool TargetMatchesReview()
    {
        try { return _previewProfile is not null && _previewTargetFingerprint == ServerTargetIdentity.Fingerprint(_previewProfile); }
        catch (ArgumentException) { return false; }
    }
    public int MissingUploadCount => _previewFiles?.MissingCount ?? 0;
    public bool CanDeploy => IsReviewCurrent && !IsExecuting && _previewFiles is not null && MissingUploadCount == 0;
    public string ReviewStatusMessage => _previewReview is null
        ? "Run Dry Run to create a reviewed deployment snapshot."
        : IsReviewCurrent
            ? MissingUploadCount > 0 ? $"{MissingUploadCount} upload file(s) were missing during Dry Run. Restore or remove them and run Dry Run again." : "Dry Run review is current and ready for deployment confirmation."
            : "Deployment inputs changed after Dry Run. Run Dry Run again before deploying.";

    public Task LoadServersAsync(CancellationToken cancellationToken) => Servers.LoadAsync(cancellationToken);
    /// <summary>Review an upload-only selection without altering an existing queue or active destination.</summary>
    public async Task<DeploymentWorkspaceViewModel> PrepareDirectUploadAsync(HistoryDeploymentPreview selection, ServerProfile target, CancellationToken token)
    {
        if (IsExecuting) throw new InvalidOperationException("Wait for the active deployment.");
        if (!Servers.Profiles.Contains(target)) throw new InvalidOperationException("Select an available target.");
        var uploads = selection.Changes.Where(change => change.Kind != GitChangeKind.Deleted).ToArray();
        if (uploads.Length == 0) throw new InvalidOperationException("No uploadable files selected. Remote deletion is available only in the advanced queue.");
        var direct = new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(), Servers.ForReview(target),
            _dryRun, _planner, _executor, _historyStore, _git);
        direct.ConfigureProjectExclusions(_projectExclusions);
        direct.Queue.AddHistorySelection(selection with { Changes = uploads }, ServerTargetIdentity.Fingerprint(target));
        direct._directExclusions = direct.DirectDeletionExclusions(selection.Context.RootPath,
            selection.Changes.Where(change => change.Kind == GitChangeKind.Deleted).Select(change => change.Path));
        var pin = direct.Queue.HistoryContext!;
        await direct.RefreshPendingDryRunAsync(selection.Context.RootPath, pin.Range, pin.TargetFingerprint, token, includeDirectExclusions: true, verifySelectedHeadFilesOnly: selection.VerifySelectedHeadFilesOnly);
        if (!direct.CanDeploy || direct.PreviewReview?.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Delete) != false)
            throw new InvalidOperationException("This upload selection is incomplete or contains a deletion.");
        return direct;
    }

    /// <summary>Review explicit filesystem uploads, including ignored and generated files, without requiring Git cleanliness.</summary>
    public Task<DeploymentWorkspaceViewModel> PrepareProjectFilesUploadAsync(string root, IReadOnlyList<string> selected, ServerProfile target, CancellationToken token)
    {
        if (IsExecuting || !Servers.Profiles.Contains(target))
            throw new InvalidOperationException("Select an available target when no deployment is active.");
        token.ThrowIfCancellationRequested();
        var direct = new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(), Servers.ForReview(target),
            _dryRun, _planner, _executor, _historyStore, _git);
        direct.ConfigureProjectExclusions(_projectExclusions);
        direct._manualBrowserRoot = Path.GetFullPath(root);
        direct._manualBrowserFiles = selected.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        direct.Queue.AddManualBrowserFiles(direct._manualBrowserRoot, direct._manualBrowserFiles);
        var errors = new List<string>();
        foreach (var item in direct.Queue.Items)
        {
            try { _planner.Plan(root, target, new[] { item }, dryRun: true,exclusions:_projectExclusions); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { errors.Add($"{Path.GetRelativePath(root, item.LocalPath)}: {ex.Message}"); }
        }
        if (errors.Count != 0)
            throw new InvalidOperationException("Selected paths cannot be mapped. Cancel and deselect these files or update the project folder mappings.\n" + string.Join("\n", errors));
        direct.RefreshDryRunPreview(root);
        if (!direct.CanDeploy || direct.PreviewReview?.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Delete) != false)
            throw new InvalidOperationException("This upload selection is incomplete or stale.");
        return Task.FromResult(direct);
    }

    public async Task<DeploymentResult> ExecuteProjectFilesUploadAsync(DeploymentWorkspaceViewModel direct, string repositoryRoot,
        bool sensitiveConfirmed, CancellationToken token, CancellationToken stopAfterCurrent = default, IProgress<DeploymentTransferProgress>? progress = null)
    {
        if (Interlocked.CompareExchange(ref _executionInProgress, 1, 0) != 0)
            throw new InvalidOperationException("A deployment is already in progress.");
        try
        {
            if (!SameProjectExclusions(direct)||!direct.CanDeploy || direct._manualBrowserFiles is not { } files || direct._manualBrowserRoot != Path.GetFullPath(repositoryRoot) ||
                direct.PreviewReview?.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Delete) != false || direct.Servers.SelectedProfile is not { } target || !Servers.Profiles.Contains(target))
                throw new InvalidOperationException("Project file or target review is stale. Review again.");
            if (!sensitiveConfirmed && direct.PreviewReview!.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Upload &&
                ProjectFileBrowser.IsSensitivePath(Path.GetRelativePath(repositoryRoot, operation.LocalPath))))
                throw new InvalidOperationException("Explicitly confirm sensitive-file transfer.");
            direct._manualBrowserSensitiveApproved = sensitiveConfirmed;
            var result = await direct.ExecuteAsync(repositoryRoot, token, stopAfterCurrent, sensitiveConfirmed, progress);
            LastResult = result;
            LastBaselineAdvanced = false;
            History = direct.History;
            InvalidateReview();
            return result;
        }
        finally { Interlocked.Exchange(ref _executionInProgress, 0); }
    }

    /// <summary>Review only selected queue rows, keeping original source, queue, and destination intact.</summary>
    public async Task<DeploymentWorkspaceViewModel> PrepareSelectedQueueUploadAsync(GitRepositoryContext context,
        IReadOnlyList<DeploymentQueueItem> selected, ServerProfile target, long expectedVersion, CancellationToken token)
    {
        if (IsExecuting || Queue.Version != expectedVersion || selected.Count == 0 || selected.Any(item => !Queue.Items.Contains(item)))
            throw new InvalidOperationException("Queue selection changed. Select the intended files again.");
        if (!Servers.Profiles.Contains(target))
            throw new InvalidOperationException("Select an available target.");
        if (Queue.HistoryContext is { } queued &&
            (queued.Range.RepositoryPath != context.RootPath || queued.Range.Branch != context.BranchName || queued.Range.ToHead != context.HeadSha))
            throw new InvalidOperationException("The selected queue belongs to another repository or HEAD. Recreate it before uploading.");
        var uploads = selected.Where(item => item.Action == DeploymentQueueAction.Upload).Distinct().ToArray();
        if (uploads.Length == 0) throw new InvalidOperationException("Choose at least one upload file. Direct upload does not delete remote files.");
        // Report every individually blocked selected row. Never fall back to the root or silently omit it.
        var errors = new List<string>();
        foreach (var item in uploads)
        {
            try { _planner.Plan(context.RootPath, target, new[] { item }, dryRun: true,exclusions:_projectExclusions); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { errors.Add($"{Path.GetRelativePath(context.RootPath, Path.GetFullPath(item.LocalPath, context.RootPath))}: {ex.Message}"); }
        }
        if (errors.Count != 0)
            throw new InvalidOperationException("Selected paths cannot be mapped. Cancel and deselect these rows or update the project folder mappings, then try again.\n" + string.Join("\n", errors));
        var direct = new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(), Servers.ForReview(target),
            _dryRun, _planner, _executor, _historyStore, _git);
        direct.ConfigureProjectExclusions(_projectExclusions);
        direct._directExclusions = DirectDeletionExclusions(context.RootPath,
            selected.Where(item => item.Action == DeploymentQueueAction.Delete).Select(item => item.LocalPath));
        if (Queue.HistoryContext is null && uploads.All(item => item.Source == DeploymentQueueSource.ProjectBrowser))
        {
            direct.Queue.AddProjectFiles(context.RootPath, uploads.Select(item =>
                Path.GetRelativePath(context.RootPath, item.LocalPath).Replace('\\', '/')).ToArray());
            direct.RefreshDryRunPreview(context.RootPath, includeDirectExclusions: true);
        }
        else
        {
            direct.Queue.AddSelectedUploadItems(context, uploads, ServerTargetIdentity.Fingerprint(target));
            var pin = direct.Queue.HistoryContext!;
            await direct.RefreshPendingDryRunAsync(context.RootPath, pin.Range, pin.TargetFingerprint, token, includeDirectExclusions: true);
        }
        if (!direct.CanDeploy || direct.PreviewReview?.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Delete) != false || Queue.Version != expectedVersion)
            throw new InvalidOperationException("This selected queue upload is incomplete or stale.");
        return direct;
    }

    /// <summary>Execute precisely the reviewed subset without replacing the advanced queue or its target.</summary>
    public async Task<DeploymentResult> ExecuteSelectedQueueUploadAsync(DeploymentWorkspaceViewModel direct,
        string repositoryRoot, long expectedVersion, IReadOnlyList<DeploymentQueueItem> selected, bool removeSuccessful,
        CancellationToken token, CancellationToken stopAfterCurrent = default, bool sensitiveConfirmed = false, IProgress<DeploymentTransferProgress>? progress = null)
    {
        if (Interlocked.CompareExchange(ref _executionInProgress, 1, 0) != 0)
            throw new InvalidOperationException("A deployment is already in progress.");
        try
        {
            var uploads = selected.Where(item => item.Action == DeploymentQueueAction.Upload).Distinct().ToArray();
            if (!SameProjectExclusions(direct)||Queue.Version != expectedVersion || selected.Any(item => !Queue.Items.Contains(item)) ||
                !direct.CanDeploy || direct.PreviewReview?.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Delete) != false ||
                direct.Servers.SelectedProfile is not { } target || !Servers.Profiles.Contains(target))
                throw new InvalidOperationException("Queue or target changed after review. Review again.");
            var normalized = uploads.Select(item => item with { LocalPath = Path.GetFullPath(item.LocalPath, repositoryRoot) });
            if (!normalized.SequenceEqual(direct.Queue.Items))
                throw new InvalidOperationException("The reviewed subset is not the selected queue.");
            var result = await direct.ExecuteAsync(repositoryRoot, token, stopAfterCurrent, sensitiveConfirmed, progress);
            LastResult = result;
            LastBaselineAdvanced = false;
            History = direct.History;
            if (removeSuccessful)
            {
                var succeeded = result.Items.Where(item => item.Operation.Kind == DeploymentOperationKind.Upload && item.Status == DeploymentItemStatus.Succeeded)
                    .Select(item => item.Operation.LocalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var item in uploads.Where(item => succeeded.Contains(Path.GetFullPath(item.LocalPath, repositoryRoot))))
                    Queue.Remove(item);
            }
            // The original advanced queue may have a different target and remains independent.
            InvalidateReview();
            return result;
        }
        finally { Interlocked.Exchange(ref _executionInProgress, 0); }
    }

    /// <summary>Execute the reviewed commit selection without modifying the separate advanced queue.</summary>
    public async Task<DeploymentResult> ExecuteQuickDirectUploadAsync(DeploymentWorkspaceViewModel direct,string repositoryRoot,
        bool sensitiveConfirmed,CancellationToken token,CancellationToken stopAfterCurrent=default,IProgress<DeploymentTransferProgress>? progress=null)
    {
        if(Interlocked.CompareExchange(ref _executionInProgress,1,0)!=0)
            throw new InvalidOperationException("A deployment is already in progress.");
        try{
            if(!SameProjectExclusions(direct)||!direct.CanDeploy || direct.Queue.HistoryContext is not { } pin ||
                !string.Equals(Path.GetFullPath(repositoryRoot),Path.GetFullPath(pin.Range.RepositoryPath),StringComparison.OrdinalIgnoreCase)||
                direct.PreviewReview?.Operations.Any(operation=>operation.Kind==DeploymentOperationKind.Delete)!=false||
                direct.Servers.SelectedProfile is not { } target || !Servers.Profiles.Contains(target))
                throw new InvalidOperationException("Quick upload review changed. Review again.");
            if(!sensitiveConfirmed&&direct.PreviewReview!.Operations.Any(operation=>operation.Kind==DeploymentOperationKind.Upload&&
                ProjectFileBrowser.IsSensitivePath(Path.GetRelativePath(repositoryRoot,operation.LocalPath))))
                throw new InvalidOperationException("Explicitly confirm sensitive-file transfer.");
            var result=await direct.ExecuteAsync(repositoryRoot,token,stopAfterCurrent,sensitiveConfirmed,progress);
            LastResult=result;LastBaselineAdvanced=false;History=direct.History;
            InvalidateReview();
            return result;
        }finally{Interlocked.Exchange(ref _executionInProgress,0);}
    }

    /// <summary>Adopt exactly the reviewed file snapshot; do not capture changed files after user confirmation.</summary>
    public void AdoptDirectUpload(DeploymentWorkspaceViewModel direct, bool replaceQueue)
    {
        if (IsExecuting || direct.IsExecuting || !SameProjectExclusions(direct)||!direct.CanDeploy || direct.Queue.HistoryContext is not { } pin ||
            direct.PreviewReview?.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Delete) != false || direct.PreviewPlan is null ||
            direct.Servers.SelectedProfile is not { } target || !Servers.Profiles.Contains(target))
            throw new InvalidOperationException("Direct upload review is stale. Review again.");
        if (Queue.Items.Count > 0 && !replaceQueue)
            throw new InvalidOperationException("Explicitly replace the existing queue before direct upload.");
        Queue.AdoptReviewedUpload(direct.Queue);
        Servers.SelectedProfile = target;
        PreviewPlan = direct.PreviewPlan;
        _directExclusions = direct._directExclusions;
        _previewFiles = direct._previewFiles;
        _previewProfile = target;
        _previewTargetFingerprint = direct._previewTargetFingerprint;
        _previewQueueVersion = Queue.Version;
        _previewReview = direct._previewReview;
    }

    public async Task LoadHistoryAsync(CancellationToken cancellationToken) => History = await _historyStore.LoadAsync(cancellationToken);
    public async Task<IReadOnlyList<DeploymentHistoryEntry>> ReadProjectHistoryAsync(string root, CancellationToken token) =>
        ProjectDeploymentHistory.ForRepository(await _historyStore.LoadAsync(token), root);
    private IReadOnlyList<DeploymentOperation> DirectDeletionExclusions(string root, IEnumerable<string> paths)
    {
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(path =>
        {
            var full = Path.GetFullPath(path, root);
            var relative = Path.GetRelativePath(root, full);
            if (relative is "." or ".." || Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("The selected deletion path is outside the repository.");
            var rule=ProjectPathExclusions.Match(_projectExclusions,relative);
            return rule is null?new DeploymentOperation(DeploymentOperationKind.Skip, full, "", "Direct upload does not delete remote files."):
                new DeploymentOperation(DeploymentOperationKind.Skip,full,"",ProjectPathExclusions.Reason(rule),ProjectExcluded:true);
        }).ToArray();
    }
    private DeploymentPlan IncludeDirectExclusions(DeploymentPlan plan) => _directExclusions.Count == 0 ? plan :
        plan with { Operations = plan.Operations.Concat(_directExclusions).ToArray() };
    public DeploymentPlan CreateDryRunPreview(string repositoryRoot) => IncludeDirectExclusions(_dryRun.Preview(repositoryRoot, Servers.SelectedProfile, Queue.Items,_projectExclusions));

    private void ValidateProjectBrowserQueueFiles(string repositoryRoot)
    {
        foreach (var item in Queue.Items.Where(item => item.Source == DeploymentQueueSource.ProjectBrowser&&ProjectPathExclusions.Match(_projectExclusions,Path.GetRelativePath(repositoryRoot,item.LocalPath)) is null))
            ProjectFileBrowser.ValidateFile(repositoryRoot, Path.GetRelativePath(repositoryRoot, item.LocalPath).Replace('\\', '/'));
    }

    public void RefreshDryRunPreview(string repositoryRoot, bool includeDirectExclusions = false)
    {
        if (!includeDirectExclusions) _directExclusions = [];
        if (Queue.HistoryContext is not null) throw new InvalidOperationException("Run the pinned history selection Dry Run instead.");
        var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select a server profile before Dry Run.");
        InvalidateReview();
        ValidateProjectBrowserQueueFiles(repositoryRoot);
        var plan = CreateDryRunPreview(repositoryRoot);
        var files = ReviewedUploadFiles.Capture(plan);
        PreviewPlan = plan;
        _previewFiles = files;
        _previewProfile = profile;
        _previewTargetFingerprint = ServerTargetIdentity.Fingerprint(profile);
        _previewQueueVersion = Queue.Version;
        _previewReview = DeploymentReviewSnapshot.From(profile, PreviewPlan);
    }

    public async Task RefreshPendingDryRunAsync(string repositoryRoot, PendingGitRange range, string targetFingerprint, CancellationToken cancellationToken, bool includeDirectExclusions = false, bool verifySelectedHeadFilesOnly = false)
    {
        if (!includeDirectExclusions) _directExclusions = [];
        ArgumentNullException.ThrowIfNull(range);
        if (Queue.HistoryContext is { } history && (range != history.Range ||
            !string.Equals(targetFingerprint, history.TargetFingerprint, StringComparison.Ordinal)))
            throw new InvalidOperationException("This history queue is pinned to its reviewed HEAD and target. Clear and review it again.");
        var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select the intended server.");
        if (!string.Equals(ServerTargetIdentity.Fingerprint(profile), targetFingerprint, StringComparison.Ordinal) ||
            !string.Equals(Path.GetFullPath(repositoryRoot), Path.GetFullPath(range.RepositoryPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The target or repository changed. Run Pull & review for this destination again.");

        InvalidateReview();
        if (verifySelectedHeadFilesOnly && (range.CanAdvanceBaseline || Queue.HistoryContext is null ||
            Queue.Items.Any(item => item.Source != DeploymentQueueSource.GitSelection || item.Action != DeploymentQueueAction.Upload)))
            throw new InvalidOperationException("Selected-file verification is restricted to direct committed history uploads.");
        var context = new DeploymentPlanContext(range.RepositoryPath, range.Branch, range.FromHead, range.ToHead, profile.Id, targetFingerprint,
            VerifySelectedHeadFilesOnly: verifySelectedHeadFilesOnly);
        ValidateProjectBrowserQueueFiles(repositoryRoot);
        var plan = CreateDryRunPreview(repositoryRoot);
        await ValidateGitContextAsync(context, cancellationToken, plan);
        var coversAll = false;
        try
        {
            var expected = _planner.Plan(repositoryRoot, profile, range.RequiredItems, dryRun: true,exclusions:_projectExclusions);
            var selected = plan.Operations.ToHashSet();
            coversAll = !verifySelectedHeadFilesOnly && range.CanAdvanceBaseline && !expected.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Skip) &&
                !plan.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Skip) && !Queue.Items.Any(item => item.Source == DeploymentQueueSource.ProjectBrowser) && expected.Operations.Count > 0 && expected.Operations.All(selected.Contains);
        }
        catch (ArgumentException) { /* an excluded/unmapped pending path cannot establish full coverage */ }
        catch (InvalidOperationException) { /* an excluded/unmapped pending path cannot establish full coverage */ }

        if (Servers.SelectedProfile != profile)
            throw new InvalidOperationException("Server changed during review. Run Dry Run again.");
        var planWithContext = plan with { Context = context with { CoversAllGitChanges = coversAll } };
        var files = ReviewedUploadFiles.Capture(planWithContext);
        if (verifySelectedHeadFilesOnly)
        {
            // Validate again with the exact captured bytes read-locked before offering confirmation.
            using var lease = files.AcquireValidated(cancellationToken);
            await ValidateGitContextAsync(context, cancellationToken, planWithContext);
        }
        PreviewPlan = planWithContext;
        _previewFiles = files;
        _previewProfile = profile;
        _previewTargetFingerprint = ServerTargetIdentity.Fingerprint(profile);
        _previewQueueVersion = Queue.Version;
        _previewReview = DeploymentReviewSnapshot.From(profile, planWithContext);
    }

    private async Task ValidateGitContextAsync(DeploymentPlanContext context, CancellationToken cancellationToken, DeploymentPlan? plan = null)
    {
        var git = _git ?? throw new InvalidOperationException("Git review service is required for a deployment range.");
        var current = await git.GetContextAsync(context.RepositoryPath, cancellationToken);
        if (!string.Equals(current.BranchName, context.Branch, StringComparison.Ordinal) ||
            !string.Equals(current.HeadSha, context.ToHead, StringComparison.Ordinal))
            throw new InvalidOperationException("Git HEAD or branch changed after review. Run Pull & review and Dry Run again.");
        var changes = await git.GetWorkingTreeChangesAsync(context.RepositoryPath, cancellationToken);
        if (context.VerifySelectedHeadFilesOnly)
        {
            if (plan is null || Queue.HistoryContext is null || context.CoversAllGitChanges)
                throw new InvalidOperationException("Selected history verification requires its exact reviewed upload plan.");
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            bool Collides(string left, string right) => left.Equals(right, comparison) ||
                left.StartsWith(right + "/", comparison) || right.StartsWith(left + "/", comparison);
            var dirty = new List<string>();
            foreach (var upload in plan.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Upload))
            {
                var relative = Path.GetRelativePath(context.RepositoryPath, upload.LocalPath).Replace('\\', '/');
                ProjectFileBrowser.ValidateFile(context.RepositoryPath, relative);
                if (changes.Any(change => Collides(relative, change.Path) || (change.OriginalPath is not null && Collides(relative, change.OriginalPath))) ||
                    !await git.IsSelectedHeadFileCleanAsync(context.RepositoryPath, context.ToHead, relative, cancellationToken))
                    dirty.Add(relative);
            }
            if (dirty.Count > 0)
                throw new InvalidOperationException("Selected committed files have local changes: " + string.Join(", ", dirty) +
                    ". Deselect these files to transfer clean selections, or use Project files to explicitly upload local edits.");
            if (await git.GetContextAsync(context.RepositoryPath, cancellationToken) != current)
                throw new InvalidOperationException("Git changed while the selected history files were being verified.");
            return;
        }
        if (changes.Any(change => change.Kind != GitChangeKind.Untracked))
            throw new InvalidOperationException("Tracked files changed after review. Commit or restore them before deploying a Git range.");
        if (Queue.HistoryContext is not null)
        {
            var fileComparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var deletion in Queue.Items.Where(item => item.Action == DeploymentQueueAction.Delete&&ProjectPathExclusions.Match(_projectExclusions,Path.GetRelativePath(context.RepositoryPath,item.LocalPath)) is null))
            {
                var relative = Path.GetRelativePath(context.RepositoryPath, deletion.LocalPath).Replace('\\', '/');
                if (File.Exists(deletion.LocalPath) || Directory.Exists(deletion.LocalPath) ||
                    changes.Any(change => string.Equals(change.Path, relative, fileComparer) ||
                        change.Path.StartsWith(relative + "/", fileComparer) || relative.StartsWith(change.Path + "/", fileComparer)))
                    throw new InvalidOperationException($"A local file or directory now occupies the selected deletion path: {deletion.LocalPath}. Clear the queue and review again.");
            }
            foreach (var upload in Queue.Items.Where(item => item.Action == DeploymentQueueAction.Upload&&ProjectPathExclusions.Match(_projectExclusions,Path.GetRelativePath(context.RepositoryPath,item.LocalPath)) is null))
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
        _projectExclusions=[];
        _directExclusions = [];
        InvalidateReview();
        LastResult = null;
        LastBaselineAdvanced = false;
        History = [];
    }

    public void PrepareRetry(DeploymentHistoryEntry entry, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(repositoryRoot)) throw new InvalidOperationException("Open the repository associated with this deployment before preparing a retry.");
        if (entry.RepositoryPath is not null && !ProjectDeploymentHistory.SameRepository(entry.RepositoryPath, repositoryRoot))
            throw new InvalidOperationException("Open the original repository before preparing a retry.");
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
        _directExclusions = [];
        InvalidateReview();
        LastResult = null;
        LastBaselineAdvanced = false;
    }

    public async Task<DeploymentResult> ExecuteAsync(string repositoryRoot, CancellationToken cancellationToken, CancellationToken stopAfterCurrent = default, bool sensitiveConfirmed = false, IProgress<DeploymentTransferProgress>? progress = null)
    {
        if (Interlocked.CompareExchange(ref _executionInProgress, 1, 0) != 0) throw new InvalidOperationException("A deployment is already in progress.");
        try
        {
            var profile = Servers.SelectedProfile ?? throw new InvalidOperationException("Select a server profile before deployment.");
            var preview = PreviewPlan ?? throw new InvalidOperationException("Run Dry Run before deployment.");
            if (!IsReviewCurrent) throw new InvalidOperationException("Deployment inputs changed after Dry Run. Run Dry Run again and review the updated plan before deploying.");

            LastBaselineAdvanced = false;
            var plan = IncludeDirectExclusions(_planner.Plan(repositoryRoot, profile, Queue.Items, dryRun: false,exclusions:_projectExclusions));
            if (!sensitiveConfirmed && plan.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Upload &&
                ProjectFileBrowser.IsSensitivePath(Path.GetRelativePath(repositoryRoot, operation.LocalPath))))
                throw new InvalidOperationException("Explicitly confirm sensitive-file transfer.");
            ValidateProjectBrowserQueueFiles(repositoryRoot);
            if (preview.Context is { } reviewedContext)
            {
                if (!string.Equals(reviewedContext.RepositoryPath, repositoryRoot, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(reviewedContext.ServerTargetFingerprint, ServerTargetIdentity.Fingerprint(profile), StringComparison.Ordinal))
                    throw new InvalidOperationException("The reviewed destination changed. Run Dry Run again.");
                await ValidateGitContextAsync(reviewedContext, cancellationToken, plan);
                plan = plan with { Context = reviewedContext };
            }
            if (!preview.Operations.SequenceEqual(plan.Operations)) throw new InvalidOperationException("Deployment inputs changed after Dry Run. Run Dry Run again and review the updated plan before deploying.");

            if (_manualBrowserFiles is { } manualFiles)
            {
                if (_manualBrowserRoot != Path.GetFullPath(repositoryRoot))
                    throw new InvalidOperationException("The reviewed repository changed.");
                if (!_manualBrowserSensitiveApproved && plan.Operations.Any(operation => operation.Kind == DeploymentOperationKind.Upload &&
                    ProjectFileBrowser.IsSensitivePath(Path.GetRelativePath(repositoryRoot, operation.LocalPath))))
                    throw new InvalidOperationException("Explicitly confirm sensitive-file transfer.");
                foreach (var file in manualFiles.Where(file=>ProjectPathExclusions.Match(_projectExclusions,file) is null)) ProjectFileBrowser.ValidateFile(repositoryRoot, file);
            }
            IDisposable lease;
            try { lease = (_previewFiles ?? throw new InvalidOperationException("Run Dry Run again.")).AcquireValidated(cancellationToken); }
            catch { InvalidateReview(); throw; }
            using var reviewedFilesLease = lease;
            if (plan.Context is { VerifySelectedHeadFilesOnly: true } selectedContext)
                await ValidateGitContextAsync(selectedContext, cancellationToken, plan);
            var startedAt = DateTimeOffset.UtcNow;
            var result = await _executor.ExecuteAsync(profile, plan, cancellationToken, stopAfterCurrent, progress,
                preferReusableUploadConnection: true);
            LastResult = result;
            var context = plan.Context;
            var advance = false;
            if (result.Succeeded && context is { CoversAllGitChanges: true } completeContext)
            {
                try { await ValidateGitContextAsync(completeContext, CancellationToken.None); advance = true; }
                catch (Exception) { /* remote operations finished, but the Git baseline is no longer provable */ }
            }
            var entry = new DeploymentHistoryEntry(Guid.NewGuid().ToString("N"), startedAt, profile.Id, profile.DisplayName, result.Succeeded, result.Items,
                context?.RepositoryPath ?? Path.GetFullPath(repositoryRoot), context?.Branch, context?.FromHead, context?.ToHead, DateTimeOffset.UtcNow,
                ServerTargetFingerprint: ServerTargetIdentity.Fingerprint(profile), BaselineAdvanced: advance);
            await _historyStore.AppendAsync(entry, CancellationToken.None);
            LastBaselineAdvanced = advance;
            History = await _historyStore.LoadAsync(CancellationToken.None);
            if (_directExclusions.Count > 0) { _directExclusions = []; InvalidateReview(); }
            return result;
        }
        finally { Interlocked.Exchange(ref _executionInProgress, 0); }
    }

    private void InvalidateReview()
    {
        PreviewPlan = null;
        _previewReview = null;
        _previewProfile = null;
        _previewTargetFingerprint = null;
        _previewQueueVersion = -1;
        _previewFiles = null;
    }
}

public sealed record DeploymentReviewSnapshot(string ServerProfileId, string ServerProfileName, string RemoteRoot, IReadOnlyList<DeploymentOperation> Operations, int UploadCount, int DeleteCount, IReadOnlyList<string> DestructiveRemotePaths, DeploymentPlanContext? Context = null)
{
    public bool RequiresExplicitConfirmation => DeleteCount > 0;
    public int SkipCount => Operations.Count(operation => operation.Kind == DeploymentOperationKind.Skip);
    public IReadOnlyList<DeploymentOperation> SkippedOperations => Operations.Where(operation => operation.Kind == DeploymentOperationKind.Skip).ToArray();
    public IReadOnlyList<string> DeferredDeletePaths => SkipCount == 0 ? [] : Operations.Where(operation => operation.Kind == DeploymentOperationKind.Delete).Select(operation => operation.RemotePath).ToArray();
    public static DeploymentReviewSnapshot From(ServerProfile profile, DeploymentPlan plan)
    {
        var operations = plan.Operations.ToArray();
        var destructivePaths = operations.Any(operation => operation.Kind == DeploymentOperationKind.Skip) ? Array.Empty<string>() :
            operations.Where(operation => operation.Kind == DeploymentOperationKind.Delete).Select(operation => operation.RemotePath).Distinct(StringComparer.Ordinal).ToArray();
        return new DeploymentReviewSnapshot(profile.Id, profile.DisplayName, profile.RemoteRoot, operations, operations.Count(operation => operation.Kind == DeploymentOperationKind.Upload), destructivePaths.Length, destructivePaths, plan.Context);
    }
}
