using System.Net;
using System.Text;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectGitHubAccountTests
{
    [Theory]
    [InlineData("owner/repo","owner/repo")]
    [InlineData("owner/repo.git","owner/repo")]
    [InlineData("https://github.com/owner/repo.git","owner/repo")]
    [InlineData("https://github.com/owner/repo/","owner/repo")]
    [InlineData("github.com/owner/repo.git","owner/repo")]
    [InlineData("http://github.com/owner/repo","owner/repo")]
    [InlineData("git@github.com:owner/repo.git","owner/repo")]
    public void Normalizes_only_GitHub_repository_identifiers(string value,string expected)
        => Assert.Equal(expected,DirectGitHubRepositoryIdentity.Normalize(value));
    [Theory]
    [InlineData("https://evil.example/owner/repo")]
    [InlineData("https://github.com@evil.example/owner/repo")]
    [InlineData("https://github.com/owner/repo?secret=ignored")]
    [InlineData("owner/../repo")]
    [InlineData("https://github.com/owner/repo/issues")]
    [InlineData("github.com.evil.example/owner/repo")]
    [InlineData("git@evil.example:owner/repo.git")]
    [InlineData("http://github.com:8080/owner/repo")]
    public void Rejects_unsafe_repository_input(string value)
        => Assert.Throws<ArgumentException>(()=>DirectGitHubRepositoryIdentity.Normalize(value));

    [Fact]
    public async Task Verified_user_before_token_save_and_single_account_guard()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"account.json");
        var stores=new Dictionary<long,MemoryStore>();
        MemoryStore Store(long id)=>stores.TryGetValue(id,out var s)?s:stores[id]=new();
        try{
            var handler=new Handler();
            using var http=new HttpClient(handler);
            var manager=new DirectGitHubAccountManager(http,new DirectGitHubAccountStore(path),id=>Store(id));
            handler.Body="""{"id":42,"login":"owner"}""";
            var account=await manager.ConnectAsync("valid-token",CancellationToken.None);
            Assert.Equal(42,account.Id);
            Assert.Equal("owner",account.Login);
            Assert.Equal("valid-token",await Store(42).GetAccessTokenAsync(CancellationToken.None));
            Assert.DoesNotContain("valid-token",await File.ReadAllTextAsync(path,CancellationToken.None));
            Assert.Equal("https://api.github.com/user",handler.LastUrl);
            handler.Status=HttpStatusCode.Unauthorized;
            await Assert.ThrowsAsync<DirectGitHubAuthenticationException>(()=>manager.ConnectAsync("bad-token",CancellationToken.None));
            Assert.Equal("valid-token",await Store(42).GetAccessTokenAsync(CancellationToken.None));
            handler.Status=HttpStatusCode.OK;handler.Body="""{"id":99,"login":"other"}""";
            await Assert.ThrowsAsync<InvalidOperationException>(()=>manager.ConnectAsync("other-token",CancellationToken.None));
            Assert.False(stores.ContainsKey(99));
            var p=DirectProject.Create("P","owner/repo","main","target","owner");
            Assert.False(p.IsLinkedTo(account));
            var linked=p.LinkGitHub(account,"owner/repo","main");
            Assert.True(linked.IsLinkedTo(account));
            var updated=await manager.LoadAsync(CancellationToken.None);
            Assert.Equal(account,updated);
            await manager.DisconnectAsync(CancellationToken.None);
            Assert.Null(await Store(42).GetAccessTokenAsync(CancellationToken.None));
            Assert.Null(await manager.LoadAsync(CancellationToken.None));
        } finally { if(Directory.Exists(Path.GetDirectoryName(path)))Directory.Delete(Path.GetDirectoryName(path)!,true); }
    }

    [Fact]
    public void Explicit_link_change_resets_commit_evidence_but_retains_host()
    {
        var account=new DirectGitHubAccount(42,"owner");
        var p=DirectProject.Create("P","owner/repo","main","target","owner").WithFetched(new string('a',40)).WithPulled();
        var linked=p.LinkGitHub(account,"https://github.com/owner/repo.git","main");
        Assert.Null(linked.PulledHead);Assert.Equal("target",linked.ProfileId);
        linked=linked.WithFetched(new string('b',40)).WithPulled();
        Assert.Equal(linked.PulledHead,linked.LinkGitHub(new DirectGitHubAccount(42,"renamed"),"owner/repo","main").PulledHead);
        Assert.Null(linked.LinkGitHub(new DirectGitHubAccount(99,"other"),"owner/repo","main").PulledHead);
        Assert.False(linked.IsLinkedTo(new DirectGitHubAccount(99,"other")));
    }
    [Fact]
    public async Task Repository_lookup_uses_canonical_name_and_rejects_mismatched_response()
    {
        var handler=new Handler{Body="""{"full_name":"Owner/Repo","private":true,"default_branch":"main"}"""};
        using var http=new HttpClient(handler);
        var tokens=new MemoryStore();await tokens.SaveAccessTokenAsync("fixture",CancellationToken.None);
        var client=new DirectGitHubClient(http,tokens);
        Assert.Equal("Owner/Repo",(await client.GetRepositoryAsync("https://github.com/owner/repo.git",CancellationToken.None)).FullName);
        Assert.Equal("https://api.github.com/repos/owner/repo",handler.LastUrl);
        handler.Body="""{"full_name":"other/repo","private":true,"default_branch":"main"}""";
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.GetRepositoryAsync("owner/repo",CancellationToken.None));
    }

    [Fact]
    public async Task Older_projects_remain_readable_and_linked_account_ID_roundtrips()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"projects.json");
        var ct=CancellationToken.None;
        try{
            var legacy=DirectProject.Create("P","owner/repo","main","target","owner");
            var store=new DirectProjectWorkspace(path);await store.SaveAsync(legacy,ct);
            var prior=Assert.Single(await store.LoadAsync(ct));Assert.Null(prior.GitHubAccountId);
            var linked=prior.LinkGitHub(new DirectGitHubAccount(42,"owner"),"owner/repo","main");
            await store.SaveAsync(linked,ct);
            Assert.Equal(42,Assert.Single(await new DirectProjectWorkspace(path).LoadAsync(ct)).GitHubAccountId);
        }finally{if(Directory.Exists(Path.GetDirectoryName(path)))Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }

    private sealed class MemoryStore:IAccessTokenStore
    {
        private string? _token;
        public Task<string?> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult(_token);
        public Task SaveAccessTokenAsync(string token,CancellationToken ct){_token=token;return Task.CompletedTask;}
        public Task ClearAsync(CancellationToken ct){_token=null;return Task.CompletedTask;}
    }
    private sealed class Handler:HttpMessageHandler
    {
        public string Body="{}";public HttpStatusCode Status=HttpStatusCode.OK;public string? LastUrl;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            LastUrl=req.RequestUri!.AbsoluteUri;
            Assert.Equal(HttpMethod.Get,req.Method);
            Assert.NotNull(req.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(Status){Content=new StringContent(Body,Encoding.UTF8,"application/json")});
        }
    }
}
