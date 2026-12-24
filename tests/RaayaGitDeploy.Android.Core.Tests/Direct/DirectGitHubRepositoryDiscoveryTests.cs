using System.Net;
using System.Text;
using System.Text.Json;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectGitHubRepositoryDiscoveryTests
{
    private static readonly CancellationToken Ct=CancellationToken.None;
    private static string Repo(string fullName)=>JsonSerializer.Serialize(new {full_name=fullName,@private=true,default_branch="main"});
    private static string Repos(params string[] names)=>"["+string.Join(",",names.Select(Repo))+"]";

    [Fact]
    public async Task Catalog_requests_all_authenticated_affiliations_and_follows_local_page_numbers()
    {
        var handler=new Handler(
            (HttpStatusCode.OK,Repos("sam12r18/own"),"<https://other.invalid/token-trap>; rel=\"next\""),
            (HttpStatusCode.OK,Repos("tak30pay/api","Ketabno/admin"),null));
        using var http=new HttpClient(handler);
        var client=new DirectGitHubClient(http,new Tokens());
        var result=await client.GetRepositoryCatalogAsync(Ct);
        Assert.True(result.IsComplete);
        Assert.Equal(3,result.Repositories.Count);
        Assert.Equal("tak30pay/api",Assert.Single(result.Filter("TAK30")).FullName);
        Assert.Equal("Ketabno/admin",Assert.Single(result.Filter("https://github.com/ketabno/admin.git")).FullName);
        Assert.Equal("Ketabno/admin",Assert.Single(result.Filter("ADMIN")).FullName);
        Assert.Empty(result.Filter("unrelated"));
        Assert.All(handler.Requests,uri=>{
            Assert.Equal("https",uri.Scheme);
            Assert.Equal("api.github.com",uri.Host);
            Assert.Equal("/user/repos",uri.AbsolutePath);
            Assert.Contains("visibility=all",uri.Query);
            Assert.Contains("affiliation=owner,collaborator,organization_member",Uri.UnescapeDataString(uri.Query));
        });
        Assert.Contains("page=2",handler.Requests[1].Query);
        Assert.Equal(2,handler.Requests.Count);
    }

    [Fact]
    public async Task Cap_reports_incomplete_without_losing_visible_repositories()
    {
        var responses=Enumerable.Range(0,20).Select(page=>(HttpStatusCode.OK,
            Repos(Enumerable.Range(0,100).Select(i=>$"owner/repo-{page*100+i}").ToArray()),(string?)null)).ToArray();
        var handler=new Handler(responses);
        using var http=new HttpClient(handler);
        var catalog=await new DirectGitHubClient(http,new Tokens()).GetRepositoryCatalogAsync(Ct);
        Assert.False(catalog.IsComplete);
        Assert.Equal(2000,catalog.Repositories.Count);
        Assert.Equal(20,handler.Requests.Count);
    }

    [Fact]
    public async Task Duplicate_rows_are_deduplicated_and_mark_catalog_incomplete()
    {
        var handler=new Handler(
            (HttpStatusCode.OK,Repos("tak30pay/api"),"<https://api.github.com/user/repos?page=2>; rel=\"next\""),
            (HttpStatusCode.OK,Repos("TAK30PAY/API","ketabno/admin"),"<https://api.github.com/user/repos?page=1>; rel=\"prev\""));
        using var http=new HttpClient(handler);
        var catalog=await new DirectGitHubClient(http,new Tokens()).GetRepositoryCatalogAsync(Ct);
        Assert.False(catalog.IsComplete);
        Assert.Equal(2,catalog.Repositories.Count);
        Assert.Single(catalog.Filter("tak30pay"));
    }

    [Fact]
    public async Task Explicit_lookup_can_find_an_authorized_repository_outside_the_catalog()
    {
        var handler=new Handler((HttpStatusCode.OK,Repo("tak30pay/api"),null));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).TryGetRepositoryAsync("https://github.com/TAK30PAY/API.git/",Ct);
        Assert.Equal("tak30pay/api",result?.FullName);
        Assert.Equal("https://api.github.com/repos/TAK30PAY/API",Assert.Single(handler.Requests).AbsoluteUri);
    }

    [Fact]
    public async Task Explicit_lookup_does_not_confuse_unavailable_and_unauthorized()
    {
        var handler=new Handler((HttpStatusCode.NotFound,"{}",null),(HttpStatusCode.Forbidden,"{}",null),(HttpStatusCode.Unauthorized,"{}",null));
        using var http=new HttpClient(handler);
        var tokens=new Tokens();
        var client=new DirectGitHubClient(http,tokens);
        Assert.Null(await client.TryGetRepositoryAsync("tak30pay/api",Ct));
        Assert.False(tokens.Cleared);
        var forbidden=await Assert.ThrowsAsync<HttpRequestException>(()=>client.TryGetRepositoryAsync("tak30pay/api",Ct));
        Assert.Equal(HttpStatusCode.Forbidden,forbidden.StatusCode);
        Assert.False(tokens.Cleared);
        await Assert.ThrowsAsync<DirectGitHubAuthenticationException>(()=>client.TryGetRepositoryAsync("tak30pay/api",Ct));
        Assert.True(tokens.Cleared);
    }

    [Theory]
    [InlineData("ta")]
    [InlineData("https://other.invalid/tak30pay/api")]
    [InlineData("github.com/tak30pay/api?token=bad")]
    [InlineData("owner/..")]
    public async Task Lookup_accepts_only_exact_GitHub_identity(string input)
    {
        var handler=new Handler();
        using var http=new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(()=>new DirectGitHubClient(http,new Tokens()).TryGetRepositoryAsync(input,Ct));
        Assert.Empty(handler.Requests);
    }

    private sealed class Tokens:IAccessTokenStore
    {
        public bool Cleared {get;private set;}
        public Task<string?> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult<string?>(Cleared?null:"synthetic-token");
        public Task SaveAccessTokenAsync(string value,CancellationToken ct)=>throw new NotSupportedException();
        public Task ClearAsync(CancellationToken ct){Cleared=true;return Task.CompletedTask;}
    }
    private sealed class Handler(params (HttpStatusCode Status,string Body,string? Link)[] responses):HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status,string Body,string? Link)> _responses=new(responses);
        public List<Uri> Requests {get;}=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal("Bearer synthetic-token",request.Headers.Authorization?.ToString());
            Assert.Equal(HttpMethod.Get,request.Method);
            Requests.Add(request.RequestUri!);
            var (status,body,link)=_responses.Dequeue();
            var response=new HttpResponseMessage(status){Content=new StringContent(body,Encoding.UTF8,"application/json")};
            if(link is not null)response.Headers.TryAddWithoutValidation("Link",link);
            return Task.FromResult(response);
        }
    }
}
