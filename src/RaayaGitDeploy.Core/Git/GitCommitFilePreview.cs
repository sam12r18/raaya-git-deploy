namespace RaayaGitDeploy.Core.Git;

/// <summary>A read-only snapshot preview. Null text means unavailable; empty text is a valid empty file.</summary>
public sealed record GitCommitFilePreview(string CommitSha, string Path, string? Text, string? UnavailableReason);
