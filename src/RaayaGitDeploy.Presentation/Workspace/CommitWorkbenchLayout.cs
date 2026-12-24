namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Three persistent work panes; narrow windows scroll rather than dropping a panel.</summary>
public sealed record CommitWorkbenchColumns(double Width,double Branches,double Commits,double Paths);

public sealed class CommitWorkbenchLayout
{
    public const double MinBranches=150,MinCommits=420,MinPaths=240,SplitterWidth=8;
    public const double MinWidth=MinBranches+MinCommits+MinPaths+2*SplitterWidth;
    private double _preferredBranches=190,_preferredPaths=310;

    public CommitWorkbenchColumns Arrange(double viewport)
    {
        var width=double.IsFinite(viewport)?Math.Max(MinWidth,viewport):MinWidth;
        var available=width-2*SplitterWidth-MinCommits;
        var sidesExtra=available-MinBranches-MinPaths;
        var branchExtra=Math.Max(0,_preferredBranches-MinBranches);
        var pathExtra=Math.Max(0,_preferredPaths-MinPaths);
        var totalExtra=branchExtra+pathExtra;
        var scale=totalExtra==0?1:Math.Min(1,sidesExtra/totalExtra);
        var branches=MinBranches+branchExtra*scale;
        var paths=MinPaths+pathExtra*scale;
        return new(width,branches,width-2*SplitterWidth-branches-paths,paths);
    }

    public CommitWorkbenchColumns DragLeft(double delta,double viewport)
    {
        var current=Arrange(viewport);
        if(!double.IsFinite(delta))return current;
        _preferredBranches=Math.Clamp(current.Branches+delta,MinBranches,current.Branches+current.Commits-MinCommits);
        _preferredPaths=current.Paths;
        return Arrange(viewport);
    }

    public CommitWorkbenchColumns DragRight(double delta,double viewport)
    {
        var current=Arrange(viewport);
        if(!double.IsFinite(delta))return current;
        _preferredPaths=Math.Clamp(current.Paths-delta,MinPaths,current.Paths+current.Commits-MinCommits);
        _preferredBranches=current.Branches;
        return Arrange(viewport);
    }
}
