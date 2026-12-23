using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Null Paths means the entire commit. Otherwise only named changed paths (including both sides of a rename) are selected.</summary>
public sealed record HistoryCommitSelection(string Sha, IReadOnlyList<string>? Paths = null);

public sealed record HistoryDeploymentPreview(GitRepositoryContext Context, IReadOnlyList<GitChange> Changes, int CommitCount, bool VerifySelectedHeadFilesOnly = false);

/// <summary>Collects whole commits and individual files without depending on which history item is currently inspected.</summary>
public sealed class HistorySelectionDraft(GitRepositoryContext context, string reference)
{
    private readonly Dictionary<string, HashSet<string>?> _commits = new(StringComparer.OrdinalIgnoreCase);
    public GitRepositoryContext Context { get; } = context;
    public string Reference { get; } = reference;
    public int CommitCount => _commits.Count;
    public string Summary => CommitCount == 0 ? "No commits or files collected." :
        $"{CommitCount} commit(s) • {_commits.Values.Count(paths => paths is null)} whole • {_commits.Values.Sum(paths => paths?.Count ?? 0)} individual path(s)";
    public void AddCommit(string sha) => _commits[sha] = null;
    public void AddPaths(string sha, IEnumerable<string> selected)
    {
        var paths = selected.ToArray();
        if (paths.Length == 0 || (_commits.TryGetValue(sha, out var existing) && existing is null)) return;
        if (!_commits.TryGetValue(sha, out var set))
            _commits.Add(sha, set = new(StringComparer.Ordinal));
        set!.UnionWith(paths);
    }
    public IReadOnlyList<HistoryCommitSelection> Snapshot() => _commits
        .Select(item => new HistoryCommitSelection(item.Key, item.Value?.ToArray())).ToArray();
}

/// <summary>History selection always deploys checked-out HEAD, never checks out an old commit or guesses a deletion.</summary>
public sealed class HistoryDeploymentSelection(IGitRepositoryService git)
{
    public async Task<HistoryDeploymentPreview> ReviewAsync(
        GitRepositoryContext expected, IReadOnlyList<HistoryCommitSelection> selected, CancellationToken token, bool directUpload = false)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (selected.Count == 0) throw new InvalidOperationException("Collect one or more commits or files first.");
        await EnsureContextAndCleanAsync(expected, token, directUpload);

        var requests = new Dictionary<string, (bool Upload, bool Delete)>(StringComparer.Ordinal);
        void Register(string path, bool deletion)
        {
            ValidatePath(expected.RootPath, path);
            requests.TryGetValue(path, out var prior);
            requests[path] = (prior.Upload || !deletion, prior.Delete || deletion);
        }
        foreach (var selection in selected)
        {
            token.ThrowIfCancellationRequested();
            if (selection.Sha.Length is not (40 or 64) || !selection.Sha.All(Uri.IsHexDigit) ||
                !await git.IsAncestorAsync(expected.RootPath, selection.Sha, expected.HeadSha, token))
                throw new InvalidOperationException($"Commit {selection.Sha} is not reachable from the checked-out HEAD. Browse or pull the intended branch first.");
            var changes = await git.GetCommitChangesAsync(expected.RootPath, selection.Sha, token);
            var requested = selection.Paths is null ? null : selection.Paths.ToHashSet(StringComparer.Ordinal);
            var included = changes.Where(change => requested is null || requested.Contains(change.Path)).ToArray();
            if (requested is not null && !requested.SetEquals(included.Select(change => change.Path)))
                throw new InvalidOperationException("A selected file no longer belongs to the reviewed commit. Collect it again.");
            foreach (var change in included)
            {
                if (change.Kind is GitChangeKind.Conflicted or GitChangeKind.Untracked)
                    throw new InvalidOperationException($"Unsupported history change: {change.Path}.");
                if (change.Kind == GitChangeKind.Renamed)
                    Register(change.OriginalPath ?? throw new InvalidOperationException("A rename is missing its original path."), true);
                Register(change.Path, change.Kind == GitChangeKind.Deleted);
            }
        }

