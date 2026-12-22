using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class ChangedPathTreeTests
{
    [Fact]
    public void FoldersExpandCollapseAndSelectedFoldersDeduplicateDescendantPaths()
    {
        var first = new GitChange("api/app/One.php", GitChangeKind.Modified);
        var second = new GitChange("api/routes.php", GitChangeKind.Modified);
        var third = new GitChange("web/index.html", GitChangeKind.Added);
        var rows = ChangedPathTree.Build(new object[] { first, second, third }, new HashSet<string>());
        Assert.Equal(new[] { "api", "api/app", "api/app/One.php", "api/routes.php", "web", "web/index.html" }, rows.Select(row => row.Path));
        var selected = ChangedPathTree.SelectFiles<GitChange>(rows.Where(row => row.Path is "api" or "api/app/One.php"));
        Assert.Equal(new[] { first, second }, selected);
        var collapsed = ChangedPathTree.Build(new object[] { first, second, third }, new HashSet<string> { "api" });
        Assert.Equal(new[] { "api", "web", "web/index.html" }, collapsed.Select(row => row.Path));
        Assert.Equal(new[] { first, second }, ChangedPathTree.SelectFiles<GitChange>(collapsed.Take(1)));
    }
}
