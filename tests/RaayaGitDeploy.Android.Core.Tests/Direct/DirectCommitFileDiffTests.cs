using System.Net;
using System.Text;
using System.Text.Json;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectCommitFileDiffTests
{
    private static readonly string Sha=new('a',40);
    private static readonly CancellationToken Ct=CancellationToken.None;
    private static object File(string path,string? patch,int additions=1,int deletions=1,string status="modified",string? previous=null)=>new
    { filename=path, status, previous_filename=previous, additions, deletions, patch };
    private static string Page(params object[] files)=>JsonSerializer.Serialize(new{sha=Sha,files});
    private static string BasicPatch="@@ -10,3 +10,3 @@ user()\n one\n-old\n+new\n two";

    [Fact]
    public async Task Exact_pinned_file_is_fetched_and_has_unified_diff_line_numbers()
    {
        var handler=new Handler(new Reply(Page(File("src/file.cs",BasicPatch),File("src/File.cs",null))));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("https://github.com/tak30pay/api.git",Sha,"src/file.cs",Ct);
        Assert.Equal(DirectGitHubFileDiffStatus.Available,result.Status);
        Assert.True(result.IsPatchComplete);
        Assert.False(result.IsDisplayTruncated);
        Assert.Equal(Sha,result.CommitSha);
        Assert.Equal("src/file.cs",result.Path);
        Assert.Null(result.File!.Patch);
        Assert.Collection(result.Lines,
            line=>Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Hunk,null,null,"@@ -10,3 +10,3 @@ user()"),line),
            line=>Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Context,10,10," one"),line),
            line=>Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Deleted,11,null,"-old"),line),
            line=>Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Added,null,11,"+new"),line),
            line=>Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Context,12,12," two"),line));
        Assert.Equal("/repos/tak30pay/api/commits/"+Sha+"?per_page=100&page=1",Assert.Single(handler.Requests).PathAndQuery);
    }

    [Fact]
    public async Task Pagination_uses_fixed_GitHub_origin_and_exact_current_renamed_path()
    {
        var handler=new Handler(
            new Reply(Page(File("old.txt",null)), "<https://other.invalid/token-trap>; rel=\"next\""),
            new Reply(Page(File("new.txt",BasicPatch,status:"renamed",previous:"old.txt"))));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("tak30pay/api",Sha,"new.txt",Ct);
        Assert.Equal(DirectGitHubFileDiffStatus.Available,result.Status);
        Assert.Equal("old.txt",result.File!.PreviousPath);
        Assert.Equal(2,handler.Requests.Count);
        Assert.All(handler.Requests,uri=>Assert.Equal("api.github.com",uri.Host));
        Assert.Contains("page=2",handler.Requests[1].Query);
    }

    [Fact]
    public async Task A_missing_exact_file_is_not_confused_with_a_missing_patch()
    {
        var handler=new Handler(new Reply(Page(File("Case.txt",null))));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("owner/repo",Sha,"case.txt",Ct);
        Assert.Equal(DirectGitHubFileDiffStatus.FileNotFound,result.Status);
        Assert.Null(result.File);
        Assert.Empty(result.Lines);
    }

    [Fact]
    public async Task Missing_patch_for_binary_or_rename_is_not_reconstructed()
    {
        var handler=new Handler(new Reply(Page(File("image.png",null,0,0))));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("owner/repo",Sha,"image.png",Ct);
        Assert.Equal(DirectGitHubFileDiffStatus.PatchUnavailable,result.Status);
        Assert.False(result.IsPatchComplete);
        Assert.Empty(result.Lines);
        Assert.NotNull(result.File);
    }

    [Fact]
    public async Task Incomplete_search_at_GitHub_cap_is_not_reported_as_file_absent()
    {
        var responses=Enumerable.Range(0,30).Select(page=>new Reply(Page(
            Enumerable.Range(0,100).Select(i=>File($"repo-{page*100+i}",null)).ToArray()))).ToArray();
        var handler=new Handler(responses);
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("owner/repo",Sha,"later.txt",Ct);
        Assert.Equal(DirectGitHubFileDiffStatus.SearchIncomplete,result.Status);
        Assert.Null(result.File);
        Assert.Equal(30,handler.Requests.Count);
    }

    [Fact]
    public async Task Oversize_page_is_not_read_and_reports_search_incomplete()
    {
        var handler=new Handler(new Reply("{}",ContentLength:32L*1024*1024));
        using var http=new HttpClient(handler);
        var result=await new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("owner/repo",Sha,"a.txt",Ct);
        Assert.Equal(DirectGitHubFileDiffStatus.SearchIncomplete,result.Status);
        Assert.Empty(result.Lines);
    }

    [Fact]
    public async Task Different_response_sha_is_rejected()
    {
        var handler=new Handler(new Reply(Page(File("a.txt",BasicPatch)).Replace(Sha,new string('b',40))));
        using var http=new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync("owner/repo",Sha,"a.txt",Ct));
    }

    [Fact]
    public async Task Metadata_lookup_does_not_return_or_retain_file_patch()
    {
        var handler=new Handler(new Reply(Page(File("a.txt",BasicPatch))));
        using var http=new HttpClient(handler);
        var metadata=await new DirectGitHubClient(http,new Tokens()).GetCommitFilesAsync("owner/repo",Sha,Ct);
        Assert.Null(Assert.Single(metadata.Files).Patch);
    }

    [Theory]
    [InlineData("owner/repo","main","src/a.txt")]
    [InlineData("https://other.invalid/a/b","aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","a.txt")]
    [InlineData("owner/repo","aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","../a.txt")]
    [InlineData("owner/repo","aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","src//a.txt")]
    [InlineData("owner/repo","aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","/a.txt")]
    public async Task Invalid_git_identity_is_rejected_before_HTTP(string repo,string sha,string path)
    {
        var handler=new Handler();
        using var http=new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(()=>new DirectGitHubClient(http,new Tokens()).GetCommitFileDiffAsync(repo,sha,path,Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Hunk_offsets_zero_counts_and_no_newline_markers_preserve_exact_numbers()
    {
        var patch="@@ -0,0 +1,2 @@\n+a\n+\n\\ No newline at end of file\n@@ -12 +14,0 @@\n-b\n\\ No newline at end of file";
        var file=new DirectGitHubFile("file.txt","modified",null,2,1,patch);
        var result=DirectDiffPresentation.Describe(Sha,file,patch);
        Assert.Equal(DirectGitHubFileDiffStatus.Available,result.Status);
        Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Added,null,1,"+a"),result.Lines[1]);
        Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Added,null,2,"+"),result.Lines[2]);
        Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Metadata,null,null,"\\ No newline at end of file"),result.Lines[3]);
        Assert.Equal(new DirectDiffLine(DirectDiffLineKind.Deleted,12,null,"-b"),result.Lines[5]);
        Assert.Null(result.File!.Patch);
        Assert.True(result.IsPatchComplete);
    }

    [Theory]
    [InlineData("@@ -1,2 +1,2 @@\n-one\n+two",1,1)]
    [InlineData("@@ -1 +1 @@\n-one\n+two",2,1)]
    [InlineData("+no hunk",1,0)]
    [InlineData("@@ -2147483647,3 +1,1 @@\n-a",0,1)]
    public void Incomplete_or_malformed_patch_does_not_claim_completeness(string patch,int additions,int deletions)
    {
        var file=new DirectGitHubFile("a.txt","modified",null,additions,deletions,null);
        var result=DirectDiffPresentation.Describe(Sha,file,patch);
        Assert.Equal(DirectGitHubFileDiffStatus.PartialPatch,result.Status);
        Assert.False(result.IsPatchComplete);
        Assert.False(result.IsDisplayTruncated);
        Assert.NotEmpty(result.Lines);
    }

    [Fact]
    public void Large_complete_patch_is_display_truncated_without_inventing_content()
    {
        var count=DirectDiffPresentation.MaxDisplayedLines+100;
        var patch="@@ -0,0 +1,"+count+" @@\n"+string.Join("\n",Enumerable.Repeat("+exact",count));
        var result=DirectDiffPresentation.Describe(Sha,new("a.txt","added",null,count,0,null),patch);
        Assert.Equal(DirectGitHubFileDiffStatus.DisplayTruncated,result.Status);
        Assert.True(result.IsDisplayTruncated);
        Assert.True(result.IsPatchComplete);
        Assert.Equal(DirectDiffPresentation.MaxDisplayedLines,result.Lines.Count);
        Assert.All(result.Lines.Skip(1),line=>Assert.Equal("+exact",line.Text));
    }

    [Fact]
    public void Overlong_line_stops_display_without_fabricating_a_partial_line()
    {
        var patch="@@ -0,0 +1,2 @@\n+"+new string('x',DirectDiffPresentation.MaxLineCharacters)+"\n+later";
        var result=DirectDiffPresentation.Describe(Sha,new("a.txt","added",null,2,0,null),patch);
        Assert.Equal(DirectGitHubFileDiffStatus.DisplayTruncated,result.Status);
        Assert.True(result.IsPatchComplete);
        Assert.Single(result.Lines);
        Assert.Equal(DirectDiffLineKind.Hunk,result.Lines[0].Kind);
    }

    private sealed record Reply(string Body,string? Link=null,long? ContentLength=null);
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
            var (body,link,length)=_responses.Dequeue();
            var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")};
            if(link is not null)response.Headers.TryAddWithoutValidation("Link",link);
            if(length.HasValue)response.Content.Headers.ContentLength=length;
            return Task.FromResult(response);
        }
    }
    private sealed class Tokens:IAccessTokenStore
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult<string?>("synthetic-token");
        public Task SaveAccessTokenAsync(string value,CancellationToken ct)=>throw new NotSupportedException();
        public Task ClearAsync(CancellationToken ct)=>Task.CompletedTask;
    }
}
