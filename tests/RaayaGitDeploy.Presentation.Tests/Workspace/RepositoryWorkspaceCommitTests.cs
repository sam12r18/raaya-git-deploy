using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class RepositoryWorkspaceCommitTests
{
    [Fact]
    public async Task OpenRepositoryAsync_LoadsRecentCommitsAndSelectCommitLoadsFiles()
    {
        var service = new CommitGitService();
        var viewModel = new RepositoryWorkspaceViewModel(service);

        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", TestContext.Current.CancellationToken);

        var commit = Assert.Single(viewModel.Commits);
        Assert.Equal("12345678", commit.ShortSha);

        await viewModel.SelectCommitAsync(commit, TestContext.Current.CancellationToken);

        Assert.Same(commit, viewModel.SelectedCommit);
        Assert.Equal("src/App.cs", Assert.Single(viewModel.CommitChanges).Path);
        Assert.Null(viewModel.SelectedCommitFile);
        Assert.Null(viewModel.SelectedCommitDiffText);
    }

    [Fact]
    public async Task SelectingCommitAndFile_ClearsStaleStateWhenNextLoadFails()
    {
        var service = new CommitGitService();
        var viewModel = new RepositoryWorkspaceViewModel(service);
        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", TestContext.Current.CancellationToken);
        var commit = Assert.Single(viewModel.Commits);
        await viewModel.SelectCommitAsync(commit, TestContext.Current.CancellationToken);
        var file = Assert.Single(viewModel.CommitChanges);

        await viewModel.SelectCommitFileAsync(file, TestContext.Current.CancellationToken);
        Assert.Equal("commit diff", viewModel.SelectedCommitDiffText);

        service.CommitChangesException = new InvalidOperationException("commit files failed");
        await viewModel.SelectCommitAsync(commit, TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.CommitChanges);
        Assert.Null(viewModel.SelectedCommitFile);
        Assert.Null(viewModel.SelectedCommitDiffText);
        Assert.Equal("commit files failed", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task DiffRejectsAPathOutsideTheSelectedCommitAndClearsPreviousDiff()
    {
        var service = new CommitGitService();
        var viewModel = new RepositoryWorkspaceViewModel(service);
        await viewModel.OpenRepositoryAsync(@"I:\Projects\sample", TestContext.Current.CancellationToken);
        var commit = Assert.Single(viewModel.Commits);
        await viewModel.SelectCommitAsync(commit, TestContext.Current.CancellationToken);
        await viewModel.SelectCommitFileAsync(Assert.Single(viewModel.CommitChanges), TestContext.Current.CancellationToken);
        Assert.Equal("commit diff", viewModel.SelectedCommitDiffText);
        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SelectCommitFileAsync(
            new GitChange("unrelated.txt", GitChangeKind.Modified), TestContext.Current.CancellationToken));
        Assert.Null(viewModel.SelectedCommitDiffText);
        Assert.Null(viewModel.SelectedCommitFile);
        Assert.Equal("2026-09-17 12:00", commit.AuthorDateDisplay);
        Assert.Equal("2026-09-17 12:00:00 +00:00", commit.AuthorDateTooltip);
    }

    [Fact]
    public async Task MultipleCommits_ShowUnionAndPreserveEveryOriginatingChange()
    {
        var service = new CommitGitService { Multiple = true };
        var vm = new RepositoryWorkspaceViewModel(service);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenRepositoryAsync(@"I:\Projects\sample", token);
        var commits = vm.Commits.ToArray();
        await vm.SelectCommitsAsync(commits, token);

        Assert.Null(vm.SelectedCommit);
        Assert.False(vm.CanCompareFromSelectedCommit);
        Assert.True(vm.HistorySelectionMatches(commits.Reverse()));
        Assert.Equal(new[] { "only-new.php", "only-old.php", "src/App.cs" }, vm.CommitChanges.Select(c => c.Path).Order(StringComparer.Ordinal));
        var shared = Assert.Single(vm.CommitChanges,c => c.Path == "src/App.cs");
        Assert.Equal(2, vm.ResolveHistoryChanges(shared.Path).Count);
        Assert.Equal("2 commits", vm.HistoryPathKind(shared));
        Assert.Contains(commits[0].ShortSha, vm.HistoryPathTooltip(shared));
        Assert.Contains(commits[1].ShortSha, vm.HistoryPathTooltip(shared));
        var rows = ChangedPathTree.Build(vm.CommitChanges.Cast<object>(), new HashSet<string>(), vm.HistoryPathKind, vm.HistoryPathTooltip);
        Assert.Equal("2 commits", Assert.Single(rows,r => r.Path == shared.Path).Kind);
        var chosen = ChangedPathTree.SelectFiles<GitChange>(rows.Where(r => r.Path is "src" or "only-old.php"));
        var selections = vm.BuildHistoryFileSelections(chosen);
        Assert.Equal(new[] { "src/App.cs" }, selections.Single(s => s.Sha == commits[0].Sha).Paths);
        Assert.Equal(new[] { "only-old.php", "src/App.cs" }, selections.Single(s => s.Sha == commits[1].Sha).Paths!.Order(StringComparer.Ordinal));

        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.SelectCommitFileAsync(shared, token));
        var source = vm.ResolveHistoryChanges(shared.Path).Single(s => s.Commit == commits[1]);
        await vm.SelectCommitFileAsync(source.Commit, source.Change, token);
        Assert.Equal(source.Commit.Sha, service.LastDiffSha);
        Assert.Same(source.Commit, vm.SelectedCommitDiffCommit);
        Assert.Equal("commit diff", vm.SelectedCommitDiffText);
    }

    [Fact]
    public async Task DeselectionAndFailedLoadDiscardOldProvenance()
    {
        var service = new CommitGitService { Multiple = true };
        var vm = new RepositoryWorkspaceViewModel(service);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenRepositoryAsync(@"I:\Projects\sample", token);
        var commits = vm.Commits.ToArray();
        await vm.SelectCommitsAsync(commits, token);
        var stale = vm.CommitChanges.Single(c => c.Path == "only-old.php");
        await vm.SelectCommitsAsync([commits[0]], token);
        Assert.Same(commits[0], vm.SelectedCommit);
        Assert.Empty(vm.ResolveHistoryChanges(stale.Path));
        Assert.Throws<InvalidOperationException>(() => vm.BuildHistoryFileSelections([stale]));
        Assert.False(vm.HistorySelectionMatches(commits));
        service.CommitChangesException = new InvalidOperationException("commit files failed");
        await vm.SelectCommitsAsync(commits, token);
        Assert.Empty(vm.CommitChanges);
        Assert.Empty(vm.SelectedHistoryCommits);
        Assert.Equal("commit files failed", vm.ErrorMessage);
        await vm.SelectCommitsAsync([], token);
        Assert.Empty(vm.CommitChanges);
    }

    [Fact]
    public async Task SelectionChangesDuringFirstReadLoadLatestUnion()
    {
        var vm = new RepositoryWorkspaceViewModel(new CommitGitService { Multiple = true });
        var token=TestContext.Current.CancellationToken;
        await vm.OpenRepositoryAsync(@"I:\Projects\sample",token);
        var all=vm.Commits.ToArray();
        GitCommitInfo[] selected=[all[0]];
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads=0;
        var loading=LatestHistorySelection.ReconcileAsync(()=>selected,async commits=>{
            if(++reads==1){started.SetResult();await release.Task;}
            await vm.SelectCommitsAsync(commits,token);
        });
        await started.Task;
        selected=all;
        release.SetResult();
        await loading;
        Assert.Equal(2,reads);
        Assert.True(vm.HistorySelectionMatches(all));
        Assert.Equal(new[]{"only-new.php","only-old.php","src/App.cs"},vm.CommitChanges.Select(c=>c.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BrowsingRemoteRefMarksOnlyIncomingRowsAndPreservesCurrentCheckoutOnFailure()
    {
        var service=new CommitGitService {Multiple=true};
        var vm=new RepositoryWorkspaceViewModel(service);
        var token=TestContext.Current.CancellationToken;
        await vm.OpenRepositoryAsync(@"I:\Projects\sample",token);
        var oldHead=vm.HeadSha;
        await vm.SelectCommitAsync(vm.Commits[0],token);
        Assert.NotEmpty(vm.CommitChanges);
        await vm.BrowseHistoryRefAsync("refs/remotes/origin/review",token);
        Assert.Equal("refs/remotes/origin/review",vm.HistoryRef);
        Assert.Equal("feature/workbench",vm.BranchName);
        Assert.Equal(oldHead,vm.HeadSha);
        Assert.Empty(vm.CommitChanges);
        Assert.Equal("bbbbbbbb",Assert.Single(vm.Commits,c=>c.IsIncoming).ShortSha);
        Assert.Equal(1,vm.HistoryRefStatus?.Behind);
        service.BrowseException=new InvalidOperationException("ref disappeared");
        await vm.BrowseHistoryRefAsync("refs/heads/review",token);
        Assert.Equal("ref disappeared",vm.ErrorMessage);
        Assert.Equal("refs/remotes/origin/review",vm.HistoryRef);
        Assert.Single(vm.Commits,c=>c.IsIncoming);
        Assert.Equal(oldHead,vm.HeadSha);
    }

    [Fact]
    public async Task HistoryPresenceFollowsKnownLocalAncestryAndKeepsUnknownRemoteNeutral()
    {
        var service=new CommitGitService{Multiple=true};
        var vm=new RepositoryWorkspaceViewModel(service);
        var ct=TestContext.Current.CancellationToken;
        await vm.OpenRepositoryAsync(@"I:\Projects\sample",ct);
        Assert.All(vm.Commits,c=>Assert.Equal(CommitHistoryPresence.Local,c.HistoryPresence));
        await vm.BrowseHistoryRefAsync("refs/remotes/origin/review",ct);
        Assert.Equal(CommitHistoryPresence.Incoming,Assert.Single(vm.Commits,c=>c.IsIncoming).HistoryPresence);
        Assert.Equal(CommitHistoryPresence.Local,Assert.Single(vm.Commits,c=>!c.IsIncoming).HistoryPresence);
        service.UnknownRemoteComparison=true;
        await vm.BrowseHistoryRefAsync("refs/remotes/origin/review",ct);
        Assert.All(vm.Commits,c=>{Assert.False(c.IsIncoming);Assert.Equal(CommitHistoryPresence.Unknown,c.HistoryPresence);});
        await vm.BrowseHistoryRefAsync("refs/heads/review",ct);
        Assert.All(vm.Commits,c=>Assert.Equal(CommitHistoryPresence.Local,c.HistoryPresence));
    }

    private sealed class CommitGitService : IGitRepositoryService
    {
        private readonly GitCommitInfo _commit = new(
            "1234567890abcdef1234567890abcdef12345678",
            "12345678",
            "Workbench commit",
            "Developer",
            DateTimeOffset.Parse("2026-09-17T12:00:00+00:00"));

        public Exception? CommitChangesException { get; set; }
        public Exception? BrowseException { get; set; }
        public bool Multiple { get; set; }
        public bool UnknownRemoteComparison { get; set; }
        public string? LastDiffSha { get; private set; }
        private readonly GitCommitInfo _older = new(new string('b',40),"bbbbbbbb","Earlier commit","Developer",DateTimeOffset.Parse("2026-09-16T12:00:00+00:00"));

        public Task<GitRepositoryContext> GetContextAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(new GitRepositoryContext(@"I:\Projects\sample", "feature/workbench", _commit.Sha));

        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitWorkingTreeChange>>([]);

        public Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsAsync(string repositoryPath, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitCommitInfo>>(Multiple ? [_commit, _older] : [_commit]);

        public Task<IReadOnlyList<string>> GetHistoryRefsAsync(string repositoryPath,CancellationToken cancellationToken)=>
            Task.FromResult<IReadOnlyList<string>>(["refs/heads/review","refs/remotes/origin/review"]);
        public Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsForRefAsync(string repositoryPath,string reference,int limit,CancellationToken cancellationToken)
        {
            if(BrowseException is not null)throw BrowseException;
            return Task.FromResult<IReadOnlyList<GitCommitInfo>>(reference=="refs/remotes/origin/review"?[_older,_commit]:[_commit]);
        }
        public Task<GitHistoryRefStatus?> GetHistoryRefStatusAsync(string repositoryPath,string reference,int visibleLimit,CancellationToken cancellationToken)=>
            Task.FromResult<GitHistoryRefStatus?>(reference=="refs/remotes/origin/review"&&!UnknownRemoteComparison
                ?new(reference,"refs/heads/review",reference,0,1,[_older.Sha],RefHead:_older.Sha):null);

        public Task<IReadOnlyList<GitChange>> GetCommitChangesAsync(string repositoryPath, string commitSha, CancellationToken cancellationToken)
        {
            if (CommitChangesException is not null) throw CommitChangesException;
            return Task.FromResult<IReadOnlyList<GitChange>>(Multiple
                ? commitSha == _commit.Sha
                    ? [new GitChange("src/App.cs", GitChangeKind.Modified),new GitChange("only-new.php",GitChangeKind.Added)]
                    : [new GitChange("src/App.cs", GitChangeKind.Added),new GitChange("only-old.php",GitChangeKind.Modified)]
                : [new GitChange("src/App.cs", GitChangeKind.Modified)]);
        }

        public Task<string> GetCommitFileDiffAsync(string repositoryPath, string commitSha, string repositoryRelativePath, CancellationToken cancellationToken)
        { LastDiffSha = commitSha; return Task.FromResult("commit diff"); }

        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string repositoryPath, GitComparisonRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitChange>>([]);

        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);

        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, long maxUntrackedPreviewBytes, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);
    }
}
