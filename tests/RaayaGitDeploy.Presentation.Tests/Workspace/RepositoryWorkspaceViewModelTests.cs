using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Core.Review;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class RepositoryWorkspaceViewModelTests
{
    [Fact]
    public async Task OpenRepositoryAsync_LoadsContextWorkingTreeAndReviewState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var service = CreateService();
        var viewModel = new RepositoryWorkspaceViewModel(service);

        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample\src", cancellationToken);

        Assert.Equal(@"I:\Projects\sample", viewModel.RepositoryPath);
        Assert.Equal("feature/ai-change", viewModel.BranchName);
        Assert.Equal("0123456789abcdef0123456789abcdef01234567", viewModel.HeadSha);
        Assert.Equal("01234567", viewModel.AbbreviatedHeadSha);
        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.ErrorMessage);

        var change = Assert.Single(viewModel.Changes);
        Assert.Equal("src/App.cs", change.Path);
        Assert.Equal(GitChangeKind.Modified, change.Kind);
        Assert.Equal(ReviewState.Unreviewed, change.ReviewState);
        Assert.False(change.IsSelectedForDeployment);

        change.ReviewState = ReviewState.Approved;
        Assert.False(change.IsSelectedForDeployment);

        change.IsSelectedForDeployment = true;
        Assert.Equal(ReviewState.Approved, change.ReviewState);

        change.ReviewState = ReviewState.Excluded;
        Assert.False(change.IsSelectedForDeployment);

        Assert.Equal(@"I:\Projects\sample\src", service.ContextRequestedPath);
        Assert.Equal(@"I:\Projects\sample", service.WorkingTreeRequestedPath);
    }

    [Fact]
    public async Task CompareSinceAsync_ReplacesDisplayedChangesAndTracksBaseRef()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var service = CreateService();
        var viewModel = new RepositoryWorkspaceViewModel(service);
        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", cancellationToken);

        service.ComparedChanges =
        [
            new GitChange("src/Renamed.cs", GitChangeKind.Renamed, "src/Old.cs")
        ];

        await viewModel.CompareSinceAsync("HEAD~1", cancellationToken);

        var change = Assert.Single(viewModel.Changes);
        Assert.Equal("src/Renamed.cs", change.Path);
        Assert.Equal("src/Old.cs", change.OriginalPath);
        Assert.Equal("HEAD~1", viewModel.BaseRef);
        Assert.Equal("HEAD~1", service.ComparisonRequest?.BaseRef);
        Assert.Equal(@"I:\Projects\sample", service.CompareRequestedPath);
    }

    [Fact]
    public async Task CompareSinceAsync_FailureClearsStaleComparisonResults()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var service = CreateService();
        var viewModel = new RepositoryWorkspaceViewModel(service);
        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", cancellationToken);

        service.ComparedChanges = [new GitChange("src/Compared.cs", GitChangeKind.Modified)];
        await viewModel.CompareSinceAsync("HEAD~1", cancellationToken);
        Assert.Equal("HEAD~1", viewModel.BaseRef);
        Assert.Equal("src/Compared.cs", Assert.Single(viewModel.Changes).Path);

        service.CompareException = new InvalidOperationException("comparison failed");
        await viewModel.CompareSinceAsync("missing-ref", cancellationToken);

        Assert.Null(viewModel.BaseRef);
        Assert.Empty(viewModel.Changes);
        Assert.Null(viewModel.SelectedDiffText);
        Assert.Equal("comparison failed", viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task LoadDiffAsync_StoresDiffTextUsingCurrentComparisonMode()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var service = CreateService();
        var viewModel = new RepositoryWorkspaceViewModel(service);
        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", cancellationToken);

        service.ComparedChanges = [new GitChange("src/App.cs", GitChangeKind.Modified)];
        service.DiffText = "@@ -1 +1 @@\n-old\n+new";
        await viewModel.CompareSinceAsync("HEAD~1", cancellationToken);

        await viewModel.LoadDiffAsync(Assert.Single(viewModel.Changes), cancellationToken);

        Assert.Equal(service.DiffText, viewModel.SelectedDiffText);
        Assert.Equal("src/App.cs", service.DiffRequestedPath);
        Assert.Equal("HEAD~1", service.DiffRequestedBaseRef);
    }

    [Fact]
    public async Task LoadDiffAsync_UsesPresentationPreviewSizeLimit()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var service = CreateService();
        var viewModel = new RepositoryWorkspaceViewModel(service);
        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", cancellationToken);

        await viewModel.LoadDiffAsync(Assert.Single(viewModel.Changes), cancellationToken);

        Assert.Equal(
            RepositoryWorkspaceViewModel.MaxTextPreviewBytes,
            service.DiffRequestedMaxPreviewBytes);
    }

    [Fact]
    public async Task GitFailure_SetsErrorMessageAndAlwaysResetsBusyState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var service = CreateService();
        service.ContextException = new InvalidOperationException("not a git repository");
        var viewModel = new RepositoryWorkspaceViewModel(service);

        await viewModel.OpenRepositoryAsync(@"I:\Broken", cancellationToken);

        Assert.Equal("not a git repository", viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
        Assert.Empty(viewModel.Changes);
    }

    [Fact]
    public async Task RefreshCurrentRepository_does_not_signal_project_switch_but_real_open_does()
    {
        var token = TestContext.Current.CancellationToken;
        var service = CreateService();
        var vm = new RepositoryWorkspaceViewModel(service);
        await vm.OpenRepositoryAsync(service.Context.RootPath, token);
        var original = vm.RepositoryPath;
        var identities = new List<string?>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RepositoryWorkspaceViewModel.RepositoryPath)) identities.Add(vm.RepositoryPath); };
        service.Context = service.Context with { HeadSha = new string('b', 40) };
        await vm.RefreshCurrentRepositoryAsync(token);
        Assert.Empty(identities);
        Assert.Equal(original, vm.RepositoryPath);
        Assert.Equal(new string('b', 40), vm.HeadSha);
        Assert.False(vm.IsBusy);
        service.Context = service.Context with { RootPath = @"I:\Projects\other" };
        await vm.OpenRepositoryAsync(service.Context.RootPath, token);
        Assert.Equal(service.Context.RootPath, Assert.Single(identities));
        Assert.Equal(service.Context.RootPath, vm.RepositoryPath);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task PullAndReview_preserves_explicit_deployed_commit_over_multiple_updates()
    {
        var token = TestContext.Current.CancellationToken;
        var service = CreateService();
        var baseline = new string('a', 40);
        var next = new string('b', 40);
        var commit = new GitCommitInfo(baseline, baseline[..8], "deployed", "test", DateTimeOffset.UtcNow);
        service.RecentCommits = [commit];
        service.ComparedChanges = [new GitChange("src/Changed.cs", GitChangeKind.Modified)];
        var vm = new RepositoryWorkspaceViewModel(service);
        await vm.OpenRepositoryAsync(service.Context.RootPath, token);
        var identities = new List<string?>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RepositoryWorkspaceViewModel.RepositoryPath)) identities.Add(vm.RepositoryPath); };
        var update = new StubUpdateService(service, next);

        var result = await vm.PullAndReviewAsync(update, baseline, token);

        Assert.NotNull(result);
        Assert.Empty(identities);
        Assert.NotNull(service.ExactRange);
        Assert.Equal((baseline, next), service.ExactRange.Value);
        Assert.Equal(baseline, vm.BaseRef);
        Assert.Equal(next, vm.HeadSha);
        Assert.Equal("src/Changed.cs", Assert.Single(vm.Changes).Path);
        Assert.False(vm.Changes[0].IsSelectedForDeployment);
    }

    [Fact]
    public async Task PullAndReview_rejects_unverified_baseline_without_pulling()
    {
        var token = TestContext.Current.CancellationToken;
        var service = CreateService();
        var vm = new RepositoryWorkspaceViewModel(service);
        await vm.OpenRepositoryAsync(service.Context.RootPath, token);
        var update = new StubUpdateService(service, new string('b', 40));

        Assert.Null(await vm.PullAndReviewAsync(update, new string('c', 40), token));
        Assert.Equal(0, update.Calls);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Null(service.ExactRange);
    }

    [Fact]
    public async Task FetchAndPullSeparateIncomingCommittedAndLocalPaths()
    {
        var token = TestContext.Current.CancellationToken;
        var service = CreateService();
        var original = service.Context.HeadSha;
        var remote = new string('b', 40);
        service.WorkingTreeChanges = [new GitWorkingTreeChange(".idea/workspace.xml", GitChangeKind.Untracked, null, false, true)];
        service.ComparedChanges = [new GitChange("app.txt", GitChangeKind.Modified)];
        var vm = new RepositoryWorkspaceViewModel(service);
        await vm.OpenRepositoryAsync(service.Context.RootPath, token);
        Assert.True(vm.CanMutateLocalChanges);
        Assert.False(vm.CanQueueReviewedChanges);
        vm.ShowDeploymentOverview();
        Assert.Empty(vm.Changes);
        Assert.Equal(1, vm.LocalChangeCount);
        var update = new StubUpdateService(service, remote);
        await vm.FetchReviewAsync(update, token);
        Assert.Equal(GitReviewMode.Incoming, vm.ReviewMode);
        Assert.Equal(original, vm.HeadSha);
        Assert.False(vm.CanQueueReviewedChanges);
        Assert.Equal("app.txt", Assert.Single(vm.Changes).Path);
        await vm.LoadDiffAsync(vm.Changes[0], token);
        Assert.Equal((original, remote), service.ExactDiffRange);
        await vm.PullLatestAsync(update, token);
        Assert.Equal(GitReviewMode.Pulled, vm.ReviewMode);
        Assert.True(vm.CanQueueReviewedChanges);
        Assert.False(vm.CanMutateLocalChanges);
        Assert.Equal("app.txt", Assert.Single(vm.Changes).Path);
        Assert.Equal(1, vm.LocalChangeCount);
        Assert.False(vm.PendingRange!.CanAdvanceBaseline);
        await vm.ReviewDeployedAsync(original, true, token);
        Assert.Equal(GitReviewMode.Deployed, vm.ReviewMode);
        Assert.True(vm.PendingRange!.CanAdvanceBaseline);
        await vm.ReviewDeployedAsync(original, false, token);
        Assert.False(vm.PendingRange!.CanAdvanceBaseline);
    }

    [Fact]
    public async Task HistoryFetchRefreshesRefChoicesAndSwitchUpdatesContextWithoutMarkingFilesForDeployment()
    {
        var token = TestContext.Current.CancellationToken;
        var service = CreateService();
        var original=service.Context;
        var next=new string('b',40);
        var updater=new StubUpdateService(service,next);
        var vm=new RepositoryWorkspaceViewModel(service);
        await vm.OpenRepositoryAsync(original.RootPath,token);
        await vm.FetchHistoryRefsAsync(updater,token);
        Assert.Contains("refs/remotes/origin/feature/new",vm.HistoryRefs);
        Assert.Equal(original,vm.GetHistoryContext());
        var switched=await vm.SwitchHistoryRefAsync(updater,"refs/remotes/origin/feature/new",true,token);
        Assert.NotNull(switched);
        Assert.Equal("feature/new",vm.BranchName);
        Assert.Equal(next,vm.HeadSha);
        Assert.Equal(GitReviewMode.Local,vm.ReviewMode);
        Assert.Null(vm.PendingRange);
        Assert.False(vm.CanQueueReviewedChanges);
        Assert.Contains("refs/heads/feature/new",vm.HistoryRefs);
        Assert.Equal("HEAD",vm.HistoryRef);
    }

    [Fact]
    public async Task HistoryPullRecoversWhenSynchronousBusyObserverThrowsDuringSetup()
    {
        var token=TestContext.Current.CancellationToken;
        var service=CreateService();
        var original=service.Context;
        var next=new string('b',40);
        var vm=new RepositoryWorkspaceViewModel(service);
        await vm.OpenRepositoryAsync(original.RootPath,token);
        var updater=new StubUpdateService(service,next);
        var failOnce=true;
        vm.PropertyChanged+=(_,args)=>{
            if(failOnce&&args.PropertyName==nameof(RepositoryWorkspaceViewModel.IsBusy)&&vm.IsBusy)
            {
                failOnce=false;
                throw new InvalidOperationException("UI observer failed during busy notification");
            }
        };
        var first=await vm.SwitchHistoryRefAsync(updater,"HEAD",true,token);
        Assert.Null(first);
        Assert.Equal("UI observer failed during busy notification",vm.ErrorMessage);
        Assert.False(vm.IsBusy);
        Assert.Equal(original,service.Context); // failed setup did not start Git
        var second=await vm.SwitchHistoryRefAsync(updater,"HEAD",true,token);
        Assert.NotNull(second);
        Assert.Equal(next,vm.HeadSha);
        Assert.False(vm.IsBusy);
        Assert.Null(vm.ErrorMessage);
    }

    private sealed class StubUpdateService(StubGitRepositoryService service, string next) : IGitUpdateService
    {
        public int Calls { get; private set; }
        public Task FetchHistoryRefsAsync(string repositoryPath, CancellationToken cancellationToken)
        {
            service.HistoryRefs = ["refs/remotes/origin/feature/new"];
            return Task.CompletedTask;
        }
        public Task<GitBranchSwitchResult> SwitchHistoryRefAsync(string repositoryPath,string reference,bool requireUpstream,CancellationToken cancellationToken)
        {
            service.Context = service.Context with {BranchName="feature/new",HeadSha=next};
            service.WorkingTreeChanges=[];
            service.HistoryRefs=["refs/heads/feature/new","refs/remotes/origin/feature/new"];
            return Task.FromResult(new GitBranchSwitchResult("feature/new",next,true));
        }
        public Task<GitFetchResult> FetchAsync(string repositoryPath, CancellationToken cancellationToken) =>
            Task.FromResult(new GitFetchResult(repositoryPath, service.Context.BranchName, service.Context.HeadSha, "origin/main", next, service.Context.HeadSha, 0, 1));
        public Task<GitUpdateResult> PullInteractiveAsync(string repositoryPath, CancellationToken cancellationToken)
        {
            var before = service.Context;
            service.Context = before with { HeadSha = next };
            return Task.FromResult(new GitUpdateResult(repositoryPath, before.BranchName, before.HeadSha, next, true));
        }
        public Task<GitUpdateResult> UpdateFastForwardOnlyAsync(string repositoryPath, CancellationToken cancellationToken)
        {
            Calls++;
            var before = service.Context;
            service.Context = before with { HeadSha = next };
            service.WorkingTreeChanges = [];
            return Task.FromResult(new GitUpdateResult(repositoryPath, before.BranchName, before.HeadSha, next, true));
        }
    }

    private static StubGitRepositoryService CreateService() => new()
    {
        Context = new GitRepositoryContext(
            @"I:\Projects\sample",
            "feature/ai-change",
            "0123456789abcdef0123456789abcdef01234567"),
        WorkingTreeChanges =
        [
            new GitWorkingTreeChange(
                "src/App.cs",
                GitChangeKind.Modified,
                null,
                IsStaged: false,
                IsUnstaged: true)
        ]
    };

    private sealed class StubGitRepositoryService : IGitRepositoryService
    {
        public required GitRepositoryContext Context { get; set; }
        public IReadOnlyList<GitCommitInfo> RecentCommits { get; set; } = [];
        public IReadOnlyList<string> HistoryRefs {get;set;}=[];
        public Task<IReadOnlyList<string>> GetHistoryRefsAsync(string repositoryPath,CancellationToken cancellationToken)=>Task.FromResult(HistoryRefs);
        public (string From, string To)? ExactRange { get; private set; }
        public (string From, string To)? ExactDiffRange { get; private set; }
        public Task<string> GetDiffBetweenAsync(string repositoryPath, string baseRef, string targetRef, string path, CancellationToken cancellationToken)
        { ExactDiffRange = (baseRef, targetRef); return Task.FromResult("diff"); }
        public Task<bool> IsAncestorAsync(string repositoryPath, string ancestor, string descendant, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsAsync(string repositoryPath, int limit, CancellationToken cancellationToken) => Task.FromResult(RecentCommits);
        public Task<IReadOnlyList<GitChange>> GetChangesBetweenAsync(string repositoryPath, string baseRef, string targetRef, CancellationToken cancellationToken) { ExactRange = (baseRef, targetRef); return Task.FromResult(ComparedChanges); }
        public IReadOnlyList<GitWorkingTreeChange> WorkingTreeChanges { get; set; } = [];
        public IReadOnlyList<GitChange> ComparedChanges { get; set; } = [];
        public string DiffText { get; set; } = string.Empty;
        public Exception? ContextException { get; set; }
        public Exception? CompareException { get; set; }
        public string? ContextRequestedPath { get; private set; }
        public string? WorkingTreeRequestedPath { get; private set; }
        public string? CompareRequestedPath { get; private set; }
        public GitComparisonRequest? ComparisonRequest { get; private set; }
        public string? DiffRequestedPath { get; private set; }
        public string? DiffRequestedBaseRef { get; private set; }
        public long? DiffRequestedMaxPreviewBytes { get; private set; }

        public Task<GitRepositoryContext> GetContextAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ContextRequestedPath = path;
            if (ContextException is not null) throw ContextException;
            return Task.FromResult(Context);
        }

        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WorkingTreeRequestedPath = path;
            return Task.FromResult(WorkingTreeChanges);
        }

        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string repositoryPath, GitComparisonRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CompareRequestedPath = repositoryPath;
            ComparisonRequest = request;
            if (CompareException is not null) throw CompareException;
            return Task.FromResult(ComparedChanges);
        }

        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DiffRequestedPath = path;
            DiffRequestedBaseRef = baseRef;
            return Task.FromResult(DiffText);
        }

        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, long maxUntrackedPreviewBytes, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DiffRequestedPath = path;
            DiffRequestedBaseRef = baseRef;
            DiffRequestedMaxPreviewBytes = maxUntrackedPreviewBytes;
            return Task.FromResult(DiffText);
        }
    }
}
