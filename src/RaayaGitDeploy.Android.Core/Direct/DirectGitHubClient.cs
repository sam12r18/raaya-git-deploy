using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectGitHubRepository(string FullName, bool IsPrivate, string DefaultBranch);

/// <summary>Repositories GitHub returned for this credential, not an unrestricted public search.</summary>
public sealed record DirectGitHubRepositoryCatalog(IReadOnlyList<DirectGitHubRepository> Repositories, bool IsComplete)
{
    public IReadOnlyList<DirectGitHubRepository> Filter(string? query)
    {
        var term=(query??"").Trim();
        if(term.Length==0)return Repositories;
        // Exact pasted identifiers and URLs use the same safe normalization as explicit lookup.
        // Partial names are local text filters only; they never become an API path or broad search.
        try{term=DirectGitHubRepositoryIdentity.Normalize(term);}catch(ArgumentException){}
        return Repositories.Where(repo=>repo.FullName.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}

public sealed record DirectGitHubBranch(string Name, string HeadSha);

public enum DirectGitHubAccessStage { Repository, BranchCatalog, Branch }
public enum DirectGitHubAccessStatus
{
    Success, NotFoundOrInaccessible, Forbidden, RateLimited, AuthenticationRequired,
    NoBranches, BranchNotFoundOrInaccessible, NetworkError, InvalidResponse, UnexpectedHttpStatus
}

/// <summary>Safe read-only diagnostic; no response body, exception message, token or URL is retained.</summary>
public sealed record DirectGitHubAccessDiagnostic(DirectGitHubAccessStage Stage,DirectGitHubAccessStatus Status,
    DirectGitHubRepository? Repository=null,DirectGitHubBranch? Branch=null,HttpStatusCode? HttpStatus=null);

public sealed record DirectGitHubCommit(string Sha, string Subject, string Author, DateTimeOffset? AuthoredAt);
public sealed record DirectGitHubFile(string Path, string Status, string? PreviousPath, int Additions, int Deletions, string? Patch, string? BlobSha = null);
public sealed record DirectGitHubCommitFiles(string CommitSha, IReadOnlyList<DirectGitHubFile> Files, bool IsComplete);

/// <summary>Read-only, direct HTTPS GitHub metadata access; no credentials or requests to deployment hosts.</summary>
public sealed class DirectGitHubClient(HttpClient http, IAccessTokenStore tokens) : IDirectCommitSource
{
    private static readonly Uri Origin = new("https://api.github.com/");
    private const int PageSize = 100;
    private const int MaxListPages = 20;
    private const int MaxCommitFilePages = 30;
    private const int MaxDiffPageBytes = 16*1024*1024;

    public async Task<DirectGitHubAccount> GetAuthenticatedUserAsync(CancellationToken ct)
    {
        using var document=await GetAsync("user",ct).ConfigureAwait(false);
        return new DirectGitHubAccount(document.RootElement.GetProperty("id").GetInt64(),RequiredString(document.RootElement,"login")).Validate();
    }

    public async Task<DirectGitHubRepository> GetRepositoryAsync(string repository,CancellationToken ct)
    {
        var canonical=DirectGitHubRepositoryIdentity.Normalize(repository);
        using var document=await GetAsync(RepoPath(canonical),ct).ConfigureAwait(false);
        return ParseRepository(document.RootElement,canonical);
    }

    public Task<IReadOnlyList<DirectGitHubRepository>> GetRepositoriesAsync(CancellationToken ct) =>
        ReadPagesAsync("user/repos", "&sort=updated", item => new DirectGitHubRepository(
            RequiredString(item, "full_name"), item.GetProperty("private").GetBoolean(), RequiredString(item, "default_branch")), ct);

    /// <summary>
    /// Enumerate the repositories visible to this token, including organization membership and
    /// collaborator access. A bounded/unstable catalog is returned explicitly as incomplete,
    /// so callers can still select visible entries or look up an exact missing repository.
    /// </summary>
    public async Task<DirectGitHubRepositoryCatalog> GetRepositoryCatalogAsync(CancellationToken ct)
    {
        var rows=new List<DirectGitHubRepository>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicate=false;
        for(var page=1;page<=MaxListPages;page++)
        {
            bool? hasNext=null;
            // A stable alphabetical order reduces page movement when a repository is updated.
            using var document=await GetAsync($"user/repos?per_page={PageSize}&page={page}&sort=full_name&direction=asc&visibility=all&affiliation=owner,collaborator,organization_member",
                ct,response=>{
                    if(response.Headers.TryGetValues("Link",out var values))
                        hasNext=values.Any(value=>Regex.IsMatch(value,@"(?:^|;)\s*rel\s*=\s*""?next(?:["";,\s]|$)",RegexOptions.IgnoreCase));
                }).ConfigureAwait(false);
            var result=document.RootElement;
            if(result.GetArrayLength()>PageSize)
                throw new InvalidOperationException("GitHub returned an inconsistent repository page.");
            foreach(var item in result.EnumerateArray())
            {
                var repository=new DirectGitHubRepository(RequiredString(item,"full_name"),item.GetProperty("private").GetBoolean(),RequiredString(item,"default_branch"));
                if(seen.Add(repository.FullName))rows.Add(repository);
                else duplicate=true;
            }
            // Never follow a server-supplied link URL. Only use its continuation signal and
            // synthesize the next page on the fixed GitHub HTTPS origin. When Link is absent,
            // a full page is treated conservatively as possibly having more results.
            if(!(hasNext??(result.GetArrayLength()==PageSize)))
                return new(rows.ToArray(),!duplicate);
        }
        return new(rows.ToArray(),false);
    }

    /// <summary>
    /// Verify an explicitly named GitHub repository even if it is absent from the catalog.
    /// Only 404 is "not found or not accessible"; 401, 403, rate limits and other failures
    /// must remain distinguishable. Public repositories may be readable even if not listed.
    /// </summary>
    public async Task<DirectGitHubRepository?> TryGetRepositoryAsync(string repository,CancellationToken ct)
    {
        try{return await GetRepositoryAsync(repository,ct).ConfigureAwait(false);}
        catch(HttpRequestException error) when(error.StatusCode==HttpStatusCode.NotFound){return null;}
    }

    /// <summary>
    /// Probe Metadata, Contents/list-branches and the exact selected (or default) branch.
    /// A GitHub 404 deliberately does not assert that a private repository or branch is absent.
    /// Public read success does not imply write access. All requests use this connection only.
    /// </summary>
    public async Task<DirectGitHubAccessDiagnostic> DiagnoseRepositoryAccessAsync(string repository,string? branch,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var canonical=DirectGitHubRepositoryIdentity.Normalize(repository);
        var selected=string.IsNullOrWhiteSpace(branch)?null:ValidateDiagnosticBranch(branch);
        var stage=DirectGitHubAccessStage.Repository;
        DirectGitHubRepository? metadata=null;
        HttpStatusCode? httpStatus=null;
        bool rateLimited=false;
        void Observe(HttpResponseMessage response)
        {
            httpStatus=response.StatusCode;
            rateLimited=response.StatusCode==HttpStatusCode.TooManyRequests||
                response.StatusCode==HttpStatusCode.Forbidden&&(
                    response.Headers.TryGetValues("X-RateLimit-Remaining",out var remaining)&&remaining.Any(value=>value.Trim()=="0")||
                    response.Headers.TryGetValues("Retry-After",out var retry)&&retry.Any(value=>!string.IsNullOrWhiteSpace(value)));
        }
        void Next(DirectGitHubAccessStage next){stage=next;httpStatus=null;rateLimited=false;}
        DirectGitHubAccessDiagnostic Result(DirectGitHubAccessStatus status,DirectGitHubBranch? verified=null)=>
            new(stage,status,metadata,verified,httpStatus);
        try
        {
            using(var document=await GetAsync(RepoPath(canonical),ct,Observe).ConfigureAwait(false))
                metadata=ParseRepository(document.RootElement,canonical);
            Next(DirectGitHubAccessStage.BranchCatalog);
            using(var list=await GetAsync(RepoPath(metadata.FullName)+"/branches?per_page=1",ct,Observe).ConfigureAwait(false))
            {
                var count=list.RootElement.GetArrayLength();
                if(count==0)return Result(DirectGitHubAccessStatus.NoBranches);
                if(count!=1)return Result(DirectGitHubAccessStatus.InvalidResponse);
                _=ParseDiagnosticBranch(list.RootElement[0]);
            }
            Next(DirectGitHubAccessStage.Branch);
            var expected=selected??ValidateDiagnosticBranch(metadata.DefaultBranch);
            using var exact=await GetAsync(RepoPath(metadata.FullName)+"/branches/"+Uri.EscapeDataString(expected),ct,Observe).ConfigureAwait(false);
            var actual=ParseDiagnosticBranch(exact.RootElement);
            return string.Equals(expected,actual.Name,StringComparison.Ordinal)
                ?Result(DirectGitHubAccessStatus.Success,actual):Result(DirectGitHubAccessStatus.InvalidResponse);
        }
        catch(DirectGitHubAuthenticationException){return Result(DirectGitHubAccessStatus.AuthenticationRequired);}
        catch(HttpRequestException error)
        {
            // HTTP status and limited structured headers are sufficient. Never surface server
            // bodies or exception messages (which could contain private request information).
            httpStatus=error.StatusCode??httpStatus;
            if(rateLimited||httpStatus==HttpStatusCode.TooManyRequests)return Result(DirectGitHubAccessStatus.RateLimited);
            if(httpStatus==HttpStatusCode.Unauthorized)return Result(DirectGitHubAccessStatus.AuthenticationRequired);
            if(httpStatus==HttpStatusCode.Forbidden)return Result(DirectGitHubAccessStatus.Forbidden);
            if(httpStatus==HttpStatusCode.NotFound)return Result(stage==DirectGitHubAccessStage.Branch
                ?DirectGitHubAccessStatus.BranchNotFoundOrInaccessible:DirectGitHubAccessStatus.NotFoundOrInaccessible);
            return Result(error.StatusCode is null?DirectGitHubAccessStatus.NetworkError:DirectGitHubAccessStatus.UnexpectedHttpStatus);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return Result(DirectGitHubAccessStatus.NetworkError);}
        catch(IOException){return Result(DirectGitHubAccessStatus.NetworkError);}
        catch(Exception error) when(error is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException or OverflowException)
        {return Result(DirectGitHubAccessStatus.InvalidResponse);}
    }

    private static DirectGitHubRepository ParseRepository(JsonElement root,string canonical)
    {
        var fullName=RequiredString(root,"full_name");
        if(!string.Equals(canonical,fullName,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub returned a different repository.");
        return new(fullName,root.GetProperty("private").GetBoolean(),RequiredString(root,"default_branch"));
    }

    private static DirectGitHubBranch ParseDiagnosticBranch(JsonElement item) =>
        new(ValidateDiagnosticBranch(RequiredString(item,"name")),RequireSha(RequiredString(item.GetProperty("commit"),"sha")));

    private static string ValidateDiagnosticBranch(string branch)
    {
        // Git ref names may contain slashes, % and #; encode a validated complete name as a
        // single URI path segment. Reject traversal/dot segments before constructing the URL.
        if(branch.Length is <1 or >256||branch=="@"||branch.StartsWith('-')||branch.EndsWith('.')||
            branch.Contains("..",StringComparison.Ordinal)||branch.Contains("@{",StringComparison.Ordinal)||
            branch.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||"~^:?*[\\".Contains(c))||
            branch.Split('/').Any(part=>part.Length==0||part.StartsWith('.')||part.EndsWith(".lock",StringComparison.Ordinal)))
            throw new ArgumentException("Expected a valid Git branch name.","branch");
        return branch;
    }

    public Task<IReadOnlyList<DirectGitHubBranch>> GetBranchesAsync(string repository, CancellationToken ct) =>
        ReadPagesAsync(RepoPath(repository) + "/branches", "", item => new DirectGitHubBranch(
            RequiredString(item, "name"), RequireSha(RequiredString(item.GetProperty("commit"), "sha"))), ct);

    public async Task<IReadOnlyList<DirectGitHubCommit>> GetCommitsAsync(string repository, string headSha, CancellationToken ct) =>
        (await GetCommitPageAsync(repository,headSha,1,ct).ConfigureAwait(false)).Commits;

    public async Task<DirectCommitHistoryPage> GetCommitPageAsync(string repository,string headSha,int page,CancellationToken ct)
    {
        if(page<1||page>DirectCommitHistory.MaxPages)throw new ArgumentOutOfRangeException(nameof(page));
        var sha=RequireSha(headSha);
        var path=RepoPath(repository)+"/commits?sha="+sha+"&per_page="+DirectCommitHistory.PageSize+(page==1?"":"&page="+page);
        using var document=await GetAsync(path,ct).ConfigureAwait(false);
        var commits = new List<DirectGitHubCommit>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var data = item.GetProperty("commit");
            var author = data.GetProperty("author");
            var message = RequiredString(data, "message");
            var date = OptionalString(author, "date");
            commits.Add(new DirectGitHubCommit(RequireSha(RequiredString(item, "sha")),
                message.Split('\n', 2)[0].TrimEnd('\r'), OptionalString(author, "name") ?? "",
                DateTimeOffset.TryParse(date, out var authoredAt) ? authoredAt : null));
        }
        if(commits.Count>DirectCommitHistory.PageSize||commits.Select(c=>c.Sha).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=commits.Count||
            (page==1&&(commits.Count==0||!string.Equals(commits[0].Sha,sha,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("GitHub returned an inconsistent pinned commit history page.");
        return new(page,commits,commits.Count==DirectCommitHistory.PageSize&&page<DirectCommitHistory.MaxPages);
    }

    public async Task<DirectGitHubCommitFiles> GetCommitFilesAsync(string repository, string commitSha, CancellationToken ct)
    {
        var path = RepoPath(repository) + "/commits/" + RequireSha(commitSha);
        var result = new List<DirectGitHubFile>();
        for (var page = 1; page <= MaxCommitFilePages; page++)
        {
            using var document = await GetAsync(path + $"?per_page={PageSize}&page={page}", ct).ConfigureAwait(false);
            var root = document.RootElement;
            if (!string.Equals(RequiredString(root, "sha"), commitSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("GitHub returned a different commit.");
            var files = root.GetProperty("files");
            foreach (var item in files.EnumerateArray())
            {
                // Metadata is cached by the activity as well as by DirectSessionCache. Never
                // copy patch text into this result; retrieve only the tapped file on demand.
                result.Add(ParseFileMetadata(item));
            }
            if (files.GetArrayLength() < PageSize)
                return new(commitSha, result, true);
        }
        // GitHub caps changed files at 3000. At the limit we cannot establish completeness.
        return new(commitSha, result, false);
    }

    /// <summary>Fetch the exact path in an immutable commit; no patch text is cached or persisted.</summary>
    public async Task<DirectGitHubFileDiff> GetCommitFileDiffAsync(string repository,string commitSha,string path,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var canonical=DirectGitHubRepositoryIdentity.Normalize(repository);
        var sha=RequireSha(commitSha);
        // Path is never used in a request URI. Preserve Git's case-sensitive spelling and
        // reject unsafe/ambiguous path segments rather than normalize to a different file.
        if(string.IsNullOrEmpty(path)||path.Length>4096||path.Any(char.IsControl)||
            path.Split('/').Any(part=>part is "" or "." or ".."))
            throw new ArgumentException("Expected an exact Git repository file path.",nameof(path));
        var requestPath=RepoPath(canonical)+"/commits/"+sha;
        DirectGitHubFileDiff Missing(DirectGitHubFileDiffStatus status)=>new(sha,path,null,status,[],false,false);
        try
        {
            for(var page=1;page<=MaxCommitFilePages;page++)
            {
                bool? hasNext=null;
                using var document=await GetAsync(requestPath+$"?per_page={PageSize}&page={page}",ct,response=>{
                    if(response.Headers.TryGetValues("Link",out var values))
                        hasNext=values.Any(value=>Regex.IsMatch(value,@"(?:^|;)\s*rel\s*=\s*""?next(?:["";,\s]|$)",RegexOptions.IgnoreCase));
                },MaxDiffPageBytes).ConfigureAwait(false);
                var root=document.RootElement;
                if(!string.Equals(RequiredString(root,"sha"),sha,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("GitHub returned a different commit.");
                var files=root.GetProperty("files");
                var length=files.GetArrayLength();
                if(length>PageSize)throw new InvalidOperationException("GitHub returned an inconsistent commit file page.");
                JsonElement? match=null;
                foreach(var item in files.EnumerateArray())
                {
                    if(!string.Equals(RequiredString(item,"filename"),path,StringComparison.Ordinal))continue;
                    if(match.HasValue)throw new InvalidOperationException("GitHub returned duplicate commit file paths.");
                    match=item;
                }
                if(match is JsonElement found)
                {
                    var file=ParseFileMetadata(found);
                    return DirectDiffPresentation.Describe(sha,file,OptionalString(found,"patch"));
                }
                // GitHub caps the file collection at 3000. A full final page cannot establish
                // absence beyond that cap, even when the API no longer supplies a next link.
                if(page==MaxCommitFilePages&&(length==PageSize||hasNext==true))break;
                if(!(hasNext??(length==PageSize)))return Missing(DirectGitHubFileDiffStatus.FileNotFound);
            }
        }
        catch(DirectGitHubResponseLimitException)
        {
            // A response too large to inspect is not evidence that the file or patch is absent.
            return Missing(DirectGitHubFileDiffStatus.SearchIncomplete);
        }
        return Missing(DirectGitHubFileDiffStatus.SearchIncomplete);
    }

    private static DirectGitHubFile ParseFileMetadata(JsonElement item)
    {
        var additions=item.GetProperty("additions").GetInt32();
        var deletions=item.GetProperty("deletions").GetInt32();
        if(additions<0||deletions<0)throw new InvalidOperationException("GitHub returned invalid file change counts.");
        return new(RequiredString(item,"filename"),RequiredString(item,"status"),OptionalString(item,"previous_filename"),
            additions,deletions,null,OptionalString(item,"sha"));
    }

    public async Task<int?> GetAheadCountAsync(string repository,string baseSha,string headSha,CancellationToken ct)
    {
        var before=RequireSha(baseSha);var after=RequireSha(headSha);
        if(string.Equals(before,after,StringComparison.OrdinalIgnoreCase))return 0;
        try
        {
            using var document=await GetAsync(RepoPath(repository)+"/compare/"+before+"..."+after+"?per_page=1",ct).ConfigureAwait(false);
            var root=document.RootElement;
            if(RequiredString(root,"status")!="ahead"||
               !string.Equals(RequiredString(root.GetProperty("merge_base_commit"),"sha"),before,StringComparison.OrdinalIgnoreCase))
                return null;
            if(!root.TryGetProperty("ahead_by",out var count)||!count.TryGetInt32(out var ahead)||ahead<1)return null;
            return ahead;
        }
        catch(HttpRequestException error) when(error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            // A rewritten/pruned branch can make the old commit unavailable to compare.
            // Fetch of the new branch can still succeed, but incoming count is unknown.
            return null;
        }
    }

    public async Task<bool> IsAncestorAsync(string repository, string baseSha, string headSha, CancellationToken ct)
    {
        if (RequireSha(baseSha).Equals(RequireSha(headSha), StringComparison.OrdinalIgnoreCase)) return true;
        using var document = await GetAsync(RepoPath(repository) + "/compare/" + baseSha + "..." + headSha + "?per_page=1", ct).ConfigureAwait(false);
        var root = document.RootElement;
        return RequiredString(root, "status") == "ahead"
            && string.Equals(RequiredString(root.GetProperty("merge_base_commit"), "sha"), baseSha, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<DirectGitEntry>> GetTreeAsync(string repository, string sha, CancellationToken ct)
    {
        var path = RepoPath(repository);
        using var commit = await GetAsync(path + "/git/commits/" + RequireSha(sha), ct).ConfigureAwait(false);
        if (!string.Equals(RequiredString(commit.RootElement, "sha"), sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub returned a different commit.");
        var treeSha = RequireSha(RequiredString(commit.RootElement.GetProperty("tree"), "sha"));
        using var tree = await GetAsync(path + "/git/trees/" + treeSha + "?recursive=1", ct).ConfigureAwait(false);
        if (!string.Equals(RequiredString(tree.RootElement, "sha"), treeSha, StringComparison.OrdinalIgnoreCase)
            || tree.RootElement.GetProperty("truncated").GetBoolean())
            throw new InvalidOperationException("Git tree is incomplete; deployment preview cannot be trusted.");
        return tree.RootElement.GetProperty("tree").EnumerateArray()
            .Where(item => RequiredString(item, "type") != "tree")
            .Select(item => new DirectGitEntry(RequiredString(item, "path"), RequiredString(item, "mode"),
                RequireSha(RequiredString(item, "sha")), item.TryGetProperty("size", out var value) && value.TryGetInt64(out var length) ? length : -1))
            .ToArray();
    }

    public async Task<byte[]> ReadBlobAsync(string repository, string sha, long size, CancellationToken ct)
    {
        if (size < 0 || size > DirectDeploymentService.MaxBlobBytes)
            throw new InvalidOperationException("Blob size exceeds the mobile staging limit.");
        using var document = await GetAsync(RepoPath(repository) + "/git/blobs/" + RequireSha(sha), ct).ConfigureAwait(false);
        var root = document.RootElement;
        if (RequiredString(root, "encoding") != "base64" ||
            !string.Equals(RequiredString(root, "sha"), sha, StringComparison.OrdinalIgnoreCase) ||
            root.GetProperty("size").GetInt64() != size)
            throw new InvalidOperationException("GitHub blob metadata is inconsistent.");
        var bytes = Convert.FromBase64String(RequiredString(root, "content"));
        if (bytes.LongLength != size || !DirectGitBlob.Verify(sha, bytes))
            throw new InvalidOperationException("Git blob content did not match the reviewed object.");
        // An LFS pointer is not the actual file. Never publish the pointer by accident.
        if (bytes.AsSpan().StartsWith("version https://git-lfs.github.com/spec/v1"u8))
            throw new InvalidOperationException("Git LFS content is not supported by this mobile transfer.");
        return bytes;
    }

    private async Task<IReadOnlyList<T>> ReadPagesAsync<T>(string path, string query, Func<JsonElement, T> convert, CancellationToken ct)
    {
        var result = new List<T>();
        for (var page = 1; page <= MaxListPages; page++)
        {
            using var document = await GetAsync(path + $"?per_page={PageSize}&page={page}" + query, ct).ConfigureAwait(false);
            var rows = document.RootElement;
            foreach (var item in rows.EnumerateArray()) result.Add(convert(item));
            if (rows.GetArrayLength() < PageSize) return result;
        }
        throw new InvalidOperationException("The GitHub list exceeded its safe pagination limit.");
    }

    private async Task<JsonDocument> GetAsync(string relative, CancellationToken ct, Action<HttpResponseMessage>? inspectHeaders = null, int? maxResponseBytes = null)
    {
        var token = await tokens.GetAccessTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl))
            throw new DirectGitHubAuthenticationException();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Origin, relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("RaayaGitDeploy-Android/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        inspectHeaders?.Invoke(response);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await tokens.ClearAsync(ct).ConfigureAwait(false);
            throw new DirectGitHubAuthenticationException();
        }
        // Do not mistake rate limiting or repository-level authorization for expired credentials.
        response.EnsureSuccessStatusCode();
        if(maxResponseBytes is int limit && response.Content.Headers.ContentLength>limit)
            throw new DirectGitHubResponseLimitException();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if(maxResponseBytes is not int max)
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        // Content-Length is optional and may describe compressed bytes. Bound the bytes read
        // even in its absence and never use a partially read JSON payload as file evidence.
        using var buffer=new MemoryStream();
        var chunk=new byte[64*1024];
        while(true)
        {
            var count=await stream.ReadAsync(chunk.AsMemory(0,(int)Math.Min(chunk.Length,max-buffer.Length+1)),ct).ConfigureAwait(false);
            if(count==0)break;
            if(buffer.Length+count>max)throw new DirectGitHubResponseLimitException();
            buffer.Write(chunk,0,count);
        }
        return JsonDocument.Parse(buffer.GetBuffer().AsMemory(0,(int)buffer.Length));
    }

    private sealed class DirectGitHubResponseLimitException:InvalidOperationException {}

    private static string RepoPath(string repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var parts = repository.Split('/');
        if (parts.Length != 2 || parts.Any(part => part is "." or ".." || !Regex.IsMatch(part, @"\A[A-Za-z0-9_.-]{1,100}\z")))
            throw new ArgumentException("Expected a GitHub owner/repository identifier.", nameof(repository));
        return "repos/" + Uri.EscapeDataString(parts[0]) + "/" + Uri.EscapeDataString(parts[1]);
    }

    private static string RequireSha(string sha)
    {
        if (sha is null || !Regex.IsMatch(sha, @"\A[a-fA-F0-9]{40}\z"))
            throw new ArgumentException("An exact 40-character Git SHA is required.", nameof(sha));
        return sha;
    }

    private static string RequiredString(JsonElement element, string property) =>
        element.GetProperty(property).GetString() ?? throw new InvalidOperationException("GitHub returned an incomplete response.");

    private static string? OptionalString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}

public sealed class DirectGitHubAuthenticationException : InvalidOperationException
{
    public DirectGitHubAuthenticationException() : base("GitHub authentication is required.") { }
}

