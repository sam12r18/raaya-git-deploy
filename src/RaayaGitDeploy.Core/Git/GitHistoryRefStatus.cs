namespace RaayaGitDeploy.Core.Git;

public sealed record GitHistoryRefStatus(string Reference,string? LocalRef,string? RemoteRef,int? Ahead,int? Behind,
    IReadOnlyList<string> IncomingCommitShas,string? Detail=null,string? RefHead=null,IReadOnlyList<string>? KnownLocalCommitShas=null)
{
    public bool IsCompared=>Ahead.HasValue&&Behind.HasValue;
    public string Summary=>IsCompared
        ? $"{LocalRef?["refs/heads/".Length..]} ↔ {RemoteRef?["refs/remotes/".Length..]} • {Behind} incoming / {Ahead} ahead"
        : Detail??"No corresponding local/upstream branch; incoming status unknown.";
}
