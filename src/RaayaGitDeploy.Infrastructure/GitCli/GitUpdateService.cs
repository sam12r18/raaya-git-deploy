using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public sealed class GitUpdateService(IGitProcessRunner runner) : IGitUpdateService
{
    public async Task<GitUpdateResult> UpdateFastForwardOnlyAsync(
        string repositoryPath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);

        var statusArguments = new[] { "status", "--porcelain=v2", "-z", "--untracked-files=all" };
        var status = await runner.RunAsync(repositoryPath, statusArguments, cancellationToken).ConfigureAwait(false);
        EnsureSucceeded(statusArguments, status);
        if (!string.IsNullOrEmpty(status.StandardOutput))
        {
            throw new InvalidOperationException(
                "Automatic update requires a clean working tree. Commit, stash, or discard local changes before pulling.");
        }

        var branchArguments = new[] { "branch", "--show-current" };
        var branchResult = await runner.RunAsync(repositoryPath, branchArguments, cancellationToken).ConfigureAwait(false);
        EnsureSucceeded(branchArguments, branchResult);
        var branch = branchResult.StandardOutput.Trim();
        if (string.IsNullOrWhiteSpace(branch))
        {
            throw new InvalidOperationException(
                "Automatic update is unavailable while HEAD is detached. Check out a branch before pulling.");
        }

        var upstreamArguments = new[] { "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}" };
        var upstreamResult = await runner.RunAsync(repositoryPath, upstreamArguments, cancellationToken).ConfigureAwait(false);
        if (upstreamResult.ExitCode != 0 || string.IsNullOrWhiteSpace(upstreamResult.StandardOutput))
        {
            var detail = GetError(upstreamResult);
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(detail)
                    ? "Automatic update requires a configured upstream branch."
                    : $"Automatic update requires a configured upstream branch: {detail}");
        }

        var oldHead = await RunRequiredOutputAsync(
            repositoryPath,
            ["rev-parse", "HEAD"],
            cancellationToken).ConfigureAwait(false);

        var pullArguments = new[] { "pull", "--ff-only" };
        var pullResult = await runner.RunAsync(repositoryPath, pullArguments, cancellationToken).ConfigureAwait(false);
        EnsureSucceeded(pullArguments, pullResult);

        var newHead = await RunRequiredOutputAsync(
            repositoryPath,
            ["rev-parse", "HEAD"],
            cancellationToken).ConfigureAwait(false);

        return new GitUpdateResult(
            repositoryPath,
            branch,
            oldHead,
            newHead,
            !string.Equals(oldHead, newHead, StringComparison.Ordinal));
    }

    public async Task<GitFetchResult> FetchAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var branch = await RequireBranchAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        var upstream = await RequireUpstreamAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        var head = await RunRequiredOutputAsync(repositoryPath, ["rev-parse", "HEAD"], cancellationToken).ConfigureAwait(false);
        var arguments = new[] { "fetch" };
        EnsureSucceeded(arguments, await runner.RunAsync(repositoryPath, arguments, cancellationToken).ConfigureAwait(false));
        var after = await RunRequiredOutputAsync(repositoryPath, ["rev-parse", "HEAD"], cancellationToken).ConfigureAwait(false);
        var afterBranch = await RequireBranchAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        var afterUpstream = await RequireUpstreamAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        if (head != after || branch != afterBranch || upstream != afterUpstream)
            throw new InvalidOperationException("The branch, HEAD or upstream changed during Fetch. Refresh and retry.");
        var upstreamHead = await RunRequiredOutputAsync(repositoryPath, ["rev-parse", "@{u}"], cancellationToken).ConfigureAwait(false);
        var common = await RunRequiredOutputAsync(repositoryPath, ["merge-base", head, upstreamHead], cancellationToken).ConfigureAwait(false);
        var counts = await RunRequiredOutputAsync(repositoryPath, ["rev-list", "--left-right", "--count", $"{head}...{upstreamHead}"], cancellationToken).ConfigureAwait(false);
        var parts = counts.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var ahead) || !int.TryParse(parts[1], out var behind))
            throw new InvalidOperationException("Git returned an invalid ahead/behind count.");
        return new GitFetchResult(repositoryPath, branch, head, upstream, upstreamHead, common, ahead, behind);
    }

    public async Task<GitUpdateResult> PullInteractiveAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var arguments = new[] { "status", "--porcelain=v2", "-z", "--untracked-files=all" };
        var status = await runner.RunAsync(repositoryPath, arguments, cancellationToken).ConfigureAwait(false);
        EnsureSucceeded(arguments, status);
        if (GitPorcelainV2Parser.Parse(status.StandardOutput).Any(change => change.Kind != GitChangeKind.Untracked))
            throw new InvalidOperationException("Tracked local edits are present. Commit or stash them yourself before pulling. No local files were staged or reset.");
        var branch = await RequireBranchAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        await RequireUpstreamAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        var oldHead = await RunRequiredOutputAsync(repositoryPath, ["rev-parse", "HEAD"], cancellationToken).ConfigureAwait(false);
        var pull = new[] { "pull", "--ff-only", "--no-rebase", "--no-autostash" };
        EnsureSucceeded(pull, await runner.RunAsync(repositoryPath, pull, cancellationToken).ConfigureAwait(false));
        var newHead = await RunRequiredOutputAsync(repositoryPath, ["rev-parse", "HEAD"], cancellationToken).ConfigureAwait(false);
        var afterBranch = await RequireBranchAsync(repositoryPath, cancellationToken).ConfigureAwait(false);
        if (afterBranch != branch) throw new InvalidOperationException("Branch changed during Pull. Refresh before reviewing.");
        return new GitUpdateResult(repositoryPath, branch, oldHead, newHead, oldHead != newHead);
    }

    private async Task<string> RequireBranchAsync(string path, CancellationToken token)
    {
        var result = await runner.RunAsync(path, ["branch", "--show-current"], token).ConfigureAwait(false);
        EnsureSucceeded(["branch", "--show-current"], result);
        var branch = result.StandardOutput.Trim();
        if (branch.Length == 0) throw new InvalidOperationException("Check out a branch before Fetch or Pull.");
        return branch;
    }

    private async Task<string> RequireUpstreamAsync(string path, CancellationToken token)
    {
        var result = await runner.RunAsync(path, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"], token).ConfigureAwait(false);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
            throw new InvalidOperationException("Configure the upstream branch before Fetch or Pull.");
        return result.StandardOutput.Trim();
    }

    private async Task<string> RunRequiredOutputAsync(
        string repositoryPath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(repositoryPath, arguments, cancellationToken).ConfigureAwait(false);
        EnsureSucceeded(arguments, result);

        var output = result.StandardOutput.Trim();
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} returned no output.");

        return output;
    }

    private static void EnsureSucceeded(IReadOnlyList<string> arguments, GitCommandResult result)
    {
        if (result.ExitCode == 0)
            return;

        throw new InvalidOperationException(
            $"git {string.Join(' ', arguments)} failed with exit code {result.ExitCode}: {GetError(result)}");
    }

    private static string GetError(GitCommandResult result) =>
        string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput.Trim()
            : result.StandardError.Trim();
}
