namespace RaayaGitDeploy.Core.Git;

public interface IGitMutationService
{
    Task StageAsync(
        string repositoryPath,
        IReadOnlyList<string> repositoryRelativePaths,
        CancellationToken cancellationToken);

    Task UnstageAsync(
        string repositoryPath,
        IReadOnlyList<string> repositoryRelativePaths,
        CancellationToken cancellationToken);

    Task<string> CommitStagedAsync(
        string repositoryPath,
        string message,
        CancellationToken cancellationToken);
    Task VerifyEditorOperationContextAsync(GitRepositoryContext expected,CancellationToken token) =>
        throw new NotSupportedException("Editor Git context verification is unavailable.");
    Task<GitEditorCommitPreview> ReviewEditorCommitAsync(GitRepositoryContext expected,IReadOnlyList<string> paths,CancellationToken token) =>
        throw new NotSupportedException("Editor selected-file commit review is unavailable.");
    Task<GitRepositoryContext> CommitEditorSelectionAsync(GitEditorCommitPreview review,string message,CancellationToken token) =>
        throw new NotSupportedException("Editor selected-file commit is unavailable.");
    Task PushCurrentBranchAsync(string repositoryPath, string expectedBranch, string expectedHead, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Pushing is not supported by this Git service.");
}
