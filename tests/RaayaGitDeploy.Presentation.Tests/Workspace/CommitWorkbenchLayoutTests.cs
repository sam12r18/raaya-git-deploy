using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class CommitWorkbenchLayoutTests
{
    [Fact]
    public void ThreePanesRemainUsableWhenDraggedOrWindowShrinks()
    {
        var layout=new CommitWorkbenchLayout();
        var wide=layout.Arrange(1300);
        Assert.Equal(1300,wide.Width);
        Assert.True(wide.Branches>=CommitWorkbenchLayout.MinBranches);
        Assert.True(wide.Commits>=CommitWorkbenchLayout.MinCommits);
        Assert.True(wide.Paths>=CommitWorkbenchLayout.MinPaths);
        var moved=layout.DragLeft(90,wide.Width);
        Assert.Equal(wide.Branches+90,moved.Branches);
        Assert.Equal(wide.Commits-90,moved.Commits);
        Assert.Equal(wide.Paths,moved.Paths);
        moved=layout.DragRight(-80,moved.Width);
        Assert.Equal(wide.Paths+80,moved.Paths);
        var compact=layout.Arrange(350);
        Assert.Equal(CommitWorkbenchLayout.MinWidth,compact.Width);
        Assert.True(compact.Branches>=CommitWorkbenchLayout.MinBranches);
        Assert.True(compact.Commits>=CommitWorkbenchLayout.MinCommits);
        Assert.True(compact.Paths>=CommitWorkbenchLayout.MinPaths);
        Assert.Equal(compact.Width,compact.Branches+compact.Commits+compact.Paths+2*CommitWorkbenchLayout.SplitterWidth);
        var restored=layout.Arrange(1300);
        Assert.Equal(moved.Branches,restored.Branches);
        Assert.Equal(moved.Paths,restored.Paths);
    }

    [Fact]
    public void BranchRowsKeepFullRefsCurrentLocalAndNestedRemoteGroups()
    {
        string[] refs=["HEAD","refs/heads/master","refs/heads/feature/pdf","refs/remotes/origin/master","refs/remotes/origin/team/pdf","refs/remotes/upstream/master"];
        var rows=HistoryBranchTree.Build(refs,"master",new HashSet<string>());
        Assert.Equal("HEAD",rows[0].Reference);
        Assert.True(rows.Single(r=>r.Reference=="refs/heads/master").IsCurrent);
        var remote=rows.Single(r=>r.Reference=="refs/remotes/origin/team/pdf");
        Assert.Equal(3,remote.Depth);
        Assert.Equal("pdf",remote.Name);
        Assert.Equal(3*HistoryBranchTree.IndentWidth,remote.Indent);
        Assert.Equal(3,rows.Count(r=>r.Name=="master"));
        var collapsed=HistoryBranchTree.Build(refs,"master",new HashSet<string>{"folder:refs/remotes/origin"});
        Assert.DoesNotContain(collapsed,r=>r.Reference?.StartsWith("refs/remotes/origin/")==true);
        Assert.Contains(collapsed,r=>r.Reference=="refs/remotes/upstream/master");
    }

    [Fact]
    public void ChangedPathRowKeepsIndentOutsideNameAndExposesSemanticKind()
    {
        var rows=ChangedPathTree.Build(new object[]{
            new GitChange("app/a.php",GitChangeKind.Added),
            new GitChange("app/b.php",GitChangeKind.Modified),
            new GitChange("app/c.php",GitChangeKind.Deleted)
        },new HashSet<string>());
        Assert.Equal(0,rows[0].Indent);
        Assert.Equal(16,rows[1].Indent);
        Assert.Equal("a.php",rows[1].Name);
        Assert.Equal(GitChangeKind.Added,rows[1].VisualKind);
        Assert.Equal(GitChangeKind.Modified,rows[2].VisualKind);
        Assert.Equal(GitChangeKind.Deleted,rows[3].VisualKind);
        Assert.Null(rows[0].VisualKind);
    }
}
