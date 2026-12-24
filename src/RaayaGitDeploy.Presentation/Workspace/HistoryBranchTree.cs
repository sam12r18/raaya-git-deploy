namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Stable full Git refs remain distinct even when displayed leaf names are the same.</summary>
public sealed record HistoryBranchRow(string Key,string Name,int Depth,string? Reference,bool IsExpanded,bool IsCurrent)
{
    public bool IsFolder=>Reference is null;
    public double Indent=>Depth*HistoryBranchTree.IndentWidth;
    public string Chevron=>IsFolder?(IsExpanded?"▾":"▸"):"";
    public string IconGlyph=>IsFolder?"\uE8B7":IsCurrent?"\uE73E":"\uE8AB";
    public string Tooltip=>Reference??Name;
    public string CurrentMark=>IsCurrent?"●":"";
}

/// <summary>Flattened, expandable branch tree. Selection is a ref only; it performs no Git operations.</summary>
public static class HistoryBranchTree
{
    public const double IndentWidth=14;
    public static IReadOnlyList<HistoryBranchRow> Build(IEnumerable<string> refs,string? currentBranch,IReadOnlySet<string> collapsed)
    {
        var all=refs.Distinct(StringComparer.Ordinal).ToArray();
        var rows=new List<HistoryBranchRow> {new("ref:HEAD",string.IsNullOrEmpty(currentBranch)?"HEAD":$"HEAD · {currentBranch}",0,"HEAD",false,true)};
        void Visit(string prefix,int depth,IEnumerable<string> remaining)
        {
            foreach(var group in remaining.GroupBy(r=>r[prefix.Length..].Split('/')[0],StringComparer.Ordinal)
                .OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase).ThenBy(g=>g.Key,StringComparer.Ordinal))
            {
                var full=prefix+group.Key;
                var folders=group.Where(r=>r.Length>full.Length).ToArray();
                if(folders.Length>0)
                {
                    var key="folder:"+full;
                    var expanded=!collapsed.Contains(key);
                    rows.Add(new(key,group.Key,depth,null,expanded,false));
                    if(expanded)Visit(full+"/",depth+1,folders);
                }
                if(group.Any(r=>r==full))
                    rows.Add(new("ref:"+full,group.Key,depth,full,false,full=="refs/heads/"+currentBranch));
            }
        }
        void Root(string label,string prefix)
        {
            var key="folder:"+prefix;
            var expanded=!collapsed.Contains(key);
            rows.Add(new(key,label,0,null,expanded,false));
            if(expanded)Visit(prefix+"/",1,all.Where(r=>r.StartsWith(prefix+"/",StringComparison.Ordinal)));
        }
        Root("Local","refs/heads");
        Root("Remote","refs/remotes");
        return rows;
    }
}