        if (requests.Count == 0) throw new InvalidOperationException("The selected commits contain no deployable changed paths.");
        var entries = await git.GetTreeEntriesAsync(expected.RootPath, expected.HeadSha, token);
        var tree = entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var caseComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var pathLookup = entries.ToLookup(entry => entry.Path, caseComparer);
        var seen = new HashSet<string>(caseComparer);
        var final = new List<GitChange>();
        foreach (var (path, intent) in requests.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (!seen.Add(path) || pathLookup[path].Any(entry => entry.Path != path))
                throw new InvalidOperationException($"A case-conflicting path cannot be safely deployed on this filesystem: {path}.");
            if (tree.TryGetValue(path, out var item))
            {
                if (!item.IsRegularFile) throw new InvalidOperationException($"Only regular tracked files can be uploaded: {path}.");
                if (!intent.Upload) throw new InvalidOperationException($"The selected deletion/rename source has since been restored at HEAD: {path}. Select the current change instead.");
                final.Add(new GitChange(path, GitChangeKind.Modified));
            }
            else
            {
                if (!intent.Delete)
                    throw new InvalidOperationException($"The selected file no longer exists at HEAD: {path}. Select its later deletion or rename instead.");
                var localPath = Path.Combine(expected.RootPath, path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(localPath) || Directory.Exists(localPath))
                    throw new InvalidOperationException($"A local file or directory occupies the selected deletion path: {path}.");
                // A subtree inside a replaced directory/symlink/submodule must not be interpreted as a file deletion.
                for (var slash = path.LastIndexOf('/'); slash >= 0; slash = path.LastIndexOf('/', slash - 1))
                {
                    if (tree.TryGetValue(path[..slash], out var parent) && parent.ObjectType != "tree")
                        throw new InvalidOperationException($"A parent path changed type at HEAD: {path}.");
                    if (slash == 0) break;
                }
                final.Add(new GitChange(path, GitChangeKind.Deleted));
            }
        }
        var finalStatus = await EnsureContextAndCleanAsync(expected, token, directUpload);
        foreach (var deletion in final.Where(change => change.Kind == GitChangeKind.Deleted))
            if (finalStatus.Any(change => PathCollides(deletion.Path, change.Path, caseComparer)))
                throw new InvalidOperationException($"A local untracked path occupies the selected deletion destination: {deletion.Path}.");
        return new HistoryDeploymentPreview(expected, final, selected.Count, directUpload);
    }

    private static bool PathCollides(string left, string right, StringComparer comparer) =>
        comparer.Equals(left, right) || (right.Length > left.Length && right[left.Length] == '/' && comparer.Equals(left, right[..left.Length])) ||
        (left.Length > right.Length && left[right.Length] == '/' && comparer.Equals(right, left[..right.Length]));

    private async Task<IReadOnlyList<GitWorkingTreeChange>> EnsureContextAndCleanAsync(GitRepositoryContext expected, CancellationToken token, bool directUpload)
    {
        if (await git.GetContextAsync(expected.RootPath, token) != expected)
            throw new InvalidOperationException("Git HEAD, branch, or repository changed. Refresh and collect the selection again.");
        var status = await git.GetWorkingTreeChangesAsync(expected.RootPath, token);
        if (!directUpload && status.Any(change => change.Kind != GitChangeKind.Untracked))
            throw new InvalidOperationException("Tracked files have local changes. Commit or restore them before deploying from history.");
        if (await git.GetContextAsync(expected.RootPath, token) != expected)
            throw new InvalidOperationException("Git HEAD changed during history review. Refresh and collect again.");
        return status;
    }

    private static void ValidatePath(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || Path.IsPathRooted(path) ||
            path.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidOperationException($"Unsupported repository path: {path}.");
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(Path.Combine(root, path)));
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidOperationException("Selected history path is outside the repository.");
    }
}
