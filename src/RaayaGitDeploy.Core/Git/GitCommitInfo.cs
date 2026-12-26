namespace RaayaGitDeploy.Core.Git;

public enum CommitHistoryPresence { Unknown, Local, Incoming }

public sealed record GitCommitInfo(
    string Sha,
    string ShortSha,
    string Subject,
    string AuthorName,
    DateTimeOffset AuthorDate)
{
    public IReadOnlyList<string> ParentShas { get; init; } = [];
    public bool IsIncoming { get; init; }
    public string IncomingLabel => IsIncoming ? "↓ Incoming" : "";
    public CommitHistoryPresence HistoryPresence { get; init; }
    public string HistoryPresenceLabel => HistoryPresence switch
    {
        CommitHistoryPresence.Local => "Local",
        CommitHistoryPresence.Incoming => "↓ Incoming",
        _ => "Unknown"
    };
    public string HistoryPresenceTooltip => HistoryPresence switch
    {
        CommitHistoryPresence.Local => "Reachable from the selected local branch or the corresponding local branch.",
        CommitHistoryPresence.Incoming => "Present on the selected remote-tracking ref but not reachable from its corresponding local branch.",
        _ => "No unambiguous local/remote ancestry comparison is available."
    };
    public CommitGraphRow Graph { get; init; } = CommitGraphRow.Empty;
    public string AuthorDateDisplay => AuthorDate.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    public string AuthorDateTooltip => AuthorDate.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture);
}
