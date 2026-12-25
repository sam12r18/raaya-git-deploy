using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectServerProfilesTests
{
    private static DirectServerDraft Draft(string? id = null, string host = "ftp.example.com", ServerTransportKind transport = ServerTransportKind.Ftps) =>
        new(id, "Production", host, 21, "deploy", "/", "app => /core/app\npublic => /public_html", transport);

    [Fact]
    public async Task Saves_only_credential_reference_and_mapped_directories()
    {
        var profiles = new MemoryProfiles();
        var secrets = new MemorySecrets();
        var coordinator = new DirectServerProfiles(profiles, secrets, new RecordingTransport());
        var profile = await coordinator.SaveAsync(Draft(), "secret pass", false, CancellationToken.None);
        Assert.Equal("secret pass", secrets.Values[profile.KeyReference]);
        Assert.DoesNotContain("secret pass", System.Text.Json.JsonSerializer.Serialize(profile));
        Assert.Equal(2, profile.PathMappings!.Count);
        Assert.Equal(ServerTransportKind.Ftps, profile.Transport);
        Assert.Equal(profile, Assert.Single(profiles.Values.Values));
    }

    [Fact]
    public async Task Changed_target_does_not_reuse_password_or_certificate()
    {
        var profiles = new MemoryProfiles();
        var secrets = new MemorySecrets();
        var coordinator = new DirectServerProfiles(profiles, secrets, new RecordingTransport());
        var first = await coordinator.SaveAsync(Draft(), "original", false, CancellationToken.None);
        await profiles.UpsertAsync(first with { FtpsCertificateSha256 = new string('A', 64), FtpsCertificateAutoPinned = true }, CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.SaveAsync(Draft(first.Id, "other.example.com"), "", false, CancellationToken.None));
        var updated = await coordinator.SaveAsync(Draft(first.Id, "other.example.com"), "new", false, CancellationToken.None);
        Assert.Null(updated.FtpsCertificateSha256);
        Assert.NotEqual(first.KeyReference, updated.KeyReference);
        Assert.False(secrets.Values.ContainsKey(first.KeyReference));
        Assert.Equal("new", secrets.Values[updated.KeyReference]);
    }

    [Fact]
    public async Task Same_target_can_retain_saved_password_and_pin()
    {
        var profiles = new MemoryProfiles();
        var secrets = new MemorySecrets();
        var coordinator = new DirectServerProfiles(profiles, secrets, new RecordingTransport());
        var first = await coordinator.SaveAsync(Draft(), "secret", false, CancellationToken.None);
        await profiles.UpsertAsync(first with { FtpsCertificateSha256 = new string('A', 64), FtpsCertificateAutoPinned = true }, CancellationToken.None);
        var saved = await coordinator.SaveAsync(Draft(first.Id) with { DisplayName = "Updated" }, "", false, CancellationToken.None);
        Assert.Equal(first.KeyReference, saved.KeyReference);
        Assert.Equal(new string('A', 64), saved.FtpsCertificateSha256);
        Assert.True(saved.FtpsCertificateAutoPinned);
    }

    [Fact]
    public async Task Plain_ftp_requires_explicit_acknowledgment_and_root_is_validated()
    {
        var coordinator = new DirectServerProfiles(new MemoryProfiles(), new MemorySecrets(), new RecordingTransport());
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.SaveAsync(Draft(transport: ServerTransportKind.Ftp), "secret", false, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.SaveAsync(Draft() with { RemoteRoot = "/public_html" }, "secret", false, CancellationToken.None));
    }

    [Fact]
    public async Task Failed_profile_persistence_does_not_replace_existing_secret()
    {
        var profiles = new MemoryProfiles();
        var secrets = new MemorySecrets();
        var coordinator = new DirectServerProfiles(profiles, secrets, new RecordingTransport());
        var first = await coordinator.SaveAsync(Draft(), "original", false, CancellationToken.None);
        profiles.FailSave = true;
        await Assert.ThrowsAsync<IOException>(() => coordinator.SaveAsync(Draft(first.Id), "new", false, CancellationToken.None));
        Assert.Equal("original", secrets.Values[first.KeyReference]);
        Assert.Single(secrets.Values);
        Assert.Equal(first, profiles.Values[first.Id]);
    }

    [Fact]
    public async Task Test_connection_reads_account_root_not_legacy_project_destination()
    {
        var transport = new RecordingTransport();
        var coordinator = new DirectServerProfiles(new MemoryProfiles(), new MemorySecrets(), transport);
        var saved = await coordinator.SaveAsync(Draft() with { RemoteRoot = "/public_html", Mappings = "public => /public_html" }, "secret", false, CancellationToken.None);
        Assert.Equal(1, await coordinator.TestAsync(saved.Id, CancellationToken.None));
        Assert.Equal("/", transport.Listed);
        Assert.True(transport.Profile!.UsesProjectDestination);
        Assert.Equal(saved.KeyReference, transport.Profile!.KeyReference);
    }

    [Fact]
    public async Task ConnectionEditorCannotOverwriteLegacyPathsAndNewHostsHaveNoProjectMapping()
    {
        var profiles=new MemoryProfiles();var secrets=new MemorySecrets();
        var service=new DirectServerProfiles(profiles,secrets,new RecordingTransport());
        var legacy=await service.SaveAsync(Draft(),"secret",false,CancellationToken.None);
        var edited=await service.SaveConnectionAsync(Draft(legacy.Id) with{RemoteRoot="/other",Mappings=". => /other"},"",false,CancellationToken.None);
        Assert.Equal(legacy.RemoteRoot,edited.RemoteRoot);
        Assert.Equal(legacy.PathMappings,edited.PathMappings);
        Assert.Equal(legacy.KeyReference,edited.KeyReference);
        var created=await service.SaveConnectionAsync(Draft() with{RemoteRoot="/other",Mappings=". => /other"},"new",false,CancellationToken.None);
        Assert.Equal("/",created.RemoteRoot);Assert.Null(created.PathMappings);
    }

    private sealed class MemoryProfiles : IServerProfileStore
    {
        public Dictionary<string, ServerProfile> Values { get; } = [];
        public bool FailSave { get; set; }
        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ServerProfile>>(Values.Values.ToArray());
        public Task UpsertAsync(ServerProfile profile, CancellationToken ct) { if (FailSave) throw new IOException("synthetic save failure"); Values[profile.Id] = profile; return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken ct) { Values.Remove(id); return Task.CompletedTask; }
    }

    private sealed class MemorySecrets : IDirectFtpSecretStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public Task<string?> ReadAsync(string reference, CancellationToken ct) => Task.FromResult(Values.GetValueOrDefault(reference));
        public Task SaveAsync(string reference, string password, CancellationToken ct) { Values[reference] = password; return Task.CompletedTask; }
        public Task ClearAsync(string reference, CancellationToken ct) { Values.Remove(reference); return Task.CompletedTask; }
    }

    private sealed class RecordingTransport : IRemoteTransport
    {
        public string? Listed { get; private set; }
        public ServerProfile? Profile { get; private set; }
        public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string remotePath, CancellationToken ct) {
            Profile = profile; Listed = remotePath; return Task.FromResult<IReadOnlyList<string>>(["file.txt"]);
        }
        public Task TestConnectionAsync(ServerProfile profile, CancellationToken ct) => throw new NotSupportedException();
        public Task UploadAsync(ServerProfile profile, string localPath, string remotePath, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(ServerProfile profile, string remotePath, CancellationToken ct) => throw new NotSupportedException();
    }
}
