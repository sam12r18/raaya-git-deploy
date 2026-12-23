using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectGitHubRepository(string FullName, bool IsPrivate, string DefaultBranch);
public sealed record DirectGitHubBranch(string Name, string HeadSha);
public sealed record DirectGitHubCommit(string Sha, string Subject, string Author, DateTimeOffset? AuthoredAt);
public sealed record DirectGitHubFile(string Path, string Status, string? PreviousPath, int Additions, int Deletions, string? Patch);
public sealed record DirectGitHubCommitFiles(string CommitSha, IReadOnlyList<DirectGitHubFile> Files, bool IsComplete);

/// <summary>Read-only, direct HTTPS GitHub metadata access; no credentials or requests to deployment hosts.</summary>
public sealed class DirectGitHubClient(HttpClient http, IAccessTokenStore tokens)
{
    private static readonly Uri Origin = new("https://api.github.com/");
    private const int PageSize = 100;
    private const int MaxListPages = 20;
    private const int MaxCommitFilePages = 30;

    public Task<IReadOnlyList<DirectGitHubRepository>> GetRepositoriesAsync(CancellationToken ct) =>
        ReadPagesAsync("user/repos", "&sort=updated", item => new DirectGitHubRepository(
            RequiredString(item, "full_name"), item.GetProperty("private").GetBoolean(), RequiredString(item, "default_branch")), ct);

    public Task<IReadOnlyList<DirectGitHubBranch>> GetBranchesAsync(string repository, CancellationToken ct) =>
        ReadPagesAsync(RepoPath(repository) + "/branches", "", item => new DirectGitHubBranch(
            RequiredString(item, "name"), RequireSha(RequiredString(item.GetProperty("commit"), "sha"))), ct);

    public async Task<IReadOnlyList<DirectGitHubCommit>> GetCommitsAsync(string repository, string headSha, CancellationToken ct)
    {
        using var document = await GetAsync(RepoPath(repository) + "/commits?sha=" + RequireSha(headSha) + "&per_page=30", ct).ConfigureAwait(false);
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
        return commits;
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
                result.Add(new DirectGitHubFile(RequiredString(item, "filename"), RequiredString(item, "status"),
                    OptionalString(item, "previous_filename"), item.GetProperty("additions").GetInt32(),
                    item.GetProperty("deletions").GetInt32(), OptionalString(item, "patch")));
            }
            if (files.GetArrayLength() < PageSize)
                return new(commitSha, result, true);
        }
        // GitHub caps changed files at 3000. At the limit we cannot establish completeness.
        return new(commitSha, result, false);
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

    private async Task<JsonDocument> GetAsync(string relative, CancellationToken ct)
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
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await tokens.ClearAsync(ct).ConfigureAwait(false);
            throw new DirectGitHubAuthenticationException();
        }
        // Do not mistake rate limiting or repository-level authorization for expired credentials.
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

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
