using RaayaGitDeploy.Android.Core.Direct;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectSessionCacheTests
{
    private static readonly string Sha=new('a',40);
    private static DirectProject Project(long account=1,string repo="owner/repo") =>
        DirectProject.Create("Sample",repo,"main","profile","owner") with {GitHubAccountId=account,PulledHead=Sha};
    [Fact]
    public void Files_are_reused_by_same_account_and_repository_without_retaining_patch_text()
    {
        var cache=new DirectSessionCache();var project=Project();
        cache.PutFiles(project,new(Sha,[new("src/file.php","modified",null,1,1,"test patch")],true));
        Assert.True(cache.TryGetFiles(Project(),Sha,out var value));
        Assert.Null(Assert.Single(value!.Files).Patch);
        Assert.False(cache.TryGetFiles(Project(2),Sha,out _));
        Assert.False(cache.TryGetFiles(Project(repo:"owner/other"),Sha,out _));
        cache.Clear();Assert.False(cache.TryGetFiles(project,Sha,out _));
    }
    [Fact]
    public void Incomplete_file_data_is_not_cached()
    {
        var cache=new DirectSessionCache();cache.PutFiles(Project(),new(Sha,[],false));
        Assert.False(cache.TryGetFiles(Project(),Sha,out _));
    }
    [Fact]
    public void History_is_scoped_to_immutable_head_and_account()
    {
        var cache=new DirectSessionCache();var project=Project();
        cache.PutHistory(project,new([new(Sha,"sample","owner",null)],1,false));
        Assert.True(cache.TryGetHistory(project,out var value));
        Assert.Single(value!.Commits);
        Assert.False(cache.TryGetHistory(project with {PulledHead=new string('b',40)},out _));
        Assert.False(cache.TryGetHistory(Project(2),out _));
    }
}
