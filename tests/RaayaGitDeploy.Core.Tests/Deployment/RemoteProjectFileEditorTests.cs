using RaayaGitDeploy.Core.Deployment;
using System.Security.Cryptography;
using System.Text;

namespace RaayaGitDeploy.Core.Tests.Deployment;

public sealed class RemoteProjectFileEditorTests
{
    private static ServerProfile Target(ServerTransportKind transport=ServerTransportKind.Sftp)=>
        ServerProfilePolicy.Create("profile","Test","fixture.invalid",null,"test","/site","key",transport,
            ftpsCertificateSha256:transport==ServerTransportKind.Ftps?new string('A',64):null) with{UsesProjectDestination=true};
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Bytes(string value)=>Encoding.UTF8.GetBytes(value);

    [Fact]
    public async Task SensitiveReviewRequiresBothConfirmationsAndExactSessionBytes()
    {
        var ct=TestContext.Current.CancellationToken;
        var target=Target();var transport=new EditorTransport();
        var current=target;
        var workspace=new RemoteProjectFileWorkspace(target,transport,_=>Task.FromResult(current));
        var original=await workspace.OpenAsync("/site/.env",ct);
        Assert.True(original.Sensitive);
        Assert.Equal("PASSWORD=old\r\n",original.Text);
        var review=workspace.PrepareReview(original,"PASSWORD=new\n");
        Assert.DoesNotContain("old",review.MaskedSummary);Assert.DoesNotContain("new",review.MaskedSummary);
        Assert.Contains("PASSWORD=old",review.RevealInLocalUi());Assert.Contains("PASSWORD=new",review.RevealInLocalUi());
        Assert.DoesNotContain("old",original.ToString());Assert.DoesNotContain("new",review.ToString());
        Assert.DoesNotContain("PASSWORD",System.Text.Json.JsonSerializer.Serialize(original));
        Assert.DoesNotContain("PASSWORD",System.Text.Json.JsonSerializer.Serialize(review));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.SaveReviewedAsync(review,"PASSWORD=new\n",true,ct));
        workspace.ConfirmFirstReview(review);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.SaveReviewedAsync(review,"PASSWORD=new\n",false,ct));
        Assert.Equal(0,transport.Saves);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.SaveReviewedAsync(review,"PASSWORD=other\n",true,ct));
        review=workspace.PrepareReview(original,"PASSWORD=new\n");
        workspace.ConfirmFirstReview(review);
        Assert.Equal(RemoteEditorSaveState.Verified,await workspace.SaveReviewedAsync(review,"PASSWORD=new\n",true,ct));
        Assert.Equal("PASSWORD=new\r\n",transport.SavedText);
        var other=new RemoteProjectFileWorkspace(target,transport,_=>Task.FromResult(target));
        Assert.Throws<InvalidOperationException>(()=>other.PrepareReview(original,"other"));
        current=target with{RemoteRoot="/different"};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.OpenAsync("/site/.env",ct));
        Assert.Equal(1,transport.Saves);
    }

    [Fact]
    public async Task UntrustedProviderErrorTextIsNeverForwardedToEditorNotices()
    {
        var target=Target();var transport=new EditorTransport{UntrustedError=true};
        var workspace=new RemoteProjectFileWorkspace(target,transport,_=>Task.FromResult(target));
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.OpenAsync("/site/.env",TestContext.Current.CancellationToken));
        Assert.DoesNotContain("PASSWORD",error.ToString());
        Assert.DoesNotContain("synthetic-secret",error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task EditorScopeRejectsPlainFtpPathEscapesAndRequiresBothFtpsReviews()
    {
        var ct=TestContext.Current.CancellationToken;var transport=new EditorTransport();
        var target=Target(ServerTransportKind.Ftps);
        var workspace=new RemoteProjectFileWorkspace(target,transport,_=>Task.FromResult(target));
        Assert.False(workspace.CanAttemptAtomicSave);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.OpenAsync("/other/.env",ct));
        await Assert.ThrowsAsync<ArgumentException>(()=>workspace.OpenAsync("/site/../other",ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.OpenAsync("/site/.git/config",ct));
        var document=await workspace.OpenAsync("/site/.env",ct);
        var review=workspace.PrepareReview(document,"PASSWORD=new");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.SaveReviewedAsync(review,"PASSWORD=new",true,ct));
        workspace.ConfirmFirstReview(review);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>workspace.SaveReviewedAsync(review,"PASSWORD=new",false,ct));
        Assert.Equal(0,transport.Saves);
        Assert.Equal(RemoteEditorSaveState.Verified,await workspace.SaveReviewedAsync(review,"PASSWORD=new",true,ct));
        Assert.Throws<InvalidOperationException>(()=>new RemoteProjectFileWorkspace(Target(ServerTransportKind.Ftp),transport,_=>Task.FromResult(target)));
        Assert.Equal(1,transport.Saves);
    }

    [Fact]
    public async Task TypedTraversalRejectsAmbiguousOrMissingAncestor()
    {
        var ct=TestContext.Current.CancellationToken;
        var fake=new FakeConnection();
        await RemoteEditorPaths.RequireRegularEntryAsync("/site/.env",fake.ListAsync,ct);
        fake.Ambiguous=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>RemoteEditorPaths.RequireRegularEntryAsync("/site/.env",fake.ListAsync,ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>RemoteEditorPaths.RequireRegularEntryAsync("/linked/.env",fake.ListAsync,ct));
    }

    [Fact]
    public async Task AtomicEditRequiresPrivateStageExactContentAndReadback()
    {
        var ct=TestContext.Current.CancellationToken;
        var fake=new FakeConnection();var old=Bytes("PASSWORD=old\n");var next=Bytes("PASSWORD=new\n");
        var result=await RemoteAtomicEditor.SaveAsync(fake,"/site/.env",Hash(old),next,_=>Task.CompletedTask,ct);
        Assert.Equal(RemoteEditorSaveState.Verified,result);
        Assert.Equal(next,fake.Files["/site/.env"].Bytes);
        Assert.Single(fake.Files);
        Assert.Equal(1,fake.Replaces);
        Assert.True(fake.Calls.IndexOf("private")<fake.Calls.IndexOf("write"));
        Assert.Equal(384,fake.Files["/site/.env"].Mode);
    }

    [Theory]
    [InlineData("changed-before")]
    [InlineData("changed-after-stage")]
    [InlineData("unsafe-mode")]
    [InlineData("unsupported-rename")]
    public async Task ConflictOrUnsupportedOperationNeverUsesInPlaceFallback(string scenario)
    {
        var ct=TestContext.Current.CancellationToken;var fake=new FakeConnection();
        var before=Bytes("PASSWORD=old\n");
        if(scenario=="changed-before")fake.Files["/site/.env"].Bytes=Bytes("someone else");
        if(scenario=="unsafe-mode")fake.Files["/site/.env"].Mode=420;
        if(scenario=="unsupported-rename")fake.FailRename=true;
        var checks=0;
        Task Check(CancellationToken _)
        {
            if(++checks==2&&scenario=="changed-after-stage")fake.Files["/site/.env"].Bytes=Bytes("changed on host");
            return Task.CompletedTask;
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>RemoteAtomicEditor.SaveAsync(fake,"/site/.env",Hash(before),Bytes("PASSWORD=new\n"),Check,ct));
        Assert.Single(fake.Files);Assert.NotEqual("PASSWORD=new\n",Encoding.UTF8.GetString(fake.Files["/site/.env"].Bytes));
        Assert.Equal(0,fake.Replaces);
        if(scenario is "changed-before" or "unsafe-mode")Assert.DoesNotContain("write",fake.Calls);
    }

    private sealed class EditorTransport:IRemoteProjectFileEditorTransport
    {
        public int Saves;public string? SavedText;public bool UntrustedError;
        public Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile p,string path,CancellationToken ct)=>
            Task.FromResult<IReadOnlyList<RemoteEditorEntry>>([new(".env",RemoteEditorEntryKind.File)]);
        public Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile p,string path,CancellationToken ct)=>
            UntrustedError?Task.FromException<RemoteFilePreview>(new InvalidOperationException("PASSWORD=synthetic-secret")):
                Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Content,Bytes("PASSWORD=old\r\n")));
        public async Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile p,string file,string sha,byte[] content,Func<CancellationToken,Task> revalidate,CancellationToken ct)
        {await revalidate(ct);Saves++;SavedText=Encoding.UTF8.GetString(content);return RemoteEditorSaveState.Verified;}
    }
    private sealed class FakeFile(byte[] bytes,int mode=384)
    {
        public byte[] Bytes=bytes;public int Mode=mode;
    }
    private sealed class FakeConnection:IRemoteAtomicEditConnection
    {
        public Dictionary<string,FakeFile> Files=new(){["/site/.env"]=new(Bytes("PASSWORD=old\n"))};
        public List<string> Calls=[];public int Replaces;public bool Ambiguous;public bool FailRename;
        public Task<IReadOnlyList<RemoteEditorEntry>> ListAsync(string directory,CancellationToken ct)=>
            Task.FromResult<IReadOnlyList<RemoteEditorEntry>>(directory=="/"
                ?(Ambiguous?[new("site",RemoteEditorEntryKind.Directory),new("site",RemoteEditorEntryKind.File)]:[new("site",RemoteEditorEntryKind.Directory)])
                :Files.Keys.Where(k=>MappingFolderPaths.RemoteParent(k)==directory).Select(k=>new RemoteEditorEntry(k[(k.LastIndexOf('/')+1)..],RemoteEditorEntryKind.File)).ToArray());
        public Task<RemoteEditorMetadata> StatAsync(string file,CancellationToken ct)
        {var f=Files[file];return Task.FromResult(new RemoteEditorMetadata(f.Bytes.Length,100,100,f.Mode,DateTime.UnixEpoch,true));}
        public Task<RemoteFilePreview> ReadAsync(string file,CancellationToken ct)=>
            Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Content,Files[file].Bytes.ToArray()));
        public Task CreateEmptyExclusiveAsync(string file,CancellationToken ct){Files.Add(file,new([],420));return Task.CompletedTask;}
        public Task SetModeAsync(string file,int mode,CancellationToken ct){Files[file].Mode=mode;if(mode==384)Calls.Add("private");return Task.CompletedTask;}
        public Task WriteExistingAsync(string file,byte[] bytes,CancellationToken ct){Assert.Equal(384,Files[file].Mode);Calls.Add("write");Files[file].Bytes=bytes.ToArray();return Task.CompletedTask;}
        public Task AtomicReplaceAsync(string stage,string target,CancellationToken ct)
        {if(FailRename)throw new NotSupportedException();Files[target]=Files[stage];Files.Remove(stage);Replaces++;return Task.CompletedTask;}
        public Task DeleteStageAsync(string stage,CancellationToken ct){Assert.StartsWith("/site/.raaya-edit-",stage);Files.Remove(stage);return Task.CompletedTask;}
    }
}
