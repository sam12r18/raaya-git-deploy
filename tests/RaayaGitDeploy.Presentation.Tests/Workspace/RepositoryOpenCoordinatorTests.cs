using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class RepositoryOpenCoordinatorTests
{
    [Fact]
    public async Task OpenRepositoryAsync_SelectedFolder_LoadsRepository()
    {
        var cancellationToken = CancellationToken.None;
        var git = new FakeGitRepositoryService();
        var viewModel = new RepositoryWorkspaceViewModel(git);
        var picker = new FakeRepositoryFolderPicker(@"C:\work\repo");
        var coordinator = new RepositoryOpenCoordinator(picker, viewModel);

        await coordinator.OpenRepositoryAsync(cancellationToken);

        Assert.Equal(@"C:\work\repo", git.ContextRequestedPath);
        Assert.Equal(@"C:\work\repo", viewModel.RepositoryPath);
    }

    [Fact]
    public async Task OpenRepositoryAsync_CancelledSelection_DoesNotCallGit()
    {
        var cancellationToken = CancellationToken.None;
        var git = new FakeGitRepositoryService();
        var viewModel = new RepositoryWorkspaceViewModel(git);
        var coordinator = new RepositoryOpenCoordinator(
            new FakeRepositoryFolderPicker(null),
            viewModel);

        await coordinator.OpenRepositoryAsync(cancellationToken);

        Assert.Null(git.ContextRequestedPath);
        Assert.Null(viewModel.RepositoryPath);
    }

    [Fact]
    public async Task OpenRepositoryAsync_CancelledPicker_PreservesExistingDiagnostic()
    {
        var cancellationToken = CancellationToken.None;
        var git = new FakeGitRepositoryService();
        var viewModel = new RepositoryWorkspaceViewModel(git);
        viewModel.ReportError(new InvalidOperationException("Previous picker failure."));
        var coordinator = new RepositoryOpenCoordinator(
            new FakeRepositoryFolderPicker(null),
            viewModel);

        await coordinator.OpenRepositoryAsync(cancellationToken);

        Assert.Equal("Previous picker failure.", viewModel.ErrorMessage);
        Assert.Null(git.ContextRequestedPath);
    }

    [Fact]
    public async Task OpenRepositoryAsync_PickerFails_ReportsDiagnosticWithoutCallingGit()
    {
        var cancellationToken = CancellationToken.None;
        var git = new FakeGitRepositoryService();
        var viewModel = new RepositoryWorkspaceViewModel(git);
        var coordinator = new RepositoryOpenCoordinator(
            new ThrowingRepositoryFolderPicker(new InvalidOperationException("Folder picker failed to initialize.")),
            viewModel);

        await coordinator.OpenRepositoryAsync(cancellationToken);

        Assert.Null(git.ContextRequestedPath);
        Assert.Equal("Folder picker failed to initialize.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task OpenRepositoryAsync_WhilePickerIsOpen_DoesNotOpenSecondPicker()
    {
        var cancellationToken = CancellationToken.None;
        var git = new FakeGitRepositoryService();
        var viewModel = new RepositoryWorkspaceViewModel(git);
        var picker = new BlockingRepositoryFolderPicker();
        var coordinator = new RepositoryOpenCoordinator(picker, viewModel);

        var firstAttempt = coordinator.OpenRepositoryAsync(cancellationToken);
        await picker.WaitUntilOpenedAsync(cancellationToken);

        var secondAttempt = coordinator.OpenRepositoryAsync(cancellationToken);

        Assert.Equal(1, picker.CallCount);

        picker.CancelSelection();
        await Task.WhenAll(firstAttempt, secondAttempt);
    }

    [Fact]
    public async Task SavedProjectOpenAndRefreshInvalidateHistoryBeforeSynchronousUiObserversRun()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var first=Path.Combine(folder,"first");
        var second=Path.Combine(folder,"second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        try
        {
            var vm=new RepositoryWorkspaceViewModel(new FakeGitRepositoryService {IncludeCommit=true});
            var coordinator=new RepositoryOpenCoordinator(new FakeRepositoryFolderPicker(null),vm);
            await coordinator.OpenSavedRepositoryAsync(first,ct);
            Assert.Equal(1,coordinator.OpenedVersion);
            await vm.SelectCommitAsync(Assert.Single(vm.Commits),ct);
            var prior=vm.SelectedHistoryCommits.ToArray();
            Assert.True(vm.HistorySelectionMatches(prior));
            Assert.NotEmpty(vm.ResolveHistoryChanges("src/App.cs"));

            // WinUI's Commits.CollectionChanged / branch notifications query history
            // synchronously; the old selection can remain visible during a reset.
            var observed=0;
            void Observe()
            {
                if(vm.BranchName is not null && vm.HeadSha is not null)return;
                observed++;
                Assert.False(vm.HistorySelectionMatches(prior));
                Assert.Empty(vm.ResolveHistoryChanges("src/App.cs"));
            }
            vm.Commits.CollectionChanged+=(_,_)=>Observe();
            vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.BranchName)||e.PropertyName==nameof(vm.HeadSha))Observe();};
            vm.SelectedSection=WorkspaceSection.Commands;
            vm.ReportError(new InvalidOperationException("Previous command failed."));
            vm.SelectedSection=WorkspaceSection.Projects;
            await coordinator.OpenSavedRepositoryAsync(second,ct);
            Assert.Null(vm.ErrorMessage);
            Assert.Equal(2,coordinator.OpenedVersion);
            Assert.Equal(second,vm.RepositoryPath);
            Assert.Equal("main",vm.BranchName);
            Assert.Equal(new string('a',40),vm.HeadSha);
            Assert.False(vm.IsBusy);
            Assert.Empty(vm.SelectedHistoryCommits);
            Assert.Empty(vm.CommitChanges);
            Assert.True(observed>0);

            await vm.SelectCommitAsync(Assert.Single(vm.Commits),ct);
            prior=vm.SelectedHistoryCommits.ToArray();
            await vm.RefreshCurrentRepositoryAsync(ct);
            Assert.Null(vm.ErrorMessage);
            Assert.Equal(second,vm.RepositoryPath);
            Assert.Equal("main",vm.BranchName);
            Assert.Equal(new string('a',40),vm.HeadSha);
            Assert.False(vm.IsBusy);
            Assert.Empty(vm.SelectedHistoryCommits);
        }
        finally {Directory.Delete(folder,true);}
    }

    private sealed class FakeRepositoryFolderPicker(string? path) : IRepositoryFolderPicker
    {
        public Task<string?> PickFolderAsync(CancellationToken cancellationToken) =>
            Task.FromResult(path);
    }

    private sealed class ThrowingRepositoryFolderPicker(Exception exception) : IRepositoryFolderPicker
    {
        public Task<string?> PickFolderAsync(CancellationToken cancellationToken) =>
            Task.FromException<string?>(exception);
    }

    private sealed class BlockingRepositoryFolderPicker : IRepositoryFolderPicker
    {
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string?> _selection = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public Task<string?> PickFolderAsync(CancellationToken cancellationToken)
        {
            CallCount++;
            _opened.TrySetResult();
            return _selection.Task.WaitAsync(cancellationToken);
        }

        public Task WaitUntilOpenedAsync(CancellationToken cancellationToken) =>
            _opened.Task.WaitAsync(cancellationToken);

        public void CancelSelection() => _selection.TrySetResult(null);
    }

    private sealed class FakeGitRepositoryService : IGitRepositoryService
    {
        public string? ContextRequestedPath { get; private set; }
        public bool IncludeCommit { get; init; }
        public Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsAsync(string repositoryPath,int limit,CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitCommitInfo>>(IncludeCommit ? [new(new string('a',40),"aaaaaaaa","Fixture","Tester",DateTimeOffset.UtcNow)] : []);
        public Task<IReadOnlyList<GitChange>> GetCommitChangesAsync(string repositoryPath,string commitSha,CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitChange>>([new("src/App.cs",GitChangeKind.Modified)]);

        public Task<GitRepositoryContext> GetContextAsync(string path, CancellationToken cancellationToken)
        {
            ContextRequestedPath = path;
            return Task.FromResult(new GitRepositoryContext(path, "main", new string('a', 40)));
        }

        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string repositoryPath, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitWorkingTreeChange>>([]);

        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string repositoryPath, GitComparisonRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitChange>>([]);

        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);

        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, long maxTextBytes, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);
    }
}
