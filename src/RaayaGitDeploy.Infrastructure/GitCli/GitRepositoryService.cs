using System.Globalization;
using System.Text;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Core.Git.Parsing;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public sealed class GitRepositoryService : IGitRepositoryService
{
    private const long DefaultMaxUntrackedPreviewBytes = 1024 * 1024;
    private const char CommitFieldSeparator = '\u001f';
    private const char CommitRecordSeparator = '\u001e';
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly IGitProcessRunner _runner;

    public GitRepositoryService(IGitProcessRunner runner) => _runner = runner ?? throw new ArgumentNullException(nameof(runner));

    public async Task<GitRepositoryContext> GetContextAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var root = await RunRequiredAsync(path, ["rev-parse", "--show-toplevel"], cancellationToken);
        var headSha = await RunRequiredAsync(root, ["rev-parse", "HEAD"], cancellationToken);
        var branchResult = await _runner.RunAsync(root, ["branch", "--show-current"], cancellationToken);
        if (branchResult.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(["branch", "--show-current"], branchResult));
        var branchName = branchResult.StandardOutput.Trim();
        if (string.IsNullOrWhiteSpace(branchName)) branchName = $"detached@{headSha[..Math.Min(8, headSha.Length)]}";
        return new GitRepositoryContext(Path.GetFullPath(root), branchName, headSha);
    }

    public async Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var root = await RunRequiredAsync(path, ["rev-parse", "--show-toplevel"], cancellationToken);
        var arguments = new[] { "-c", "status.renames=true", "status", "--porcelain=v2", "-z", "--untracked-files=all" };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return GitPorcelainV2Parser.Parse(result.StandardOutput);
    }

    public async Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsAsync(string repositoryPath, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit), limit, "Commit history limit must be between 1 and 200.");
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var format = $"%H{CommitFieldSeparator}%s{CommitFieldSeparator}%an{CommitFieldSeparator}%aI{CommitRecordSeparator}";
        var arguments = new[] { "log", $"--max-count={limit}", $"--format={format}" };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return ParseCommitHistory(result.StandardOutput);
    }

    public async Task<IReadOnlyList<string>> GetHistoryRefsAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var arguments = new[] { "for-each-ref", "--format=%(refname)%09%(symref)", "refs/heads", "refs/remotes" };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\t', 2))
            .Where(fields => fields.Length == 2 && fields[1].Length == 0)
            .Select(fields => fields[0]).Distinct(StringComparer.Ordinal).ToArray();
    }

    public async Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsForRefAsync(
        string repositoryPath, string reference, int limit, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var commit = await ResolveCommitAsync(root, reference, cancellationToken);
        var format = $"%H{CommitFieldSeparator}%s{CommitFieldSeparator}%an{CommitFieldSeparator}%aI{CommitRecordSeparator}";
        var arguments = new[] { "log", $"--max-count={limit}", $"--format={format}", commit, "--" };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return ParseCommitHistory(result.StandardOutput);
    }

    public async Task<IReadOnlyList<GitCommitInfo>> GetCommitsBetweenAsync(
        string repositoryPath,
        string baseRef,
        string targetRef,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRef);

        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var baseCommit = await ResolveCommitAsync(root, baseRef, cancellationToken);
        var targetCommit = await ResolveCommitAsync(root, targetRef, cancellationToken);
        var format = $"%H{CommitFieldSeparator}%s{CommitFieldSeparator}%an{CommitFieldSeparator}%aI{CommitRecordSeparator}";
        var arguments = new[] { "log", $"--format={format}", $"{baseCommit}..{targetCommit}" };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return ParseCommitHistory(result.StandardOutput);
    }

    public async Task<IReadOnlyList<GitChange>> GetCommitChangesAsync(string repositoryPath, string commitSha, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var commit = await ResolveCommitAsync(root, commitSha, cancellationToken);
        var arguments = new[] { "diff-tree", "--root", "--diff-merges=first-parent", "--no-commit-id", "--name-status", "-r", "-M", "-z", commit };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return GitNameStatusParser.Parse(result.StandardOutput);
    }

    public async Task<IReadOnlyList<GitChange>> GetChangesBetweenAsync(
        string repositoryPath,
        string baseRef,
        string targetRef,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRef);

        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var baseCommit = await ResolveCommitAsync(root, baseRef, cancellationToken);
        var targetCommit = await ResolveCommitAsync(root, targetRef, cancellationToken);
        var arguments = new[] { "diff", "--name-status", "-M", "-z", baseCommit, targetCommit };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return GitNameStatusParser.Parse(result.StandardOutput);
    }

    public async Task<IReadOnlyList<GitTreeEntry>> GetTreeEntriesAsync(
        string repositoryPath, string commitSha, CancellationToken cancellationToken)
    {
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var commit = await ResolveCommitAsync(root, commitSha, cancellationToken);
        var arguments = new[] { "ls-tree", "--full-tree", "-r", "-t", "-z", commit };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        var entries = new List<GitTreeEntry>();
        foreach (var record in result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab < 0) throw new InvalidOperationException("Git returned an invalid tree entry.");
            var fields = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 3 || tab == record.Length - 1)
                throw new InvalidOperationException("Git returned an invalid tree entry.");
            entries.Add(new GitTreeEntry(record[(tab + 1)..], fields[0], fields[1]));
        }
        return entries;
    }

    public async Task<string> GetDiffBetweenAsync(string repositoryPath, string baseRef, string targetRef, string path, CancellationToken cancellationToken)
    {
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var from = await ResolveCommitAsync(root, baseRef, cancellationToken);
        var to = await ResolveCommitAsync(root, targetRef, cancellationToken);
        var gitPath = NormalizeGitPath(path);
        ValidateRepositoryRelativePath(root, gitPath);
        var arguments = new[] { "--literal-pathspecs", "diff", "--no-color", "-M", from, to, "--", gitPath };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return result.StandardOutput;
    }

    public async Task<bool> IsAncestorAsync(string repositoryPath, string ancestor, string descendant, CancellationToken cancellationToken)
    {
        var root=await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var from=await ResolveCommitAsync(root, ancestor, cancellationToken);
        var to=await ResolveCommitAsync(root, descendant, cancellationToken);
        var args=new[] {"merge-base", "--is-ancestor", from, to};
        var result=await _runner.RunAsync(root,args,cancellationToken);
        if(result.ExitCode>1)throw new InvalidOperationException(BuildGitFailureMessage(args,result));
        return result.ExitCode==0;
    }

    public Task<string> GetCommitFileDiffAsync(string repositoryPath, string commitSha, string repositoryRelativePath, CancellationToken cancellationToken) =>
        GetCommitChangeDiffAsync(repositoryPath, commitSha, new GitChange(repositoryRelativePath, GitChangeKind.Modified), cancellationToken);

    public async Task<string> GetCommitChangeDiffAsync(string repositoryPath, string commitSha, GitChange change, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentNullException.ThrowIfNull(change);
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var gitPath = NormalizeGitPath(change.Path);
        ValidateRepositoryRelativePath(root, gitPath);
        var commit = await ResolveCommitAsync(root, commitSha, cancellationToken);
        var arguments = new List<string> { "--literal-pathspecs", "show", "--diff-merges=first-parent", "--find-renames", "--format=", "--no-color", commit, "--" };
        if (change.Kind == GitChangeKind.Renamed && !string.IsNullOrWhiteSpace(change.OriginalPath))
        {
            var original = NormalizeGitPath(change.OriginalPath);
            ValidateRepositoryRelativePath(root, original);
            arguments.Add(original);
        }
        arguments.Add(gitPath);
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return result.StandardOutput;
    }

    public async Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string repositoryPath, GitComparisonRequest request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentNullException.ThrowIfNull(request);
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var baseCommit = await ResolveCommitAsync(root, request.BaseRef, cancellationToken);
        var arguments = new[] { "diff", "--name-status", "-M", "-z", $"{baseCommit}...HEAD" };
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        return GitNameStatusParser.Parse(result.StandardOutput);
    }

    public Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, CancellationToken cancellationToken) => GetDiffAsync(repositoryPath, path, baseRef, DefaultMaxUntrackedPreviewBytes, cancellationToken);

    public async Task<string> GetDiffAsync(string repositoryPath, string path, string? baseRef, long maxUntrackedPreviewBytes, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (baseRef is not null) ArgumentException.ThrowIfNullOrWhiteSpace(baseRef);
        if (maxUntrackedPreviewBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxUntrackedPreviewBytes));
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var gitPath = NormalizeGitPath(path);
        ValidateRepositoryRelativePath(root, gitPath);
        string[] arguments;
        if (baseRef is null) arguments = ["diff", "--no-color", "HEAD", "--", gitPath];
        else { var baseCommit = await ResolveCommitAsync(root, baseRef, cancellationToken); arguments = ["diff", "--no-color", $"{baseCommit}...HEAD", "--", gitPath]; }
        var result = await _runner.RunAsync(root, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        if (baseRef is not null || !string.IsNullOrEmpty(result.StandardOutput)) return result.StandardOutput;
        var workingTreeChanges = await GetWorkingTreeChangesAsync(root, cancellationToken);
        var isUntracked = workingTreeChanges.Any(change => change.Kind == GitChangeKind.Untracked && string.Equals(change.Path, gitPath, StringComparison.Ordinal));
        if (!isUntracked) return result.StandardOutput;
        var fullPath = Path.GetFullPath(Path.Combine(root, gitPath.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(fullPath)) return result.StandardOutput;
        var fileInfo = new FileInfo(fullPath);
        if (fileInfo.Length > maxUntrackedPreviewBytes) return string.Empty;
        var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
        if (bytes.Contains((byte)0)) return string.Empty;
        string text;
        try { text = StrictUtf8.GetString(bytes); } catch (DecoderFallbackException) { return string.Empty; }
        return BuildAllAddedPreview(gitPath, text);
    }

    private static IReadOnlyList<GitCommitInfo> ParseCommitHistory(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return Array.Empty<GitCommitInfo>();
        var commits = new List<GitCommitInfo>();
        foreach (var record in output.Split(CommitRecordSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = record.TrimStart('\r', '\n').Split(CommitFieldSeparator);
            if (fields.Length != 4) throw new InvalidOperationException("git log returned malformed commit metadata.");
            if (!DateTimeOffset.TryParse(fields[3].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var authorDate)) throw new InvalidOperationException("git log returned an invalid author date.");
            var sha = fields[0];
            commits.Add(new GitCommitInfo(sha, sha[..Math.Min(8, sha.Length)], fields[1], fields[2], authorDate));
        }
        return commits;
    }

    private async Task<string> ResolveCommitAsync(string repositoryRoot, string commitRef, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitRef);
        return await RunRequiredAsync(repositoryRoot, ["rev-parse", "--verify", "--end-of-options", $"{commitRef}^{{commit}}"], cancellationToken);
    }

    private static string NormalizeGitPath(string path) => path.Replace('\\', '/');
    private static void ValidateRepositoryRelativePath(string repositoryRoot, string path)
    {
        if (Path.IsPathRooted(path)) throw new ArgumentException("Diff path must be relative to the repository root.", nameof(path));
        var root = Path.GetFullPath(repositoryRoot);
        var candidate = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        var relative = Path.GetRelativePath(root, candidate);
        if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) throw new ArgumentException("Diff path must remain inside the repository root.", nameof(path));
    }

    private static string BuildAllAddedPreview(string path, string text)
    {
        var normalizedText = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalizedText.Split('\n');
        var lineCount = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        var preview = new StringBuilder();
        preview.AppendLine("--- /dev/null"); preview.AppendLine($"+++ b/{path}"); preview.AppendLine($"@@ -0,0 +1,{lineCount} @@");
        for (var index = 0; index < lineCount; index++) preview.Append('+').AppendLine(lines[index]);
        return preview.ToString();
    }

    private async Task<string> RunRequiredAsync(string workingDirectory, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(workingDirectory, arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(BuildGitFailureMessage(arguments, result));
        var output = result.StandardOutput.Trim();
        if (string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException($"git {string.Join(' ', arguments)} returned no output.");
        return output;
    }

    private static string BuildGitFailureMessage(IReadOnlyList<string> arguments, GitCommandResult result)
    {
        var error = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput.Trim() : result.StandardError.Trim();
        return $"git {string.Join(' ', arguments)} failed with exit code {result.ExitCode}: {error}";
    }
}
