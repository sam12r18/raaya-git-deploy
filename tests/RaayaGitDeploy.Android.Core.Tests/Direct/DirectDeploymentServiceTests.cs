using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed partial class DirectDeploymentServiceTests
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

    [Fact]
    public async Task Noncontiguous_selection_uses_newest_selected_blob_not_unselected_head()
    {
        using var fixture = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        fixture.Git.Selective = true;
        var older = new string('c',40);
        var middle = new string('d',40);
        var preview = await fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[older,middle],"prod",ct);
        Assert.False(preview.CanAdvanceBaseline);
        Assert.Equal(Blob, preview.Rows.Single(x=>x.Path=="public/index.php").BlobSha);
        Assert.DoesNotContain(preview.Rows,x=>x.Path=="public/unselected.php");
        Assert.NotNull(preview.Rows.Single(x=>x.Path=="docs/skip.md").SkipReason);
        Assert.NotNull(preview.Rows.Single(x=>x.Path==".env").SkipReason);
        var result = await fixture.Service.ExecuteAsync(preview,["public/index.php"],true,ct);
        Assert.Equal(1,result.UploadedCount);
        Assert.Equal("data",Assert.Single(fixture.Transport.Uploads).Content);
        Assert.False(Assert.Single(fixture.History.Entries).BaselineAdvanced);
    }

    [Fact]
    public async Task Selected_older_commit_is_verified_on_second_pinned_history_page()
    {
        using var fixture=new Fixture();
        fixture.Git.Selective=true;fixture.Git.Paged=true;
        var ct=TestContext.Current.CancellationToken;
        var older=new string('d',40);
        var preview=await fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[older],"prod",ct);
        Assert.Equal([1,2],fixture.Git.RequestedPages);
        Assert.Equal(older,Assert.Single(preview.SelectedCommitShas!));
        Assert.Equal(Blob,preview.Rows.Single(x=>x.Path=="public/index.php").BlobSha);
        Assert.DoesNotContain(preview.Rows,r=>r.Path=="public/unselected.php");
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task Duplicated_history_page_never_authorizes_a_selection()
    {
        using var fixture=new Fixture();fixture.Git.Selective=true;fixture.Git.Paged=true;fixture.Git.DuplicatePage=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[new string('d',40)],"prod",TestContext.Current.CancellationToken));
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task Rejects_commit_outside_pulled_history()
    {
        using var fixture = new Fixture();
        fixture.Git.Selective = true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[new string('f',40)],"prod",TestContext.Current.CancellationToken));
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Theory]
    [InlineData(RemoteBlobReadKind.Content, "data", DirectPublicationState.Published)]
    [InlineData(RemoteBlobReadKind.Content, "evil", DirectPublicationState.NotPublished)]
    [InlineData(RemoteBlobReadKind.Missing, "", DirectPublicationState.NotPublished)]
    [InlineData(RemoteBlobReadKind.Unknown, "", DirectPublicationState.Unknown)]
    public async Task Remote_comparison_does_not_infer_publication_from_transfer_history(RemoteBlobReadKind kind,string data,DirectPublicationState expected)
    {
        using var fixture = new Fixture();
        fixture.Git.Selective=true;
        fixture.Transport.RemoteRead=new(kind,System.Text.Encoding.UTF8.GetBytes(data));
        var result=await fixture.Service.CompareCommitAsync("owner/repo","main",HeadSha,new string('d',40),"prod",TestContext.Current.CancellationToken);
        Assert.Equal(expected,result.State);
        Assert.Equal(1,result.Skipped);
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task AllUnmappedSelectionRecordsSkipHistoryWithoutConnecting()
    {
        using var fixture=new Fixture();
        fixture.Git.Selective=true;
        fixture.Profiles.Profile=fixture.Profiles.Profile with {PathMappings=[new("assets","/public_html/assets")]};
        var ct=TestContext.Current.CancellationToken;
        var preview=await fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[new string('d',40)],"prod",ct);
        var result=await fixture.Service.ExecuteAsync(preview,[],true,ct);
        Assert.Equal(0,result.UploadedCount);
        Assert.Equal(2,result.SkippedCount);
        Assert.Empty(fixture.Transport.Uploads);
        Assert.Equal(new string('d',40),Assert.Single(Assert.Single(fixture.History.Entries).SelectedCommitShas!));
    }

    [Fact]
    public async Task Excluded_mapped_paths_are_skipped_in_upload_and_remote_comparison()
    {
        using var fixture = new Fixture();
        fixture.Git.Selective = true;
        fixture.Profiles.Profile = fixture.Profiles.Profile with { PathMappings = [new(".", "/")] };
        var ct = TestContext.Current.CancellationToken;
        var service = new DirectDeploymentService(fixture.Git, fixture.Profiles, fixture.Transport, fixture.History, fixture.Folder, ["docs"]);
        var preview = await service.PreviewCommitsAsync("owner/repo","main",HeadSha,[new string('d',40)],"prod",ct);
        Assert.Equal("Excluded by project rule: docs", preview.Rows.Single(x=>x.Path=="docs/skip.md").SkipReason);
        Assert.NotNull(preview.Rows.Single(x=>x.Path=="public/index.php").RemotePath);
        var result=await service.ExecuteAsync(preview,["public/index.php"],true,ct);
        Assert.Equal(1,result.UploadedCount);
        Assert.Equal("Excluded by project rule: docs",fixture.History.Entries.Single().Items.Single(x=>x.Operation.LocalPath=="docs/skip.md").Operation.SkipReason);
        fixture.Transport.RemoteRead=new(RemoteBlobReadKind.Content,"data"u8.ToArray());
        var comparison=await service.CompareCommitAsync("owner/repo","main",HeadSha,new string('d',40),"prod",ct);
        Assert.Equal(DirectPublicationState.Published,comparison.State);
        Assert.Equal(1,comparison.Skipped);
    }

    [Fact]
    public async Task Selective_upload_marks_unselected_mapped_file_without_sending_it()
    {
        using var fixture = new Fixture();
        fixture.Git.Selective = true;
        fixture.Profiles.Profile = fixture.Profiles.Profile with { PathMappings = [new(".", "/")] };
        var ct = TestContext.Current.CancellationToken;
        var preview = await fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[new string('d',40)],"prod",ct);
        var result=await fixture.Service.ExecuteAsync(preview,["public/index.php"],true,ct);
        Assert.Equal(1,result.UploadedCount);
        Assert.Equal("Not selected.",fixture.History.Entries.Single().Items.Single(x=>x.Operation.LocalPath=="docs/skip.md").Operation.SkipReason);
        Assert.Single(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task Upload_evidence_uses_immutable_commit_tree_even_without_cached_file_sha()
    {
        using var fixture=new Fixture();fixture.Git.Selective=true;
        var ct=TestContext.Current.CancellationToken;
        var sha=new string('d',40);
        var plan=await fixture.Service.PreviewCommitsAsync("owner/repo","main",HeadSha,[sha],"prod",ct);
        // API file summaries deliberately have no SHA; the authoritative tree still has the exact blob.
        Assert.All((await fixture.Git.GetCommitFilesAsync("owner/repo",sha,ct)).Files,file=>Assert.Null(file.BlobSha));
        var transfer=await fixture.Service.ExecuteAsync(plan,["public/index.php"],true,ct);
        var evidence=DirectDeploymentService.PublicationsFromTransfer(plan,transfer)[sha];
        Assert.Equal(DirectPublicationState.Published,evidence.State);
        Assert.Equal(1,evidence.Matched);
        Assert.Equal(1,evidence.Skipped);
        Assert.Equal(0,evidence.Uncertain);
    }

    [Fact]
    public async Task Historical_comparison_uses_pinned_history_even_when_remote_branch_advanced()
    {
        using var fixture=new Fixture();fixture.Git.Selective=true;fixture.Git.Head=new string('f',40);
        fixture.Transport.RemoteRead=new(RemoteBlobReadKind.Content,"data"u8.ToArray());
        var result=await fixture.Service.CompareCommitAsync("owner/repo","main",HeadSha,new string('d',40),"prod",TestContext.Current.CancellationToken);
        Assert.Equal(DirectPublicationState.Published,result.State);
        Assert.Empty(fixture.Transport.Uploads);
    }

    [Fact]
    public async Task Unknown_comparison_records_safe_reason_and_uncertain_count()
    {
        using var fixture=new Fixture();fixture.Git.Selective=true;
        fixture.Transport.RemoteFailure=new TimeoutException("sensitive-test-value");
        var result=await fixture.Service.CompareCommitAsync("owner/repo","main",HeadSha,new string('d',40),"prod",TestContext.Current.CancellationToken);
        Assert.Equal(DirectPublicationState.Unknown,result.State);
        Assert.Equal(1,result.Uncertain);
        Assert.Equal(DirectPublicationIssue.Timeout,result.Issue);
        Assert.DoesNotContain("sensitive-test-value",System.Text.Json.JsonSerializer.Serialize(result));
    }

    [Fact]
    public void Transfer_evidence_distinguishes_older_blob_and_untransferred_files()
    {
        var oldSha=new string('d',40);
        var latestSha=new string('c',40);
        var newer=new DirectDeploymentRow("public/a.php","modified",new string('a',40),4,"/public_html/a.php",null);
        var older=newer with {BlobSha=new string('b',40)};
        var pending=new DirectDeploymentRow("public/b.php","added",new string('c',40),4,"/public_html/b.php",null);
        var excluded=new DirectDeploymentRow("docs/readme.md","modified",null,0,null,"Excluded by project rule");
        var plan=new DirectDeploymentPreview("owner/repo","main",oldSha,latestSha,"prod","fixture",ServerTransportKind.Ftps,"fingerprint","ref",false,
            [newer,pending,excluded],[latestSha,oldSha],[new(latestSha,[newer,pending,excluded]),new(oldSha,[older])]);
        var transfer=new DeploymentResult([new(new(DeploymentOperationKind.Upload,newer.Path,newer.RemotePath!),DeploymentItemStatus.Succeeded),
            new(new(DeploymentOperationKind.Skip,pending.Path,"","Not selected"),DeploymentItemStatus.Skipped)]);
        var evidence=DirectDeploymentService.PublicationsFromTransfer(plan,transfer);
        Assert.Equal(DirectPublicationState.NotPublished,evidence[oldSha].State);
        Assert.Equal(1,evidence[oldSha].Different);
        Assert.Equal(DirectPublicationState.Unknown,evidence[latestSha].State);
        Assert.Equal(1,evidence[latestSha].Matched);
        Assert.Equal(1,evidence[latestSha].Uncertain);
        Assert.Equal(1,evidence[latestSha].Skipped);
        Assert.Equal(DirectPublicationIssue.TransferIncomplete,evidence[latestSha].Issue);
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

    private sealed class FakeGit : IDirectCommitSource
    {
        public string Head { get; set; } = HeadSha;
        public bool FailRead { get; set; }
        public bool Clean { get; set; }
        public bool WrongBytes { get; set; }
        public bool Selective { get; set; }
        public bool Paged { get; set; }
        public bool DuplicatePage { get; set; }
        public List<int> RequestedPages { get; }=[];
        public async Task<DirectCommitHistoryPage> GetCommitPageAsync(string repository,string head,int page,CancellationToken ct)
        {
            RequestedPages.Add(page);
            if(!Paged)return new(page,await GetCommitsAsync(repository,head,ct),false);
            if(page==1)return new(page,[new(HeadSha,"unselected","",null),..Enumerable.Range(1,29).Select(i=>new DirectGitHubCommit(i.ToString("x40"),"unselected","",null))],true);
            if(page==2)return new(page,DuplicatePage?[new(HeadSha,"duplicate","",null),new(new string('d',40),"older","",null)]:[new(new string('d',40),"older","",null)],false);
            return new(page,[],false);
        }

        public Task<IReadOnlyList<DirectGitHubCommit>> GetCommitsAsync(string repository, string head, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DirectGitHubCommit>>([new(HeadSha,"unselected","",null),new(new string('d',40),"middle","",null),new(new string('c',40),"older","",null)]);
        public Task<DirectGitHubCommitFiles> GetCommitFilesAsync(string repository,string sha,CancellationToken ct) =>
            Task.FromResult(new DirectGitHubCommitFiles(sha,sha==new string('d',40)
                ? [new("public/index.php","modified",null,1,1,null),new("docs/skip.md","added",null,1,0,null)]
                : [new("public/index.php","added",null,1,0,null),new(".env","added",null,1,0,null)],true));
        public List<string> Downloaded { get; } = [];
        public Task<IReadOnlyList<DirectGitHubBranch>> GetBranchesAsync(string repo, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DirectGitHubBranch>>([new("main", Head)]);
        public Task<bool> IsAncestorAsync(string repository, string baseSha, string headSha, CancellationToken ct) => Task.FromResult(true);
        public Task<IReadOnlyList<DirectGitEntry>> GetTreeAsync(string repository, string sha, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DirectGitEntry>>(Selective ?
                [new("public/index.php","100644",sha==new string('d',40)?Blob:new string('e',40),4),new("docs/skip.md","100644",Blob,4),new(".env","100644",Blob,4),new("public/unselected.php","100644",Blob,4)] : Clean ? (sha == BaseSha ? [] : [new("public/index.php", "100644", Blob, 4)]) : sha == BaseSha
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

    private sealed class FakeTransport : IRemoteTransport, IRemoteBlobReader
    {
        public List<(string Remote, string Content)> Uploads { get; } = [];
        public int Deletes { get; private set; }
        public RemoteBlobRead RemoteRead { get; set; } = new(RemoteBlobReadKind.Unknown,null);
        public Exception? RemoteFailure { get; set; }
        public Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)=>RemoteFailure is null?Task.FromResult(RemoteRead):Task.FromException<RemoteBlobRead>(RemoteFailure);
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

