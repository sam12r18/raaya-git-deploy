using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class LastRepositoryStartupTests
{
    [Fact]
    public async Task PersistsCanonicalSuccessfulChoiceAndRestoresOverviewWithoutAnotherPicker()
    {
        var root = Directory.CreateTempSubdirectory("raaya-startup-");
        try
        {
            var child = root.CreateSubdirectory("child");
            var store = new Store();
            var viewModel = new RepositoryWorkspaceViewModel(new Git(root.FullName));
            var firstPicker = new Picker(child.FullName);
            await new RepositoryOpenCoordinator(firstPicker, viewModel, lastRepositoryStore: store)
                .OpenRepositoryAsync(TestContext.Current.CancellationToken, showDeploymentOverview: true);
            Assert.Equal(root.FullName, viewModel.RepositoryPath);
            Assert.Equal(root.FullName, store.Path);
            Assert.Equal(1, store.Writes);

            var reopened = new RepositoryWorkspaceViewModel(new Git(root.FullName));
            var noPicker = new Picker(null);
            await new RepositoryOpenCoordinator(noPicker, reopened, lastRepositoryStore: store)
                .RestoreLastRepositoryAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, noPicker.Calls);
            Assert.Equal(1, store.Writes);
            Assert.Equal(root.FullName, reopened.RepositoryPath);
            Assert.Equal(root.FullName, reopened.RepositoryDisplayPath);
            Assert.Equal(GitReviewMode.Overview, reopened.ReviewMode);
            Assert.Equal(1, reopened.LocalChangeCount);
            Assert.Empty(reopened.Changes);
            Assert.Null(reopened.ErrorMessage);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task FailedAndCancelledChoicesNeverReplaceThePreference()
    {
        var store = new Store { Path = "previous" };
        var viewModel = new RepositoryWorkspaceViewModel(new Git(null));
        await new RepositoryOpenCoordinator(new Picker("invalid"), viewModel, lastRepositoryStore: store).OpenRepositoryAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(viewModel.ErrorMessage);
        await new RepositoryOpenCoordinator(new Picker(null), viewModel, lastRepositoryStore: store).OpenRepositoryAsync(TestContext.Current.CancellationToken);
        Assert.Equal("previous", store.Path);
        Assert.Equal(0, store.Writes);
        Assert.Null(viewModel.RepositoryPath);
        Assert.Equal("No repository selected", viewModel.RepositoryDisplayPath);
    }

    [Fact]
    public async Task MissingRememberedFolderDoesNotInspectGitOrDisableManualOpen()
    {
        var root = Directory.CreateTempSubdirectory("raaya-startup-");
        try
        {
            var missing = Path.Combine(root.FullName, "missing");
            var store = new Store { Path = missing };
            var git = new Git(root.FullName);
            var viewModel = new RepositoryWorkspaceViewModel(git);
            var picker = new Picker(root.FullName);
            var coordinator = new RepositoryOpenCoordinator(picker, viewModel, lastRepositoryStore: store);
            await coordinator.RestoreLastRepositoryAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, git.ContextCalls);
            Assert.Equal(0, picker.Calls);
            Assert.False(viewModel.IsBusy);
            Assert.Null(viewModel.RepositoryPath);
            Assert.Contains("unavailable", viewModel.ErrorMessage!);

            await coordinator.OpenRepositoryAsync(TestContext.Current.CancellationToken, showDeploymentOverview: true);
            Assert.Equal(1, picker.Calls);
            Assert.Equal(root.FullName, store.Path);
            Assert.Equal(root.FullName, viewModel.RepositoryPath);
            Assert.Null(viewModel.ErrorMessage);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ExistingFolderThatIsNoLongerARepositoryLeavesAppReady()
    {
        var root = Directory.CreateTempSubdirectory("raaya-startup-");
        try
        {
            var store = new Store { Path = root.FullName };
            var viewModel = new RepositoryWorkspaceViewModel(new Git(null));
            var picker = new Picker(root.FullName);
            await new RepositoryOpenCoordinator(picker, viewModel, lastRepositoryStore: store).RestoreLastRepositoryAsync(TestContext.Current.CancellationToken);
            Assert.Null(viewModel.RepositoryPath);
            Assert.Contains("Could not reopen", viewModel.ErrorMessage!);
            Assert.Equal(0, picker.Calls);
            Assert.Equal(0, store.Writes);
            Assert.False(viewModel.IsBusy);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task PreferenceWriteFailureDoesNotDiscardSuccessfulRepository()
    {
        var root = Directory.CreateTempSubdirectory("raaya-startup-");
        try
        {
            var store = new Store { FailWrite = true };
            var viewModel = new RepositoryWorkspaceViewModel(new Git(root.FullName));
            await new RepositoryOpenCoordinator(new Picker(root.FullName), viewModel, lastRepositoryStore: store)
                .OpenRepositoryAsync(TestContext.Current.CancellationToken, showDeploymentOverview: true);
            Assert.Equal(root.FullName, viewModel.RepositoryPath);
            Assert.Equal(GitReviewMode.Overview, viewModel.ReviewMode);
            Assert.Contains("could not be saved", viewModel.ErrorMessage!);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class Picker(string? choice) : IRepositoryFolderPicker
    {
        public int Calls { get; private set; }
        public Task<string?> PickFolderAsync(CancellationToken cancellationToken) { Calls++; return Task.FromResult(choice); }
    }

    private sealed class Store : ILastRepositoryStore
    {
        public string? Path { get; set; }
        public bool FailWrite { get; init; }
        public int Writes { get; private set; }
        public Task<string?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Path);
        public Task SaveAsync(string repositoryPath, CancellationToken cancellationToken)
        {
            if (FailWrite) throw new IOException("Synthetic preference error");
            Path = repositoryPath; Writes++; return Task.CompletedTask;
        }
    }

    private sealed class Git(string? canonicalPath) : IGitRepositoryService
    {
        public int ContextCalls { get; private set; }
        public Task<GitRepositoryContext> GetContextAsync(string path, CancellationToken cancellationToken)
        {
            ContextCalls++;
            return canonicalPath is null
                ? Task.FromException<GitRepositoryContext>(new InvalidOperationException("Not a Git repository"))
                : Task.FromResult(new GitRepositoryContext(canonicalPath, "main", new string('a', 40)));
        }
        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitWorkingTreeChange>>([new("local.txt", GitChangeKind.Modified, null, false, true)]);
        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string repositoryPath, GitComparisonRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected comparison during startup");
        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected diff during startup");
        public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, long maxUntrackedPreviewBytes, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected diff during startup");
    }
}
