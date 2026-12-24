namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectHistorySnapshot(IReadOnlyList<DirectGitHubCommit> Commits,int Page,bool HasMore);

/// <summary>Memory-only metadata scoped to the verified account, canonical repository and immutable Git object.</summary>
public sealed class DirectSessionCache
{
    private const int MaxFileEntries=160,MaxCachedRows=16000,MaxHistories=12;
    private readonly Dictionary<(long,string,string),DirectGitHubCommitFiles> _files=[];
    private readonly Dictionary<(long,string,string),DirectHistorySnapshot> _history=[];
    private int _rows;
    private static (long,string,string) Key(DirectProject project,string sha)=>
        (project.GitHubAccountId??0,project.Repository.ToLowerInvariant(),sha.ToLowerInvariant());

    public bool TryGetFiles(DirectProject project,string sha,out DirectGitHubCommitFiles? value)
    {value=null;return project.GitHubAccountId is >0&&_files.TryGetValue(Key(project,sha),out value);}
    public void PutFiles(DirectProject project,DirectGitHubCommitFiles value)
    {
        if(project.GitHubAccountId is not >0||!value.IsComplete||value.Files.Count>MaxCachedRows)return;
        var key=Key(project,value.CommitSha);
        if(_files.Remove(key,out var old))_rows-=old.Files.Count;
        while(_files.Count>=MaxFileEntries||_rows+value.Files.Count>MaxCachedRows)
        {
            var first=_files.First();_rows-=first.Value.Files.Count;_files.Remove(first.Key);
        }
        // Never retain patch text or blobs just to display file names and counts.
        _files[key]=value with{Files=value.Files.Select(f=>f with{Patch=null}).ToArray()};_rows+=value.Files.Count;
    }
    public bool TryGetHistory(DirectProject project,out DirectHistorySnapshot? value)
    {value=null;return project.GitHubAccountId is >0&&project.PulledHead is string head&&_history.TryGetValue(Key(project,head),out value);}
    public void PutHistory(DirectProject project,DirectHistorySnapshot value)
    {
        if(project.GitHubAccountId is not >0||project.PulledHead is not string head||value.Commits.Count==0||
           !string.Equals(value.Commits[0].Sha,head,StringComparison.OrdinalIgnoreCase)||value.Commits.Count>DirectCommitHistory.PageSize*DirectCommitHistory.MaxPages)return;
        var key=Key(project,head);_history.Remove(key);
        if(_history.Count>=MaxHistories)_history.Remove(_history.Keys.First());
        _history[key]=value with{Commits=value.Commits.ToArray()};
    }
    public void Clear(){_files.Clear();_history.Clear();_rows=0;}
}
