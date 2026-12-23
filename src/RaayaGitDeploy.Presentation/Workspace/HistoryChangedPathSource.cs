using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>The exact per-commit change underlying a unique changed-path row.</summary>
public sealed record HistoryChangedPathSource(GitCommitInfo Commit, GitChange Change)
{
    public string Label => $"{Commit.ShortSha} • {Change.Kind} • {Commit.Subject}" +
        (Change.OriginalPath is null ? "" : $" (from {Change.OriginalPath})");
}
