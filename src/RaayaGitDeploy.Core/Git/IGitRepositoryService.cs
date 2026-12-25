namespace RaayaGitDeploy.Core.Git;

public interface IGitRepositoryService
{
    Task<GitRepositoryContext> GetContextAsync(
        string path,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(
        string path,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsAsync(
        string repositoryPath,
        int limit,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitCommitInfo>>(Array.Empty<GitCommitInfo>());

    Task<IReadOnlyList<string>> GetHistoryRefsAsync(string repositoryPath, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    /// <summary>Compare the selected local/remote ref with its actual local or upstream counterpart.</summary>
    Task<GitHistoryRefStatus?> GetHistoryRefStatusAsync(string repositoryPath,string reference,int visibleLimit,CancellationToken cancellationToken) =>
        Task.FromResult<GitHistoryRefStatus?>(null);

    Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsForRefAsync(
        string repositoryPath, string reference, int limit, CancellationToken cancellationToken) =>
        reference == "HEAD"
            ? GetRecentCommitsAsync(repositoryPath, limit, cancellationToken)
            : throw new NotSupportedException("Browsing another ref is not supported by this Git service.");

    Task<IReadOnlyList<GitCommitInfo>> GetCommitsBetweenAsync(
        string repositoryPath,
        string baseRef,
        string targetRef,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitCommitInfo>>(Array.Empty<GitCommitInfo>());

    Task<IReadOnlyList<GitChange>> GetCommitChangesAsync(
        string repositoryPath,
        string commitSha,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitChange>>(Array.Empty<GitChange>());

    Task<IReadOnlyList<GitChange>> GetChangesBetweenAsync(
        string repositoryPath,
        string baseRef,
        string targetRef,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitChange>>(Array.Empty<GitChange>());

    Task<string> GetDiffBetweenAsync(string repositoryPath, string baseRef, string targetRef,
        string path, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Exact commit-range diff is unavailable.");

    Task<bool> IsAncestorAsync(string repositoryPath, string ancestor, string descendant, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    /// <summary>Proves a selected working file and its index entry match the specified HEAD blob.</summary>
    Task<bool> IsSelectedHeadFileCleanAsync(string repositoryPath, string headSha, string relativePath, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Selected-file HEAD verification is unavailable.");

    Task<IReadOnlyList<GitTreeEntry>> GetTreeEntriesAsync(
        string repositoryPath, string commitSha, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Reading Git tree entries is unavailable.");

    Task<IReadOnlyList<GitCommitBlobEntry>> GetCommitBlobEntriesAsync(
        string repositoryPath, string commitSha, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Reading exact commit blobs is unavailable.");

    /// <summary>Read a bounded text preview from the exact selected commit, or its first parent for a deletion.</summary>
    Task<GitCommitFilePreview> GetCommitFilePreviewAsync(string repositoryPath, string commitSha, GitChange change,
        long maxBytes, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Reading full commit files is unavailable.");

    Task<string> GetCommitFileDiffAsync(
        string repositoryPath,
        string commitSha,
        string repositoryRelativePath,
        CancellationToken cancellationToken) =>
        Task.FromResult(string.Empty);

    Task<string> GetCommitChangeDiffAsync(string repositoryPath, string commitSha, GitChange change,
        CancellationToken cancellationToken) =>
        GetCommitFileDiffAsync(repositoryPath, commitSha, change.Path, cancellationToken);

    Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(
        string repositoryPath,
        GitComparisonRequest request,
        CancellationToken cancellationToken);

    Task<string> GetDiffAsync(
        string repositoryPath,
        string path,
        string? baseRef,
        CancellationToken cancellationToken);

    Task<string> GetDiffAsync(
        string repositoryPath,
        string path,
        string? baseRef,
        long maxUntrackedPreviewBytes,
        CancellationToken cancellationToken);
}
