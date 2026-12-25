using System.Text;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class ProjectHostFileComparisonTests
{
    [Fact]
    public async Task Maps_actual_file_under_current_project_and_reports_diff_equal_missing_binary_and_limits()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"src"));
        var local=Path.Combine(root,"src","index.js");
        await File.WriteAllTextAsync(local,"let x=2;\n",TestContext.Current.CancellationToken);
        var target=ServerProfilePolicy.Create("shared","Host","example.test",21,"user","/project","credential:test",ServerTransportKind.Ftps,[new("src","/project/site")]);
        var host=new FixtureHost();
        try
        {
            host.Reply=new(RemoteFilePreviewKind.Content,Encoding.UTF8.GetBytes("let x=1;\n"));
            var result=await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken);
            Assert.Equal(HostFileComparisonKind.Different,result.Kind);
            Assert.Equal("/project/site/index.js",host.LastPath);
            Assert.Contains("-let x=1;",result.Diff);
            Assert.Contains("+let x=2;",result.Diff);
            Assert.Equal("let x=2;\n",await File.ReadAllTextAsync(local,TestContext.Current.CancellationToken));
            host.Reply=new(RemoteFilePreviewKind.Content,Encoding.UTF8.GetBytes("let x=2;\n"));
            Assert.Equal(HostFileComparisonKind.Equal,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken)).Kind);
            host.Reply=new(RemoteFilePreviewKind.Missing);
            Assert.Equal(HostFileComparisonKind.Missing,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken)).Kind);
            host.Reply=new(RemoteFilePreviewKind.AccessDenied);
            Assert.Equal(HostFileComparisonKind.AccessDenied,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken)).Kind);
            host.Reply=new(RemoteFilePreviewKind.Content,[0,1,2]);
            Assert.Equal(HostFileComparisonKind.Binary,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken)).Kind);
            host.Reply=new(RemoteFilePreviewKind.TooLarge);
            Assert.Equal(HostFileComparisonKind.RemoteTooLarge,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken)).Kind);
            var prior=host.ReadCount;
            Assert.Equal(HostFileComparisonKind.Unmapped,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,["src"],host,host,TestContext.Current.CancellationToken)).Kind);
            Assert.Equal(prior,host.ReadCount);
            await File.WriteAllBytesAsync(local,new byte[BoundedFilePreview.Limit+1],TestContext.Current.CancellationToken);
            Assert.Equal(HostFileComparisonKind.LocalTooLarge,(await ProjectHostFileComparison.CompareAsync(root,"src/index.js",target,[],host,host,TestContext.Current.CancellationToken)).Kind);
            Assert.Equal(prior,host.ReadCount);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task Bounded_reader_refuses_overlimit_even_when_stream_size_unknown()
    {
        await using var exact=new MemoryStream(new byte[BoundedFilePreview.Limit]);
        await using var large=new MemoryStream(new byte[BoundedFilePreview.Limit+1]);
        Assert.Equal(RemoteFilePreviewKind.Content,(await BoundedFilePreview.ReadAsync(exact,TestContext.Current.CancellationToken)).Kind);
        Assert.Equal(RemoteFilePreviewKind.TooLarge,(await BoundedFilePreview.ReadAsync(large,TestContext.Current.CancellationToken)).Kind);
    }

    private sealed class FixtureHost:IRemoteFolderBrowser,IRemoteFilePreviewReader
    {
        public RemoteFilePreview Reply{get;set;}=new(RemoteFilePreviewKind.Missing);
        public string? LastPath{get;private set;}
        public int ReadCount{get;private set;}
        public Task<IReadOnlyList<string>> ListDirectoriesAsync(ServerProfile profile,string directory,CancellationToken ct)=>
            Task.FromResult<IReadOnlyList<string>>(directory switch{"/"=>["project"],"/project"=>["site"],_=>[]});
        public Task<RemoteFilePreview> ReadFilePreviewAsync(ServerProfile profile,string path,CancellationToken ct)
        {LastPath=path;ReadCount++;return Task.FromResult(Reply);}
    }
}
