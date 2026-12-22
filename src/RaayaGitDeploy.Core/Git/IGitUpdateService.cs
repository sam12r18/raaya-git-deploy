namespace RaayaGitDeploy.Core.Git;

public sealed record GitUpdateResult(
    string RepositoryPath,
    string Branch,
    string OldHead,
    string NewHead,
    bool Changed);

public interface IGitUpdateService
{
    Task<GitUpdateResult> UpdateFastForwardOnlyAsync(
        string repositoryPath,
        CancellationToken cancellationToken);

    Task<GitFetchResult> FetchAsync(string repositoryPath, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Fetch preview is not supported by this service.");

    // Interactive only: untracked local files are not included in the review.
    // Git itself must refuse any collision. Automatic updates remain strict.
    Task<GitUpdateResult> PullInteractiveAsync(string repositoryPath, CancellationToken cancellationToken) =>
        UpdateFastForwardOnlyAsync(repositoryPath, cancellationToken);
}

public sealed record GitFetchResult(
    string RepositoryPath, string Branch, string Head, string UpstreamRef,
    string UpstreamHead, string MergeBase, int Ahead, int Behind);
