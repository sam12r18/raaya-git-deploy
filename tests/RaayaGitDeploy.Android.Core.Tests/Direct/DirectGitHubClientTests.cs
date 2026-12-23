using System.Net;
using System.Text;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectGitHubClientTests
{
    private static readonly string Sha = new('a', 40);

    [Fact]
    public async Task Repositories_use_only_fixed_GitHub_origin_and_bearer()
    {
        var handler = new QueueHandler("""[{"full_name":"owner/repo","private":true,"default_branch":"main"}]""");
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        var result = await client.GetRepositoriesAsync(CancellationToken.None);
        Assert.Equal("owner/repo", Assert.Single(result).FullName);
        Assert.True(result[0].IsPrivate);
        Assert.Equal("https://api.github.com/user/repos?per_page=100&page=1&sort=updated", Assert.Single(handler.Urls));
        Assert.Equal("Bearer test-token", Assert.Single(handler.Auth));
        Assert.All(handler.Methods, method => Assert.Equal("GET", method));
    }

    [Fact]
    public async Task Branch_and_history_are_read_by_immutable_sha()
    {
        var handler = new QueueHandler(
            """[{"name":"feature/mobile","commit":{"sha":"REPLACE"}}]""".Replace("REPLACE", Sha),
            """[{"sha":"REPLACE","commit":{"message":"Fix mobile\nBody","author":{"name":"Alice","date":"2026-12-23T09:00:00Z"}}}]""".Replace("REPLACE", Sha));
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        var branch = Assert.Single(await client.GetBranchesAsync("owner/repo", CancellationToken.None));
        Assert.Equal("feature/mobile", branch.Name);
        var commit = Assert.Single(await client.GetCommitsAsync("owner/repo", branch.HeadSha, CancellationToken.None));
        Assert.Equal("Fix mobile", commit.Subject);
        Assert.Contains("sha=" + Sha, handler.Urls[1]);
    }

    [Fact]
    public async Task Commit_history_pages_use_pinned_sha_and_bounded_size()
    {
        var rows=System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0,30).Select(i=>new
        {
            sha=i==0?Sha:i.ToString("x40"),commit=new {message=$"row {i}",author=new {name="Fixture",date="2026-10-01T10:00:00Z"}}
        }));
        var second="""[{"sha":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","commit":{"message":"Older","author":{"name":"Fixture"}}}]""";
        var handler=new QueueHandler(rows,second);
        using var http=new HttpClient(handler);
        var client=new DirectGitHubClient(http,new TokenStore("test-token"));
        var first=await client.GetCommitPageAsync("owner/repo",Sha,1,CancellationToken.None);
        var next=await client.GetCommitPageAsync("owner/repo",Sha,2,CancellationToken.None);
        Assert.True(first.HasMore);Assert.Equal(30,first.Commits.Count);
        Assert.False(next.HasMore);Assert.Equal("Older",Assert.Single(next.Commits).Subject);
        Assert.Contains("sha="+Sha+"&per_page=30&page=2",handler.Urls[1]);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>client.GetCommitPageAsync("owner/repo",Sha,21,CancellationToken.None));
        Assert.Equal(2,handler.Urls.Count);
    }

    [Fact]
    public async Task Incoming_count_is_exact_beyond_first_page_and_divergence_is_unknown()
    {
        var head=new string('b',40);
        var handler=new QueueHandler(
            """{"status":"ahead","ahead_by":78,"merge_base_commit":{"sha":"REPLACE"}}""".Replace("REPLACE",Sha),
            """{"status":"diverged","ahead_by":7,"merge_base_commit":{"sha":"cccccccccccccccccccccccccccccccccccccccc"}}""");
        using var http=new HttpClient(handler);
        var client=new DirectGitHubClient(http,new TokenStore("test-token"));
        Assert.Equal(78,await client.GetAheadCountAsync("owner/repo",Sha,head,CancellationToken.None));
        Assert.Null(await client.GetAheadCountAsync("owner/repo",Sha,head,CancellationToken.None));
        Assert.Equal(0,await client.GetAheadCountAsync("owner/repo",Sha,Sha,CancellationToken.None));
        Assert.Equal(2,handler.Urls.Count);
    }

    [Fact]
    public async Task Pruned_comparison_leaves_ahead_unknown_without_clearing_token()
    {
        var handler=new QueueHandler { StatusCode=HttpStatusCode.NotFound };
        using var http=new HttpClient(handler);
        var tokens=new TokenStore("test-token");
        var client=new DirectGitHubClient(http,tokens);
        Assert.Null(await client.GetAheadCountAsync("owner/repo",Sha,new string('b',40),CancellationToken.None));
        Assert.Equal("test-token",await tokens.GetAccessTokenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Commit_files_preserve_rename_and_missing_patch()
    {
        var handler = new QueueHandler(
            """{"sha":"REPLACE","files":[{"filename":"new.txt","previous_filename":"old.txt","status":"renamed","additions":1,"deletions":0},{"filename":"image.png","status":"modified","additions":0,"deletions":0}]}""".Replace("REPLACE", Sha));
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        var result = await client.GetCommitFilesAsync("owner/repo", Sha, CancellationToken.None);
        Assert.True(result.IsComplete);
        Assert.Equal("old.txt", result.Files[0].PreviousPath);
        Assert.Equal("renamed", result.Files[0].Status);
        Assert.Null(result.Files[1].Patch);
        Assert.Contains("/commits/" + Sha, Assert.Single(handler.Urls));
    }

    [Theory]
    [InlineData("../repo")]
    [InlineData("owner/repo/extra")]
    [InlineData("https://other.invalid/repo")]
    public async Task Invalid_repository_never_sends_token(string repository)
    {
        var handler = new QueueHandler();
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetBranchesAsync(repository, CancellationToken.None));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Missing_token_and_mutable_ref_never_make_requests()
    {
        var handler = new QueueHandler();
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore(null));
        await Assert.ThrowsAsync<DirectGitHubAuthenticationException>(() => client.GetRepositoriesAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCommitsAsync("owner/repo", "main", CancellationToken.None));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Repository_pagination_retains_all_rows()
    {
        var firstPage = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0, 100)
            .Select(i => new { full_name = $"owner/repo{i}", @private = true, default_branch = "main" }));
        var handler = new QueueHandler(firstPage, """[{"full_name":"owner/last","private":false,"default_branch":"main"}]""");
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        var result = await client.GetRepositoriesAsync(CancellationToken.None);
        Assert.Equal(101, result.Count);
        Assert.Equal("owner/last", result[^1].FullName);
        Assert.Contains("page=2", handler.Urls[1]);
    }

    [Fact]
    public async Task Forbidden_preserves_token_for_remaining_repositories()
    {
        var handler = new QueueHandler { StatusCode = HttpStatusCode.Forbidden };
        using var http = new HttpClient(handler);
        var tokens = new TokenStore("test-token");
        var client = new DirectGitHubClient(http, tokens);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetRepositoriesAsync(CancellationToken.None));
        Assert.False(tokens.Cleared);
    }

    [Fact]
    public async Task Unauthorized_clears_only_the_injected_token_store()
    {
        var handler = new QueueHandler { StatusCode = HttpStatusCode.Unauthorized };
        using var http = new HttpClient(handler);
        var tokens = new TokenStore("test-token");
        var client = new DirectGitHubClient(http, tokens);
        await Assert.ThrowsAsync<DirectGitHubAuthenticationException>(() => client.GetRepositoriesAsync(CancellationToken.None));
        Assert.True(tokens.Cleared);
    }

    [Fact]
    public async Task Truncated_tree_is_never_used_for_deployment()
    {
        var handler = new QueueHandler(
            """{"sha":"REPLACE","tree":{"sha":"REPLACE"}}""".Replace("REPLACE", Sha),
            """{"sha":"REPLACE","truncated":true,"tree":[]}""".Replace("REPLACE", Sha));
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetTreeAsync("owner/repo", Sha, CancellationToken.None));
        Assert.Contains("/git/trees/", handler.Urls[1]);
    }

    [Fact]
    public async Task Blob_is_verified_against_git_object_id_and_size()
    {
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData("blob 4\0data"u8)).ToLowerInvariant();
        var handler = new QueueHandler(
            """{"sha":"REPLACE","encoding":"base64","size":4,"content":"ZGF0YQ=="}""".Replace("REPLACE", sha),
            """{"sha":"REPLACE","encoding":"base64","size":4,"content":"ZXZpbA=="}""".Replace("REPLACE", sha));
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        Assert.Equal("data"u8.ToArray(), await client.ReadBlobAsync("owner/repo", sha, 4, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReadBlobAsync("owner/repo", sha, 4, CancellationToken.None));
    }

    [Fact]
    public async Task Redirect_is_not_followed_by_client()
    {
        var handler = new QueueHandler { StatusCode = HttpStatusCode.Redirect };
        using var http = new HttpClient(handler);
        var client = new DirectGitHubClient(http, new TokenStore("test-token"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetRepositoriesAsync(CancellationToken.None));
        Assert.Single(handler.Urls);
    }

    private sealed class TokenStore(string? token) : IAccessTokenStore
    {
        public bool Cleared { get; private set; }
        public Task<string?> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult(token);
        public Task SaveAccessTokenAsync(string value, CancellationToken ct) => Task.CompletedTask;
        public Task ClearAsync(CancellationToken ct) { Cleared = true; return Task.CompletedTask; }
    }

    private sealed class QueueHandler(params string[] bodies) : HttpMessageHandler
    {
        private readonly Queue<string> _responses = new(bodies);
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public List<string> Urls { get; } = [];
        public List<string> Auth { get; } = [];
        public List<string> Methods { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            Auth.Add(request.Headers.Authorization!.ToString());
            Methods.Add(request.Method.Method);
            return Task.FromResult(new HttpResponseMessage(StatusCode) {
                Content = new StringContent(_responses.TryDequeue(out var body) ? body : "{}", Encoding.UTF8, "application/json"),
                Headers = { Location = new Uri("https://other.invalid/") }
            });
        }
    }
}
