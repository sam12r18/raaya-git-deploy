using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectDeploymentServiceTests
{
    private static readonly string BaseSha = new('a', 40);
    private static readonly string HeadSha = new('b', 40);
    private static readonly string Blob = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData("blob 4\0data"u8)).ToLowerInvariant();

    [Fact]
    public async Task Preview_skips_protected_removed_and_unsupported_paths_without_any_remote_request()
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        Assert.Equal("/public_html/index.php", preview.Rows.Single(x => x.Path == "public/index.php").RemotePath);
        Assert.All(preview.Rows.Where(x => x.Path != "public/index.php"), row => Assert.NotNull(row.SkipReason));
        Assert.Empty(fixture.Transport.Uploads);
        Assert.Empty(fixture.Git.Downloaded);
        Assert.Equal(0, fixture.Transport.Deletes);
    }

    [Fact]
    public async Task No_confirmation_or_changed_head_blocks_upload()
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(preview, ["public/index.php"], false, CancellationToken.None));
        fixture.Git.Head = new string('d', 40);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(preview, ["public/index.php"], true, CancellationToken.None));
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task Confirmed_selection_uploads_exact_staged_bytes_and_never_deletes()
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        var result = await fixture.Service.ExecuteAsync(preview, ["public/index.php"], true, CancellationToken.None);
        Assert.Equal(1, result.UploadedCount);
        Assert.Equal("/public_html/index.php", Assert.Single(fixture.Transport.Uploads).Remote);
        Assert.Equal("data", fixture.Transport.Uploads[0].Content);
        Assert.Equal(0, fixture.Transport.Deletes);
        var history = Assert.Single(fixture.History.Entries);
        Assert.False(history.BaselineAdvanced);
        Assert.Contains(history.Items, row => row.Status == DeploymentItemStatus.Skipped);
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Folder));
    }

    [Fact]
    public async Task Only_a_complete_range_from_the_known_baseline_advances_it()
    {
        using var fixture = new Fixture();
        fixture.Git.Clean = true;
        var first = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        Assert.True(first.CanAdvanceBaseline);
        await fixture.Service.ExecuteAsync(first, ["public/index.php"], true, CancellationToken.None);
        Assert.True(fixture.History.Entries[0].BaselineAdvanced);
        var repeat = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        Assert.False(repeat.CanAdvanceBaseline);
        await fixture.Service.ExecuteAsync(repeat, ["public/index.php"], true, CancellationToken.None);
        Assert.False(fixture.History.Entries[1].BaselineAdvanced);
    }

    [Fact]
    public async Task Failed_blob_staging_prevents_all_remote_uploads()
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        fixture.Git.FailRead = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ExecuteAsync(preview, ["public/index.php"], true, CancellationToken.None));
        Assert.Empty(fixture.Transport.Uploads);
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Folder));
    }

    [Fact]
    public async Task Mismatched_blob_hash_never_uploads()
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        fixture.Git.WrongBytes = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(preview, ["public/index.php"], true, CancellationToken.None));
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task Changed_target_and_unreviewed_path_are_rejected()
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync("owner/repo", "main", BaseSha, HeadSha, "prod", CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(preview, [".env"], true, CancellationToken.None));
        fixture.Profiles.Profile = fixture.Profiles.Profile with { Host = "other.example" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(preview, ["public/index.php"], true, CancellationToken.None));
        Assert.Empty(fixture.Transport.Uploads);
    }

    private sealed class Fixture : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "rgd-direct-test-" + Guid.NewGuid().ToString("N"));
        public FakeGit Git { get; } = new();
        public FakeProfiles Profiles { get; } = new();
        public FakeTransport Transport { get; } = new();
        public FakeHistory History { get; } = new();
        public DirectDeploymentService Service { get; }
        public Fixture() { Directory.CreateDirectory(Folder); Service = new(Git, Profiles, Transport, History, Folder); }
        public void Dispose() => Directory.Delete(Folder, true);
    }

    private sealed class FakeGit : IDirectGitSource
    {
        public string Head { get; set; } = HeadSha;
        public bool FailRead { get; set; }
        public bool Clean { get; set; }
        public bool WrongBytes { get; set; }
        public List<string> Downloaded { get; } = [];
        public Task<IReadOnlyList<DirectGitHubBranch>> GetBranchesAsync(string repo, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DirectGitHubBranch>>([new("main", Head)]);
        public Task<bool> IsAncestorAsync(string repository, string baseSha, string headSha, CancellationToken ct) => Task.FromResult(true);
        public Task<IReadOnlyList<DirectGitEntry>> GetTreeAsync(string repository, string sha, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DirectGitEntry>>(Clean ? (sha == BaseSha ? [] : [new("public/index.php", "100644", Blob, 4)]) : sha == BaseSha
                ? [new("public/old.php", "100644", Blob, 4)]
                : [new("public/index.php", "100644", Blob, 4), new(".env", "100644", Blob, 4), new("public/link", "120000", Blob, 4)]);
        public Task<byte[]> ReadBlobAsync(string repository, string sha, long size, CancellationToken ct) {
            Downloaded.Add(sha);
            return FailRead ? Task.FromException<byte[]>(new IOException("synthetic read failure")) : Task.FromResult(WrongBytes ? "evil"u8.ToArray() : "data"u8.ToArray());
        }
    }

    private sealed class FakeProfiles : IServerProfileStore
    {
        public ServerProfile Profile { get; set; } = ServerProfilePolicy.Create("prod", "Prod", "ftp.example.com", 21, "user", "/", "ref", ServerTransportKind.Ftps, [new("public", "/public_html")]);
        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ServerProfile>>([Profile]);
        public Task UpsertAsync(ServerProfile profile, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeTransport : IRemoteTransport
    {
        public List<(string Remote, string Content)> Uploads { get; } = [];
        public int Deletes { get; private set; }
        public Task UploadAsync(ServerProfile profile, string path, string remote, CancellationToken ct) {
            Uploads.Add((remote, File.ReadAllText(path))); return Task.CompletedTask;
        }
        public Task DeleteAsync(ServerProfile profile, string path, CancellationToken ct) { Deletes++; return Task.CompletedTask; }
        public Task TestConnectionAsync(ServerProfile profile, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string path, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeHistory : IDeploymentHistoryStore
    {
        public List<DeploymentHistoryEntry> Entries { get; } = [];
        public Task<IReadOnlyList<DeploymentHistoryEntry>> LoadAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DeploymentHistoryEntry>>(Entries);
        public Task AppendAsync(DeploymentHistoryEntry entry, CancellationToken ct) { Entries.Add(entry); return Task.CompletedTask; }
    }
}
