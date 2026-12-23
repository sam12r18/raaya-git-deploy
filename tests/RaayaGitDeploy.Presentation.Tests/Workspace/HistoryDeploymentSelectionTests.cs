using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Deployment;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class HistoryDeploymentSelectionTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "rd-history-selection-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly string A = new('a', 40);
    private static readonly string B = new('b', 40);
    private static readonly string Head = new('c', 40);
    private static readonly GitRepositoryContext Current = new(Root, "main", Head);
    private static GitTreeEntry Regular(string path) => new(path, "100644", "blob");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WholeCommitsAndSelectedFilesAreDeduplicatedAndUseHeadPaths()
    {
        var git = new GitStub();
        git.Changes[A] = [new("same.txt", GitChangeKind.Modified), new("ignored.txt", GitChangeKind.Added)];
        git.Changes[B] = [new("same.txt", GitChangeKind.Modified), new("b.txt", GitChangeKind.Added)];
        git.Entries = [Regular("same.txt"), Regular("ignored.txt"), Regular("b.txt")];
        git.Status = [new("local.txt", GitChangeKind.Untracked, null, false, true)];
        var draft = new HistorySelectionDraft(Current, "HEAD");
        draft.AddPaths(A, ["same.txt"]);
        draft.AddPaths(A, ["same.txt"]);
        draft.AddCommit(B);
        draft.AddPaths(B, ["same.txt"]);
        var preview = await new HistoryDeploymentSelection(git).ReviewAsync(Current, draft.Snapshot(), Token);
        Assert.Equal(2, preview.CommitCount);
        Assert.Equal(["b.txt", "same.txt"], preview.Changes.Select(change => change.Path));
        Assert.All(preview.Changes, change => Assert.Equal(GitChangeKind.Modified, change.Kind));
        var queue = new DeploymentQueueViewModel();
        queue.AddHistorySelection(preview, "target-fingerprint");
        Assert.Equal(2, queue.Items.Count);
        Assert.Equal(Head, queue.HistoryContext!.Range.FromHead);
        Assert.Equal(Head, queue.HistoryContext.Range.ToHead);
        Assert.False(queue.HistoryContext.Range.CanAdvanceBaseline);
        Assert.Equal("target-fingerprint", queue.HistoryContext.TargetFingerprint);
        Assert.Throws<InvalidOperationException>(() => queue.AddFile("another.txt"));
        Assert.Throws<InvalidOperationException>(() => queue.AddGitChanges(Root, preview.Changes));
        queue.Remove(queue.Items[0]);
        Assert.NotNull(queue.HistoryContext);
        queue.Remove(queue.Items[0]);
        Assert.Null(queue.HistoryContext);
    }

    [Fact]
    public async Task ExplicitDeletionAndRenameSourceResolveToFinalHeadStateWithoutGuessing()
    {
        var git = new GitStub
        {
            Entries = [Regular("final.txt")]
        };
        git.Changes[A] = [new("old.txt", GitChangeKind.Modified), new("gone.txt", GitChangeKind.Modified)];
        git.Changes[B] = [new("final.txt", GitChangeKind.Renamed, "old.txt"), new("gone.txt", GitChangeKind.Deleted)];
        var preview = await new HistoryDeploymentSelection(git).ReviewAsync(Current, [new(A), new(B)], Token);
        Assert.Equal([new GitChange("final.txt", GitChangeKind.Modified), new("gone.txt", GitChangeKind.Deleted), new("old.txt", GitChangeKind.Deleted)], preview.Changes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new HistoryDeploymentSelection(git).ReviewAsync(Current, [new(A)], Token));
        git.Entries = [Regular("final.txt"), Regular("old.txt")];
        await Assert.ThrowsAsync<InvalidOperationException>(() => new HistoryDeploymentSelection(git).ReviewAsync(Current, [new(B)], Token));
        git.Entries = [Regular("final.txt")];
        git.Status = [new("gone.txt", GitChangeKind.Untracked, null, false, true)];
        await Assert.ThrowsAsync<InvalidOperationException>(() => new HistoryDeploymentSelection(git).ReviewAsync(Current, [new(B)], Token));
    }

    [Fact]
    public async Task RejectsNonAncestorDirtyTreeStaleHeadAndInvalidPaths()
    {
        var git = new GitStub { Entries = [Regular("a.txt")] };
        git.Changes[A] = [new("a.txt", GitChangeKind.Modified)];
        var service = new HistoryDeploymentSelection(git);
        git.Ancestor = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A)], Token));
        git.Ancestor = true;
        git.Status = [new("other.txt", GitChangeKind.Modified, null, false, true)];
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A)], Token));
        git.Status = [];
        git.Context = Current with { HeadSha = B };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A)], Token));
        git.Context = Current;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A, ["not-a-change.txt"])], Token));
        git.Changes[A] = [new("../outside.txt", GitChangeKind.Modified)];
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A)], Token));
        git.Changes[A] = [new("a.txt", GitChangeKind.Modified)];
        git.Entries = [new("a.txt", "120000", "blob")];
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A)], Token));
    }

    [Fact]
    public async Task DirectHistorySelectionDefersPathCleanlinessUntilExactTargetReview()
    {
        var git = new GitStub { Entries = [Regular("selected.txt")],
            Status = [new("unrelated.txt", GitChangeKind.Modified, null, true, true)] };
        git.Changes[A] = [new("selected.txt", GitChangeKind.Modified)];
        var service = new HistoryDeploymentSelection(git);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewAsync(Current, [new(A)], Token));
        var direct = await service.ReviewAsync(Current, [new(A)], Token, directUpload: true);
        Assert.True(direct.VerifySelectedHeadFilesOnly);
        Assert.Equal("selected.txt", Assert.Single(direct.Changes).Path);
    }

    private sealed class GitStub : IGitRepositoryService
    {
        public GitRepositoryContext Context { get; set; } = Current;
        public bool Ancestor { get; set; } = true;
        public IReadOnlyList<GitWorkingTreeChange> Status { get; set; } = [];
        public IReadOnlyList<GitTreeEntry> Entries { get; set; } = [];
        public Dictionary<string, IReadOnlyList<GitChange>> Changes { get; } = [];
        public Task<GitRepositoryContext> GetContextAsync(string path, CancellationToken token) => Task.FromResult(Context);
        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path, CancellationToken token) => Task.FromResult(Status);
        public Task<bool> IsAncestorAsync(string path, string ancestor, string descendant, CancellationToken token) => Task.FromResult(Ancestor);
        public Task<IReadOnlyList<GitTreeEntry>> GetTreeEntriesAsync(string path, string commit, CancellationToken token) => Task.FromResult(Entries);
        public Task<IReadOnlyList<GitChange>> GetCommitChangesAsync(string path, string commit, CancellationToken token) => Task.FromResult(Changes[commit]);
        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string path, GitComparisonRequest request, CancellationToken token) => Task.FromResult<IReadOnlyList<GitChange>>([]);
        public Task<string> GetDiffAsync(string path, string file, string? baseline, CancellationToken token) => Task.FromResult(string.Empty);
        public Task<string> GetDiffAsync(string path, string file, string? baseline, long max, CancellationToken token) => Task.FromResult(string.Empty);
    }
}
