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

    // History navigation: refresh remote refs without depending on the active branch upstream.
    Task FetchHistoryRefsAsync(string repositoryPath, CancellationToken cancellationToken) =>
        throw new NotSupportedException("History ref fetch is not supported by this service.");

    // Only exact refs from the branch picker are eligible. Never force or detach HEAD.
    Task<GitBranchSwitchResult> SwitchHistoryRefAsync(string repositoryPath, string reference, bool requireUpstream, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Switching history refs is not supported by this service.");

    // Interactive only: untracked local files are not included in the review.
    // Git itself must refuse any collision. Automatic updates remain strict.
    Task<GitUpdateResult> PullInteractiveAsync(string repositoryPath, CancellationToken cancellationToken) =>
        UpdateFastForwardOnlyAsync(repositoryPath, cancellationToken);
}

public sealed record GitFetchResult(
    string RepositoryPath, string Branch, string Head, string UpstreamRef,
    string UpstreamHead, string MergeBase, int Ahead, int Behind);

public sealed record GitBranchSwitchResult(string Branch, string Head, bool Created);
