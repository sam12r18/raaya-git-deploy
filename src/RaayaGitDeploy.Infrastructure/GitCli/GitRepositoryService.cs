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
        var format = $"%H{CommitFieldSeparator}%s{CommitFieldSeparator}%an{CommitFieldSeparator}%aI{CommitFieldSeparator}%P{CommitFieldSeparator}{CommitRecordSeparator}";
        var arguments = new[] { "log", "--date-order", $"--max-count={limit}", $"--format={format}" };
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

    public async Task<GitHistoryRefStatus?> GetHistoryRefStatusAsync(string repositoryPath,string reference,int visibleLimit,CancellationToken cancellationToken)
    {
        if(visibleLimit is <1 or >200)throw new ArgumentOutOfRangeException(nameof(visibleLimit));
        const string heads="refs/heads/",remotes="refs/remotes/";
        var context=await GetContextAsync(repositoryPath,cancellationToken).ConfigureAwait(false);
        var root=context.RootPath;
        var refs=await GetHistoryRefsAsync(root,cancellationToken).ConfigureAwait(false);
        if(reference!="HEAD"&&!refs.Contains(reference,StringComparer.Ordinal))throw new InvalidOperationException("The selected ref no longer exists.");
        var metadata=await _runner.RunAsync(root,["for-each-ref","--format=%(refname)%09%(upstream)","refs/heads"],cancellationToken).ConfigureAwait(false);
        if(metadata.ExitCode!=0)throw new InvalidOperationException("Git could not read local tracking refs.");
        var upstreams=metadata.StandardOutput.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>line.TrimEnd('\r').Split('\t',2))
            .Where(fields=>fields.Length==2&&fields[0].StartsWith(heads,StringComparison.Ordinal))
            .ToDictionary(fields=>fields[0],fields=>fields[1],StringComparer.Ordinal);
        string? local=null,remote=null;
        if(reference=="HEAD"||reference.StartsWith(heads,StringComparison.Ordinal))
        {
            local=reference=="HEAD"?heads+context.BranchName:reference;
            if(upstreams.TryGetValue(local,out var upstream)&&upstream.StartsWith(remotes,StringComparison.Ordinal))remote=upstream;
        }
        else if(reference.StartsWith(remotes,StringComparison.Ordinal))
        {
            remote=reference;
            var remoteTail=reference[remotes.Length..];
            var slash=remoteTail.IndexOf('/');
            var sameName=slash>=0?heads+remoteTail[(slash+1)..]:"";
            var tracking=upstreams.Where(pair=>pair.Value==remote).Select(pair=>pair.Key).ToArray();
            if(tracking.Contains(sameName,StringComparer.Ordinal))local=sameName;
            else if(tracking.Length==1)local=tracking[0];
            else if(tracking.Length==0&&upstreams.TryGetValue(sameName,out var existing)&&string.IsNullOrEmpty(existing))local=sameName;
        }
        if(local is null||remote is null||!refs.Contains(local,StringComparer.Ordinal)||!refs.Contains(remote,StringComparer.Ordinal))
            return new(reference,local,remote,null,null,[],"No unambiguous corresponding local/upstream branch; incoming status unknown.");
        var localSha=await ResolveCommitAsync(root,local,cancellationToken).ConfigureAwait(false);
        var remoteSha=await ResolveCommitAsync(root,remote,cancellationToken).ConfigureAwait(false);
        var counts=(await RunRequiredAsync(root,["rev-list","--left-right","--count",localSha+"..."+remoteSha],cancellationToken).ConfigureAwait(false))
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(counts.Length!=2||!int.TryParse(counts[0],out var ahead)||!int.TryParse(counts[1],out var behind))
            throw new InvalidOperationException("Git returned an invalid ahead/behind count.");
        var incoming=new List<string>();
        var knownLocal=new List<string>();
        if(reference==remote)
        {
            // Use the same child-before-parent date order as the visible history.
            // A limited remote-only walk is not itself proof that an omitted SHA is local.
            var visible=(await RunRequiredAsync(root,["rev-list","--date-order",$"--max-count={visibleLimit}",remoteSha],cancellationToken).ConfigureAwait(false))
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            var remoteOnly=behind>0
                ?(await RunRequiredAsync(root,["rev-list","--date-order",$"--max-count={visibleLimit}",remoteSha,"^"+localSha],cancellationToken).ConfigureAwait(false))
                    .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase)
                :new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var sha in visible)
            {
                if(remoteOnly.Contains(sha)){incoming.Add(sha);continue;}
                if(remoteOnly.Count==behind){knownLocal.Add(sha);continue;}
                // The remote-only walk was truncated. Prove ambiguous visible rows
                // against the exact saved local ref rather than inferring from date/order.
                var relation=await _runner.RunAsync(root,["merge-base","--is-ancestor",sha,localSha],cancellationToken).ConfigureAwait(false);
                if(relation.ExitCode==0)knownLocal.Add(sha);
                else if(relation.ExitCode==1)incoming.Add(sha);
                else throw new InvalidOperationException("Git could not classify a visible commit against its local branch.");
            }
        }
        if(await ResolveCommitAsync(root,local,cancellationToken).ConfigureAwait(false)!=localSha||
            await ResolveCommitAsync(root,remote,cancellationToken).ConfigureAwait(false)!=remoteSha||
            await GetContextAsync(root,cancellationToken).ConfigureAwait(false)!=context)
            throw new InvalidOperationException("Git refs changed while comparing the selected branch. Refresh and retry.");
        return new(reference,local,remote,ahead,behind,incoming,RefHead:reference==remote?remoteSha:localSha,KnownLocalCommitShas:knownLocal);
    }

    public async Task<IReadOnlyList<GitCommitInfo>> GetRecentCommitsForRefAsync(
        string repositoryPath, string reference, int limit, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var commit = await ResolveCommitAsync(root, reference, cancellationToken);
        var format = $"%H{CommitFieldSeparator}%s{CommitFieldSeparator}%an{CommitFieldSeparator}%aI{CommitFieldSeparator}%P{CommitFieldSeparator}{CommitRecordSeparator}";
        var arguments = new[] { "log", "--date-order", $"--max-count={limit}", $"--format={format}", commit, "--" };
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
        var format = $"%H{CommitFieldSeparator}%s{CommitFieldSeparator}%an{CommitFieldSeparator}%aI{CommitFieldSeparator}%P{CommitFieldSeparator}{CommitRecordSeparator}";
        var arguments = new[] { "log", "--topo-order", $"--format={format}", $"{baseCommit}..{targetCommit}" };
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

    public async Task<bool> IsSelectedHeadFileCleanAsync(string repositoryPath, string headSha, string relativePath, CancellationToken cancellationToken)
    {
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var path = NormalizeGitPath(relativePath);
        ValidateRepositoryRelativePath(root, path);
        var commit = await ResolveCommitAsync(root, headSha, cancellationToken);
        var tree = await _runner.RunAsync(root, ["--literal-pathspecs", "ls-tree", "-z", commit, "--", path], cancellationToken);
        if (tree.ExitCode != 0) return false;
        var treeRecords = tree.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (treeRecords.Length != 1) return false;
        var tab = treeRecords[0].IndexOf('\t');
        if (tab < 0 || treeRecords[0][(tab + 1)..] != path) return false;
        var expected = treeRecords[0][..tab].Split(' ');
        if (expected.Length != 3 || expected[0] is not ("100644" or "100755") || expected[1] != "blob") return false;

        var index = await _runner.RunAsync(root, ["--literal-pathspecs", "ls-files", "--stage", "-z", "--", path], cancellationToken);
        if (index.ExitCode != 0) return false;
        var indexRecords = index.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (indexRecords.Length != 1) return false;
        tab = indexRecords[0].IndexOf('\t');
        if (tab < 0 || indexRecords[0][(tab + 1)..] != path) return false;
        var staged = indexRecords[0][..tab].Split(' ');
        if (staged.Length != 3 || staged[0] != expected[0] || staged[1] != expected[2] || staged[2] != "0") return false;
        var working = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(working)) return false;
        // Stateless hash-object bypasses Git status' assume-unchanged/skip-worktree shortcuts.
        // --path uses the repository's normal clean filters/line-ending rules.
        var hash = await RunRequiredAsync(root, ["hash-object", "--path=" + path, "--", working], cancellationToken);
        return hash.Trim() == expected[2];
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

    public async Task<IReadOnlyList<GitCommitBlobEntry>> GetCommitBlobEntriesAsync(
        string repositoryPath, string commitSha, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (commitSha.Length is not (40 or 64) || !commitSha.All(Uri.IsHexDigit))
            throw new ArgumentException("Expected an exact commit SHA.", nameof(commitSha));
        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var commit = await ResolveCommitAsync(root, commitSha, cancellationToken);
        if (!string.Equals(commit,commitSha,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected commit could not be resolved exactly.");
        if(paths.Count>1000)throw new InvalidOperationException("Too many comparison paths.");
        var selected=paths.ToHashSet(StringComparer.Ordinal);
        var entries=new List<GitCommitBlobEntry>();
        foreach(var batch in selected.Chunk(4))
        {
            foreach(var path in batch)
            {
                if(path.Contains('\\') || path.Length>4096)throw new ArgumentException("Unsupported Git path.");
                ValidateRepositoryRelativePath(root,path);
            }
            // Literal pathspecs and exact commit keep the working tree out of this comparison.
            string[] args=["--literal-pathspecs","ls-tree","-r","-l","-z","--full-tree",commit,"--", ..batch];
            var result=await _runner.RunAsync(root,args,cancellationToken);
            if(result.ExitCode!=0)throw new InvalidOperationException(BuildGitFailureMessage(args,result));
            foreach(var record in result.StandardOutput.Split('\0',StringSplitOptions.RemoveEmptyEntries))
            {
                var tab=record.IndexOf('\t');
                if(tab<0)throw new InvalidOperationException("Invalid Git tree entry.");
                var fields=record[..tab].Split(' ',StringSplitOptions.RemoveEmptyEntries);
                var path=record[(tab+1)..];
                if(fields.Length!=4)throw new InvalidOperationException("Invalid Git blob metadata.");
                if(!selected.Contains(path)||fields[0] is not ("100644" or "100755")||fields[1]!="blob")continue;
                if(!long.TryParse(fields[3],NumberStyles.None,CultureInfo.InvariantCulture,out var size)||size<0)
                    throw new InvalidOperationException("Invalid Git blob size.");
                entries.Add(new(path,fields[2],size));
            }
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

    public async Task<GitCommitFilePreview> GetCommitFilePreviewAsync(string repositoryPath, string commitSha, GitChange change,
        long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);
        ArgumentNullException.ThrowIfNull(change);
        if (commitSha.Length is not (40 or 64) || !commitSha.All(Uri.IsHexDigit))
            throw new ArgumentException("Expected an exact commit SHA.", nameof(commitSha));
        if (maxBytes is < 0 or > DefaultMaxUntrackedPreviewBytes)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        var root = await RunRequiredAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        var commit = await ResolveCommitAsync(root, commitSha, cancellationToken);
        if (!string.Equals(commit, commitSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected commit could not be resolved exactly.");

        // A deletion has no content in the selected commit. The history diff is first-parent,
        // so inspect the old version from that same parent rather than a local working file.
        var sourceCommit = change.Kind == GitChangeKind.Deleted
            ? await ResolveCommitAsync(root, commit + "^1", cancellationToken)
            : commit;
        var path = change.Path;
        var entries = await GetCommitBlobEntriesAsync(root, sourceCommit, [path], cancellationToken);
        var entry = entries.SingleOrDefault(item => string.Equals(item.Path, path, StringComparison.Ordinal));
        if (entry is null)
            return new(sourceCommit, path, null, "No regular file is available at this path in the selected snapshot.");
        if (entry.Size > maxBytes)
            return new(sourceCommit, path, null, $"File exceeds the {maxBytes:N0}-byte text preview limit ({entry.Size:N0} bytes).");
        if (entry.ObjectSha.Length is not (40 or 64) || !entry.ObjectSha.All(Uri.IsHexDigit))
            throw new InvalidOperationException("Invalid Git blob identifier.");

        // Only the already size-checked immutable Git object is read. No worktree, path expansion,
        // external editor, textconv or checkout is involved. The CLI runner uses ArgumentList.
        var sizeResult = await _runner.RunAsync(root, ["--no-replace-objects", "cat-file", "-s", entry.ObjectSha], cancellationToken);
        if (sizeResult.ExitCode != 0 || !long.TryParse(sizeResult.StandardOutput.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var actualSize) || actualSize < 0)
            throw new InvalidOperationException("The committed file object size could not be verified.");
        if (actualSize > maxBytes)
            return new(sourceCommit, path, null, $"File exceeds the {maxBytes:N0}-byte text preview limit ({actualSize:N0} bytes).");
        var result = await _runner.RunAsync(root, ["--no-replace-objects", "cat-file", "blob", entry.ObjectSha], cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException("The committed file object could not be read.");
        var text = result.StandardOutput;
        // The text runner uses UTF-8 with replacement fallback. Do not display malformed
        // bytes or binary control characters as if they were valid source code.
        if (text.Contains('\uFFFD') || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            return new(sourceCommit, path, null, "Binary file or unsupported text encoding; text preview unavailable.");
        if (Encoding.UTF8.GetByteCount(text) > maxBytes)
            return new(sourceCommit, path, null, "Decoded file exceeds the text preview limit.");
        return new(sourceCommit, path, text, null);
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
            if (fields.Length != 6 || fields[5].Length != 0) throw new InvalidOperationException("git log returned malformed commit metadata.");
            if (!DateTimeOffset.TryParse(fields[3].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var authorDate)) throw new InvalidOperationException("git log returned an invalid author date.");
            var sha = fields[0];
            commits.Add(new GitCommitInfo(sha, sha[..Math.Min(8, sha.Length)], fields[1], fields[2], authorDate)
            { ParentShas = fields[4].Split(' ', StringSplitOptions.RemoveEmptyEntries) });
        }
        return CommitGraphLayout.Build(commits);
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
