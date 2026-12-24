using System.Net;
using System.Text;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectGitHubMultipleConnectionsTests
{
    [Fact]
    public async Task Legacy_connection_migrates_without_changing_project_or_token_and_same_login_has_separate_tokens()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"accounts.json");
        var ct=CancellationToken.None;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try{
            await File.WriteAllTextAsync(path,"""{"Id":42,"Login":"sam12r18"}""",ct);
            var stores=new Dictionary<long,MemoryStore>();
            MemoryStore Token(long id)=>stores.TryGetValue(id,out var s)?s:stores[id]=new();
            await Token(42).SaveAccessTokenAsync("personal-fixture",ct);
            var handler=new IdentityHandler();using var http=new HttpClient(handler);
            var manager=new DirectGitHubAccountManager(http,new DirectGitHubAccountStore(path),id=>Token(id));
            var legacy=Assert.Single(await manager.LoadAllAsync(ct));
            Assert.Equal(42,legacy.Id);Assert.Equal(42,legacy.ActualUserId);Assert.True(await manager.HasTokenAsync(legacy,ct));
            var tak=await manager.AddAsync("tak30pay","tak-token",ct);
            var ketab=await manager.AddAsync("ketabno","ketab-token",ct);
            Assert.Equal(42,tak.ActualUserId);Assert.Equal(tak.Login,ketab.Login);Assert.NotEqual(tak.Id,ketab.Id);Assert.NotEqual(42,tak.Id);
            var saved=await new DirectGitHubAccountStore(path).LoadAllAsync(ct);
            Assert.Equal(3,saved.Count);Assert.Equal(42,saved[0].Id);
            Assert.Equal("personal-fixture",await Token(42).GetAccessTokenAsync(ct));
            Assert.Equal("tak-token",await Token(tak.Id).GetAccessTokenAsync(ct));
            Assert.Equal("ketab-token",await Token(ketab.Id).GetAccessTokenAsync(ct));
            await manager.Client(tak).GetAuthenticatedUserAsync(ct);Assert.Equal("tak-token",handler.LastToken);
            await manager.Client(ketab).GetAuthenticatedUserAsync(ct);Assert.Equal("ketab-token",handler.LastToken);
            Assert.DoesNotContain("tak-token",await File.ReadAllTextAsync(path,ct));
            var project=DirectProject.Create("P","tak30pay/api","main","target","sam12r18").LinkGitHub(tak,"tak30pay/api","main");
            Assert.True(project.IsLinkedTo(tak));Assert.False(project.IsLinkedTo(ketab));
            await manager.DisconnectConnectionAsync(tak.Id,ct);
            Assert.False(await manager.HasTokenAsync(tak,ct));Assert.True(await manager.HasTokenAsync(ketab,ct));Assert.Equal(3,(await manager.LoadAllAsync(ct)).Count);
            var reconnected=await manager.ReplaceAsync(tak.Id,"Tak30","tak-new",ct);
            Assert.Equal(tak.Id,reconnected.Id);Assert.True(project.IsLinkedTo(reconnected));Assert.Equal("tak-new",await Token(tak.Id).GetAccessTokenAsync(ct));
            var other=await manager.AddAsync("Other","other-user",ct);
            Assert.Equal(99,other.ActualUserId);Assert.Equal(4,(await manager.LoadAllAsync(ct)).Count);
        } finally {Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }

    [Fact]
    public async Task Wrong_identity_and_bad_candidate_cannot_overwrite_existing_token_or_metadata()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"accounts.json");
        var ct=CancellationToken.None;
        var stores=new Dictionary<long,MemoryStore>();
        MemoryStore Token(long id)=>stores.TryGetValue(id,out var s)?s:stores[id]=new();
        try{
            using var http=new HttpClient(new IdentityHandler());
            var manager=new DirectGitHubAccountManager(http,new DirectGitHubAccountStore(path),id=>Token(id));
            var a=await manager.AddAsync("Tak30","tak-token",ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>manager.ReplaceAsync(a.Id,"Tak30","other-user",ct));
            await Assert.ThrowsAsync<DirectGitHubAuthenticationException>(()=>manager.ReplaceAsync(a.Id,"Tak30","bad-token",ct));
            Assert.Equal("tak-token",await Token(a.Id).GetAccessTokenAsync(ct));
            Assert.Equal(a,Assert.Single(await manager.LoadAllAsync(ct)));
        } finally {if(Directory.Exists(Path.GetDirectoryName(path)))Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }

    private sealed class MemoryStore:IAccessTokenStore
    {
        private string? _token;
        public Task<string?> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult(_token);
        public Task SaveAccessTokenAsync(string accessToken,CancellationToken ct){_token=accessToken;return Task.CompletedTask;}
        public Task ClearAsync(CancellationToken ct){_token=null;return Task.CompletedTask;}
    }
    private sealed class IdentityHandler:HttpMessageHandler
    {
        public string? LastToken;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            Assert.Equal("https://api.github.com/user",req.RequestUri!.AbsoluteUri);
            var token=req.Headers.Authorization?.Parameter;LastToken=token;
            var status= token=="bad-token"?HttpStatusCode.Unauthorized:HttpStatusCode.OK;
            var json=token=="other-user"?"""{"id":99,"login":"other"}""":"""{"id":42,"login":"sam12r18"}""";
            return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(json,Encoding.UTF8,"application/json")});
        }
    }
}
