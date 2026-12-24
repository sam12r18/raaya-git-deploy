using System.Net;
using System.Text;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectGitHubAccessDiagnosticTests
{
    private static readonly CancellationToken Ct=CancellationToken.None;
    private const string Metadata="""{"full_name":"tak30pay/api","private":true,"default_branch":"main"}""";
    private const string Main="""{"name":"main","commit":{"sha":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}""";
    private const string BranchList="["+Main+"]";

    [Fact]
    public async Task Metadata_404_is_not_branch_failure_and_does_not_clear_token()
    {
        var handler=new Handler(new Reply(HttpStatusCode.NotFound,"{\"message\":\"sensitive-server-text\"}"));
        using var http=new HttpClient(handler);
        var tokens=new Tokens();
        var result=await new DirectGitHubClient(http,tokens).DiagnoseRepositoryAccessAsync("https://github.com/TAK30PAY/API.git","main",Ct);
        Assert.Equal(DirectGitHubAccessStage.Repository,result.Stage);
        Assert.Equal(DirectGitHubAccessStatus.NotFoundOrInaccessible,result.Status);
        Assert.Equal(HttpStatusCode.NotFound,result.HttpStatus);
        Assert.Null(result.Repository);
        Assert.Null(result.Branch);
        Assert.False(tokens.Cleared);
        Assert.DoesNotContain("sensitive-server-text",result.ToString());
        Assert.DoesNotContain("synthetic-token",result.ToString());
        Assert.Equal("/repos/TAK30PAY/API",Assert.Single(handler.Requests).AbsolutePath);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound,DirectGitHubAccessStatus.NotFoundOrInaccessible)]
    [InlineData(HttpStatusCode.Forbidden,DirectGitHubAccessStatus.Forbidden)]
    public async Task Metadata_success_then_branch_catalog_failure_distinguishes_contents_scope(HttpStatusCode httpStatus,DirectGitHubAccessStatus expected)
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(httpStatus,"{}"));
        using var http=new HttpClient(handler);
        var tokens=new Tokens();
        var result=await new DirectGitHubClient(http,tokens).DiagnoseRepositoryAccessAsync("tak30pay/api","main",Ct);
        Assert.Equal(DirectGitHubAccessStage.BranchCatalog,result.Stage);
        Assert.Equal(expected,result.Status);
        Assert.Equal(httpStatus,result.HttpStatus);
        Assert.Equal("tak30pay/api",result.Repository?.FullName);
        Assert.Null(result.Branch);
        Assert.False(tokens.Cleared);
        Assert.Equal("/repos/tak30pay/api/branches?per_page=1",handler.Requests[1].PathAndQuery);
    }

    [Fact]
    public async Task Empty_accessible_branch_catalog_is_no_branches()
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(HttpStatusCode.OK,"[]"));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("tak30pay/api",null,Ct);
        Assert.Equal(DirectGitHubAccessStage.BranchCatalog,result.Stage);
        Assert.Equal(DirectGitHubAccessStatus.NoBranches,result.Status);
        Assert.NotNull(result.Repository);
        Assert.Null(result.Branch);
        Assert.Equal(2,handler.Requests.Count);
    }

    [Fact]
    public async Task Exact_branch_404_after_readable_catalog_is_not_metadata_or_contents_failure()
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(HttpStatusCode.OK,BranchList),new Reply(HttpStatusCode.NotFound,"{}"));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("tak30pay/api","feature/missing",Ct);
        Assert.Equal(DirectGitHubAccessStage.Branch,result.Stage);
        Assert.Equal(DirectGitHubAccessStatus.BranchNotFoundOrInaccessible,result.Status);
        Assert.Equal(HttpStatusCode.NotFound,result.HttpStatus);
        Assert.Equal("/repos/tak30pay/api/branches/feature%2Fmissing",handler.Requests[2].AbsolutePath);
    }

    [Fact]
    public async Task Success_checks_exact_escaped_branch_and_returns_verified_metadata_and_sha()
    {
        const string branch="feature/IR%alpha#1";
        var exact=Main.Replace("\"main\"","\""+branch+"\"");
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(HttpStatusCode.OK,BranchList),new Reply(HttpStatusCode.OK,exact));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("git@github.com:tak30pay/api.git",branch,Ct);
        Assert.Equal(DirectGitHubAccessStage.Branch,result.Stage);
        Assert.Equal(DirectGitHubAccessStatus.Success,result.Status);
        Assert.Equal(HttpStatusCode.OK,result.HttpStatus);
        Assert.Equal("tak30pay/api",result.Repository?.FullName);
        Assert.Equal(branch,result.Branch?.Name);
        Assert.Equal(new string('a',40),result.Branch?.HeadSha);
        Assert.Equal("/repos/tak30pay/api/branches/feature%2FIR%25alpha%231",handler.Requests[2].AbsolutePath);
    }

    [Fact]
    public async Task Blank_branch_uses_verified_default_branch()
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(HttpStatusCode.OK,BranchList),new Reply(HttpStatusCode.OK,Main));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("tak30pay/api",null,Ct);
        Assert.Equal(DirectGitHubAccessStatus.Success,result.Status);
        Assert.Equal("main",result.Branch?.Name);
        Assert.Equal("/repos/tak30pay/api/branches/main",handler.Requests[2].AbsolutePath);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests,null,null)]
    [InlineData(HttpStatusCode.Forbidden,"X-RateLimit-Remaining","0")]
    [InlineData(HttpStatusCode.Forbidden,"Retry-After","30")]
    public async Task Rate_limit_is_not_a_permission_failure(HttpStatusCode status,string? header,string? value)
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(status,"{}",header,value));
        using var http=new HttpClient(handler);
        var tokens=new Tokens();
        var result=await new DirectGitHubClient(http,tokens).DiagnoseRepositoryAccessAsync("tak30pay/api","main",Ct);
        Assert.Equal(DirectGitHubAccessStatus.RateLimited,result.Status);
        Assert.Equal(DirectGitHubAccessStage.BranchCatalog,result.Stage);
        Assert.False(tokens.Cleared);
    }

    [Fact]
    public async Task Auth_failure_clears_only_the_injected_token()
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(HttpStatusCode.Unauthorized,"{}"));
        using var http=new HttpClient(handler);
        var tokens=new Tokens();
        var result=await new DirectGitHubClient(http,tokens).DiagnoseRepositoryAccessAsync("tak30pay/api","main",Ct);
        Assert.Equal(DirectGitHubAccessStatus.AuthenticationRequired,result.Status);
        Assert.Equal(DirectGitHubAccessStage.BranchCatalog,result.Stage);
        Assert.Equal(HttpStatusCode.Unauthorized,result.HttpStatus);
        Assert.True(tokens.Cleared);
    }

    [Fact]
    public async Task Missing_token_is_authentication_required_without_a_request()
    {
        var handler=new Handler();
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens(true)).DiagnoseRepositoryAccessAsync("tak30pay/api","main",Ct);
        Assert.Equal(DirectGitHubAccessStatus.AuthenticationRequired,result.Status);
        Assert.Null(result.HttpStatus);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Network_error_is_distinct_and_redacts_exception_text()
    {
        using var http=new HttpClient(new FailureHandler(new HttpRequestException("private diagnostic detail")));
        var result=await new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("tak30pay/api","main",Ct);
        Assert.Equal(DirectGitHubAccessStatus.NetworkError,result.Status);
        Assert.Null(result.HttpStatus);
        Assert.DoesNotContain("private diagnostic detail",result.ToString());
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated()
    {
        using var http=new HttpClient(new FailureHandler(new OperationCanceledException()));
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("tak30pay/api","main",cts.Token));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"name\":\"other\",\"commit\":{\"sha\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}}")]
    [InlineData("{\"name\":\"main\",\"commit\":{\"sha\":\"bad\"}}")]
    public async Task Unexpected_branch_response_is_never_success(string body)
    {
        var handler=new Handler(new Reply(HttpStatusCode.OK,Metadata),new Reply(HttpStatusCode.OK,BranchList),new Reply(HttpStatusCode.OK,body));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync("tak30pay/api","main",Ct);
        Assert.Equal(DirectGitHubAccessStatus.InvalidResponse,result.Status);
        Assert.Equal(DirectGitHubAccessStage.Branch,result.Stage);
        Assert.Null(result.Branch);
    }

    [Theory]
    [InlineData("https://other.invalid/tak30pay/api","main")]
    [InlineData("tak30pay/api","..")]
    [InlineData("tak30pay/api","feature/../secret")]
    [InlineData("tak30pay/api","feature?query")]
    [InlineData("tak30pay/api","feature/*")]
    public async Task Invalid_input_is_rejected_before_a_request(string repository,string branch)
    {
        var handler=new Handler();
        using var http=new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(()=>new DirectGitHubClient(http,new Tokens()).DiagnoseRepositoryAccessAsync(repository,branch,Ct));
        Assert.Empty(handler.Requests);
    }

    private sealed record Reply(HttpStatusCode Status,string Body,string? Header=null,string? HeaderValue=null);
    private sealed class Handler(params Reply[] responses):HttpMessageHandler
    {
        private readonly Queue<Reply> _responses=new(responses);
        public List<Uri> Requests {get;}=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.Equal("https",request.RequestUri!.Scheme);
            Assert.Equal("api.github.com",request.RequestUri.Host);
            Assert.Equal("Bearer synthetic-token",request.Headers.Authorization?.ToString());
            Requests.Add(request.RequestUri);
            var (status,body,header,value)=_responses.Dequeue();
            var response=new HttpResponseMessage(status){Content=new StringContent(body,Encoding.UTF8,"application/json")};
            if(header is not null)response.Headers.TryAddWithoutValidation(header,value);
            return Task.FromResult(response);
        }
    }
    private sealed class FailureHandler(Exception failure):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromException<HttpResponseMessage>(failure);
    }
    private sealed class Tokens(bool missing=false):IAccessTokenStore
    {
        public bool Cleared {get;private set;}
        public Task<string?> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult<string?>(Cleared||missing?null:"synthetic-token");
        public Task SaveAccessTokenAsync(string value,CancellationToken ct)=>throw new NotSupportedException();
        public Task ClearAsync(CancellationToken ct){Cleared=true;return Task.CompletedTask;}
    }
}
