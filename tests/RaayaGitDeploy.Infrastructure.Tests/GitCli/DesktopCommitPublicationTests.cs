using System.Text;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class DesktopCommitPublicationTests
{
    [Theory]
    [InlineData(true, false, CommitPublicationState.Published)]
    [InlineData(false, false, CommitPublicationState.Partial)]
    [InlineData(false, true, CommitPublicationState.Unknown)]
    public async Task CompareExactCommitAndMappedDestination(bool secondMatches, bool unavailable, CommitPublicationState expected)
    {
        var ct=TestContext.Current.CancellationToken;
        var root=Path.Combine(Path.GetTempPath(), $"rgd-compare-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);
            return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");
            await Git("config","user.name","Test");
            await Git("config","user.email","test@example.invalid");
            await Git("config","commit.gpgsign","false");
            Directory.CreateDirectory(Path.Combine(root,"app"));
            Directory.CreateDirectory(Path.Combine(root,"tools"));
            await File.WriteAllBytesAsync(Path.Combine(root,"app","x.bin"),[1,2,3],ct);
            await File.WriteAllBytesAsync(Path.Combine(root,"app","y.bin"),[4,5,6],ct);
            await File.WriteAllTextAsync(Path.Combine(root,"app",".env"),"test-only",ct);
            await File.WriteAllTextAsync(Path.Combine(root,"tools","note.txt"),"unmapped",ct);
            await Git("add",".");
            await Git("commit","-m","original");
            var sha=await Git("rev-parse","HEAD");
            await File.WriteAllBytesAsync(Path.Combine(root,"app","x.bin"),[9,9,9],ct);
            await Git("add","app/x.bin");
            await Git("commit","-m","newer");
            var profile=new ServerProfile("target","test","example.invalid",21,"user","/home",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftp,[new("app","/home/site")]);
            var remote=new FakeReader(new Dictionary<string,RemoteBlobRead>{
                ["/home/site/x.bin"]=new(RemoteBlobReadKind.Content,[1,2,3]),
                ["/home/site/y.bin"]=unavailable?new(RemoteBlobReadKind.Unknown,null):new(RemoteBlobReadKind.Content,secondMatches?[4,5,6]:[4,5,9])
            });
            var actual=await new DesktopCommitPublicationService(new GitRepositoryService(runner),remote).CompareAsync(root,sha,profile,ct);
            Assert.Equal(expected,actual.State);
            Assert.Equal(2,actual.Skipped);
            Assert.Equal(new[]{"/home/site/x.bin","/home/site/y.bin"},remote.Paths.Order());
            Assert.Equal(ServerTargetIdentity.Fingerprint(profile),actual.TargetFingerprint);
            Assert.Equal(new byte[]{9,9,9},await File.ReadAllBytesAsync(Path.Combine(root,"app","x.bin"),ct));
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(root,true);
        }
    }

    private sealed class FakeReader(Dictionary<string,RemoteBlobRead> bytes):IRemoteBlobReader
    {
        public List<string> Paths {get;}=[];
        public Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)
        {
            Paths.Add(path);
            Assert.True(bytes.ContainsKey(path),"Unexpected remote access: "+path);
            return Task.FromResult(bytes[path]);
        }
    }
}
