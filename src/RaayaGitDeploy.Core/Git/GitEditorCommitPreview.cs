namespace RaayaGitDeploy.Core.Git;

/// <summary>Exact reviewed working-copy bytes and full Git patch for an explicitly selected tracked file.</summary>
public sealed record GitEditorCommitFile(string Path,string Sha256,string Diff);
public sealed record GitEditorCommitPreview(GitRepositoryContext Context,IReadOnlyList<GitEditorCommitFile> Files);
