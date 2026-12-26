using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using System.Text;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class RemoteToLocalCopyTests
{
    private static ServerProfile Profile(params DeploymentPathMapping[] mappings)=>
        ServerProfilePolicy.Create("p","Test","fixture.invalid",22,"test","/site","key",ServerTransportKind.Sftp,mappings) with{UsesProjectDestination=true};
    [Fact]
    public async Task ReviewedCopyRejectsLocalOrRemoteChangesAndWritesOnlyExplicitCleanFile()
    {
        var ct=TestContext.Current.CancellationToken;
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var file=Path.Combine(root,"index.php");
        try{
            await File.WriteAllTextAsync(file,"local",ct);
            var target=Profile(new DeploymentPathMapping(".","/site"));
            var transport=new FakeRemote();
            var host=new RemoteProjectFileWorkspace(target,transport,_=>Task.FromResult(target));
            var git=new FakeGit(root);
            var copy=new RemoteToLocalCopy(host,git,root,()=>true);
            var review=await copy.PrepareAsync("/site/index.php",ct);
            await File.WriteAllTextAsync(file,"local changed",ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>copy.ApplyAsync(review,true,ct));
            Assert.Equal("local changed",await File.ReadAllTextAsync(file,ct));
            await File.WriteAllTextAsync(file,"local",ct);
            review=await copy.PrepareAsync("/site/index.php",ct);
            transport.Text="remote changed";
            await Assert.ThrowsAsync<InvalidOperationException>(()=>copy.ApplyAsync(review,true,ct));
            Assert.Equal("local",await File.ReadAllTextAsync(file,ct));
            git.Clean=false;
            await Assert.ThrowsAsync<InvalidOperationException>(()=>copy.PrepareAsync("/site/index.php",ct));
            git.Clean=true;
            review=await copy.PrepareAsync("/site/index.php",ct);
            await copy.ApplyAsync(review,true,ct);
            Assert.Equal("remote changed",await File.ReadAllTextAsync(file,ct));
            Assert.Single(Directory.GetFiles(root));
        }finally{Directory.Delete(root,true);}
    }

    private sealed class FakeRemote:IRemoteProjectFileEditorTransport
    {
        public string Text="remote";
        public Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile p,string directory,CancellationToken ct)=>
            Task.FromResult<IReadOnlyList<RemoteEditorEntry>>([new("index.php",RemoteEditorEntryKind.File)]);
        public Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile p,string file,CancellationToken ct)=>
            Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Content,Encoding.UTF8.GetBytes(Text)));
        public Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile p,string file,string sha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)=>
            throw new InvalidOperationException("The local copy must never write the host.");
    }
    private sealed class FakeGit(string root):IGitRepositoryService
    {
        public bool Clean=true;
        public Task<GitRepositoryContext> GetContextAsync(string path,CancellationToken ct)=>Task.FromResult(new GitRepositoryContext(root,"main",new string('a',40)));
        public Task<bool> IsSelectedHeadFileCleanAsync(string path,string sha,string relative,CancellationToken ct)=>Task.FromResult(Clean);
        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path,CancellationToken ct)=>Task.FromResult<IReadOnlyList<GitWorkingTreeChange>>([]);
        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string repositoryPath,GitComparisonRequest request,CancellationToken ct)=>Task.FromResult<IReadOnlyList<GitChange>>([]);
        public Task<string> GetDiffAsync(string repositoryPath,string path,string? baseRef,CancellationToken ct)=>Task.FromResult(string.Empty);
        public Task<string> GetDiffAsync(string repositoryPath,string path,string? baseRef,long maxBytes,CancellationToken ct)=>Task.FromResult(string.Empty);
    }

    [Fact]
    public void ReverseMappingRequiresUniqueRoundTripAndBlocksSensitivePaths()
    {
        var target=Profile(new("app","/site/public"),new("views","/site/templates"));
        Assert.Equal("app/index.php",RemoteToLocalCopy.ReverseMap(target,"/site/public/index.php"));
        Assert.Equal("views/home.blade.php",RemoteToLocalCopy.ReverseMap(target,"/site/templates/home.blade.php"));
        Assert.Throws<InvalidOperationException>(()=>RemoteToLocalCopy.ReverseMap(target,"/site/unmapped.php"));
        Assert.Throws<InvalidOperationException>(()=>RemoteToLocalCopy.ReverseMap(target,"/site/public/.env"));
        var ambiguous=Profile(new("a","/site/public"),new("b","/site/public"));
        Assert.Throws<InvalidOperationException>(()=>RemoteToLocalCopy.ReverseMap(ambiguous,"/site/public/index.php"));
    }
}
