using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;
public sealed class DirectProjectHistoryTests
{
    private static DirectProject Project()=>DirectProject.Create("Sample","owner/repo","main","profile","owner");
    [Fact]
    public void Project_id_scopes_new_history_even_if_profile_changes()
    {
        var p=Project();var other=Project();
        var entry=new DeploymentHistoryEntry("run",DateTimeOffset.UtcNow,"old","Host",true,[],RepositoryPath:"github:owner/repo",ProjectId:p.Id);
        Assert.True(DirectProjectHistory.Matches(entry,p,[p,other]));
        Assert.False(DirectProjectHistory.Matches(entry,other,[p,other]));
        Assert.True(DirectProjectHistory.Matches(entry,null,[p,other]));
    }
    [Fact]
    public void Legacy_history_is_not_misattributed_if_two_projects_share_repo_and_host()
    {
        var p=Project();var other=Project();
        var entry=new DeploymentHistoryEntry("run",DateTimeOffset.UtcNow,"profile","Host",true,[],RepositoryPath:"github:owner/repo");
        Assert.True(DirectProjectHistory.Matches(entry,p,[p]));
        Assert.False(DirectProjectHistory.Matches(entry,p,[p,other]));
        Assert.True(DirectProjectHistory.Matches(entry,null,[p,other]));
    }
}
