namespace RaayaGitDeploy.Core.Git;

public sealed record GitCommitInfo(
    string Sha,
    string ShortSha,
    string Subject,
    string AuthorName,
    DateTimeOffset AuthorDate)
{
    public IReadOnlyList<string> ParentShas { get; init; } = [];
    public CommitGraphRow Graph { get; init; } = CommitGraphRow.Empty;
    public string AuthorDateDisplay => AuthorDate.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    public string AuthorDateTooltip => AuthorDate.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture);
}
