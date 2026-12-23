namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectCommitHistoryPage(int Number,IReadOnlyList<DirectGitHubCommit> Commits,bool HasMore);

/// <summary>Bounded, ordered pages anchored to one immutable pulled SHA.</summary>
public static class DirectCommitHistory
{
    public const int PageSize=30;
    public const int MaxPages=20;
    public const int MaxSelected=30;

    public static IReadOnlyList<DirectGitHubCommit> Append(string pulledHead,IReadOnlyList<DirectGitHubCommit> existing,DirectCommitHistoryPage page)
    {
        if(page.Number<1||page.Number>MaxPages||page.Commits.Count>PageSize||
           (page.HasMore && (page.Commits.Count!=PageSize||page.Number==MaxPages))||
           existing.Count!=(page.Number-1)*PageSize||
           (page.Number==1&&(page.Commits.Count==0||!string.Equals(page.Commits[0].Sha,pulledHead,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("GitHub returned an inconsistent pinned commit history page.");
        var ids=existing.Select(c=>c.Sha).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var commit in page.Commits)
        {
            if(commit.Sha.Length!=40||!commit.Sha.All(Uri.IsHexDigit)||!ids.Add(commit.Sha))
                throw new InvalidOperationException("GitHub returned an invalid or repeated commit in the pinned history.");
        }
        return existing.Concat(page.Commits).ToArray();
    }

    /// <summary>Independently verify every requested commit against the same ordered pinned history, not UI state.</summary>
    public static async Task<IReadOnlyList<DirectGitHubCommit>> FindSelectedAsync(IDirectCommitSource source,string repository,string pulledHead,
        IReadOnlySet<string> selected,CancellationToken ct)
    {
        if(selected.Count is <1 or >MaxSelected)throw new InvalidOperationException("Select between one and thirty unique commits.");
        IReadOnlyList<DirectGitHubCommit> history=[];
        for(int pageNumber=1;pageNumber<=MaxPages;pageNumber++)
        {
            ct.ThrowIfCancellationRequested();
            var page=await source.GetCommitPageAsync(repository,pulledHead,pageNumber,ct).ConfigureAwait(false);
            if(page.Number!=pageNumber)throw new InvalidOperationException("GitHub returned the wrong history page.");
            history=Append(pulledHead,history,page);
            var ordered=history.Where(c=>selected.Contains(c.Sha)).ToArray();
            if(ordered.Length==selected.Count)return ordered;
            if(!page.HasMore)break;
        }
        throw new InvalidOperationException("A selected commit is not in the supported pulled history (up to 600 commits).");
    }
}
