using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Core.Tests.Deployment;

public sealed class MappingFolderPathsTests
{
    private static ServerProfile Connection() => ServerProfilePolicy.Create("one","Host","example.test",21,"account","/","credential:test",ServerTransportKind.Ftps);

    [Fact]
    public async Task Remote_browser_only_walks_verified_directories_and_filters_unsafe_names()
    {
        var browser=new FixtureBrowser(new Dictionary<string,string[]> {
            ["/"]=["projects","other","..","/outside","bad/path","bad\\path",".","name=>bad"],
            ["/projects"]=["site","other"],
            ["/projects/site"]=["assets","images",".","../escape"]});
        var result=await MappingFolderPaths.ListVerifiedRemoteAsync(browser,Connection(),"/projects/site",CancellationToken.None);
        Assert.Equal(new[]{"assets","images"},result);
        Assert.Equal(new[]{"/","/projects","/projects/site"},browser.Requests);
        browser.Requests.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>MappingFolderPaths.ListVerifiedRemoteAsync(browser,Connection(),"/projects/link",CancellationToken.None));
        Assert.Equal(new[]{"/","/projects"},browser.Requests);
        Assert.False(MappingFolderPaths.IsRemoteWithin("/projects/site","/projects/site-other"));
        Assert.True(MappingFolderPaths.IsRemoteWithin("/projects/site","/projects/site/assets"));
        Assert.Equal("/projects/site",MappingFolderPaths.RemoteParent("/projects/site/assets"));
        Assert.Throws<ArgumentException>(()=>MappingFolderPaths.RemoteChild("/projects","../other"));
    }

    [Fact]
    public void Local_picker_returns_relative_prefix_and_refuses_sibling_and_metadata()
    {
        var fixture=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var root=Path.Combine(fixture,"repo");
        var inside=Path.Combine(root,"src","public");
        var outside=Path.Combine(fixture,"repo-other");
        Directory.CreateDirectory(inside);Directory.CreateDirectory(outside);Directory.CreateDirectory(Path.Combine(root,".git"));
        try
        {
            Assert.Equal(".",MappingFolderPaths.LocalPrefix(root,root));
            Assert.Equal("src/public",MappingFolderPaths.LocalPrefix(root,inside));
            Assert.Equal(new[]{"src"},MappingFolderPaths.ListLocal(root,root));
            Assert.Throws<InvalidOperationException>(()=>MappingFolderPaths.LocalPrefix(root,outside));
            Assert.Throws<ArgumentException>(()=>MappingFolderPaths.LocalPrefix(root,Path.Combine(root,".git")));
        }
        finally {Directory.Delete(fixture,true);}
    }

    private sealed class FixtureBrowser(Dictionary<string,string[]> folders):IRemoteFolderBrowser
    {
        public List<string> Requests{get;}=[];
        public Task<IReadOnlyList<string>> ListDirectoriesAsync(ServerProfile profile,string directory,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();Requests.Add(directory);
            return Task.FromResult<IReadOnlyList<string>>(folders[directory]);
        }
    }
}
