using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.Presentation.Tests.Deployment;

public sealed class ProjectDeploymentHistoryTests
{
    private static DeploymentHistoryEntry Record(string id, string? root, int minutes = 0) => new(id, DateTimeOffset.UnixEpoch.AddMinutes(minutes), "shared", "Same host", true, [], RepositoryPath:root);

    [Fact]
    public void ExactProjectIdentityNotSharedHostOrPathPrefixAndLatestFirst()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-history-a");
        var other = Path.Combine(root, "nested");
        var entries = new[] { Record("older", root), Record("nested", other), Record("prefix", root + "2"), Record("unknown", null), Record("newer", root + Path.DirectorySeparatorChar, 3) };
        Assert.Equal(new[] { "newer", "older" }, ProjectDeploymentHistory.ForRepository(entries, root).Select(e => e.Id));
        Assert.Empty(ProjectDeploymentHistory.ForRepository(entries, null));
        Assert.Single(ProjectDeploymentHistory.ForRepository(entries, other));
    }

    [Fact]
    public void SwitchingProjectsRejectsStaleReadsAndClearsPreviousResultsImmediately()
    {
        var a = Path.Combine(Path.GetTempPath(), "raaya-history-a");
        var b = Path.Combine(Path.GetTempPath(), "raaya-history-b");
        var scope = new ProjectDeploymentHistoryScope();
        Assert.True(scope.SelectProject(a));
        Assert.True(scope.Apply(scope.BeginRead(), [Record("a", a), Record("b", b)]));
        Assert.Equal("a", Assert.Single(scope.Entries).Id);
        var pending = scope.BeginRead();
        Assert.True(scope.SelectProject(b));
        Assert.Empty(scope.Entries);
        Assert.False(scope.Apply(pending, [Record("a", a)]));
        Assert.True(scope.Apply(scope.BeginRead(), [Record("a", a), Record("b", b)]));
        Assert.Equal("b", Assert.Single(scope.Entries).Id);
        Assert.False(scope.SelectProject(b + Path.DirectorySeparatorChar));
        Assert.Single(scope.Entries);
        Assert.True(scope.SelectProject(null));
        Assert.Empty(scope.Entries);
    }

    [Fact]
    public void NewestRefreshWinsEvenWithinSameProject()
    {
        var a = Path.Combine(Path.GetTempPath(), "raaya-history-a");
        var scope = new ProjectDeploymentHistoryScope();
        scope.SelectProject(a);
        var older = scope.BeginRead();
        Assert.True(scope.Apply(scope.BeginRead(), [Record("new", a)]));
        Assert.False(scope.Apply(older, [Record("old", a)]));
        Assert.Equal("new", Assert.Single(scope.Entries).Id);
    }
}
