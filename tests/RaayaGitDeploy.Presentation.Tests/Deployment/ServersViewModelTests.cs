using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.Presentation.Tests.Deployment;

public sealed class ServersViewModelTests
{
    [Fact]
    public async Task Project_scope_keeps_raw_connection_and_effective_destination_separate()
    {
        var raw=Profile("shared","Shared");
        var store=new FakeStore(raw);
        var sut=new ServersViewModel(store,new FakeTransport());
        sut.ConfigureProjectDestination(connections=>connections.SingleOrDefault() is {} c ? c with {RemoteRoot="/a",UsesProjectDestination=true}:null);
        await sut.LoadAsync(CancellationToken.None);
        var a=Assert.Single(sut.Profiles);
        Assert.Equal("/a",a.RemoteRoot);
        Assert.Same(raw,Assert.Single(sut.Connections));
        sut.SelectedConnection=raw;
        Assert.Same(a,sut.SelectedProfile);
        await sut.LoadAsync(CancellationToken.None);
        Assert.Same(a,sut.SelectedProfile);
        sut.ConfigureProjectDestination(connections=>connections.SingleOrDefault() is {} c ? c with {RemoteRoot="/b",UsesProjectDestination=true}:null);
        var b=Assert.Single(sut.Profiles);
        Assert.Equal("/b",b.RemoteRoot);
        Assert.NotEqual(ServerTargetIdentity.Fingerprint(a),ServerTargetIdentity.Fingerprint(b));
        Assert.DoesNotContain(a,sut.Profiles);
        Assert.Throws<InvalidOperationException>(()=>{_ = sut.SaveAsync(b,CancellationToken.None);});
        sut.ConfigureProjectDestination(_=>null);
        Assert.Empty(sut.Profiles);
        Assert.Null(sut.SelectedProfile);
        Assert.Single(sut.Connections);
    }

    [Fact]
    public async Task Load_selects_first_profile_without_testing_connection()
    {
        var profile = Profile("primary", "Primary");
        var store = new FakeStore(profile);
        var transport = new FakeTransport();
        var sut = new ServersViewModel(store, transport);

        await sut.LoadAsync(CancellationToken.None);

        Assert.Single(sut.Profiles);
        Assert.Equal(profile, sut.SelectedProfile);
        Assert.Equal(0, transport.TestConnectionCalls);
    }

    [Fact]
    public async Task Reload_preserves_the_explicitly_selected_target()
    {
        var first = Profile("first", "First");
        var second = Profile("second", "Second");
        var sut = new ServersViewModel(new FakeStore(first, second), new FakeTransport());
        await sut.LoadAsync(CancellationToken.None);
        sut.SelectedProfile = second;
        await sut.LoadAsync(CancellationToken.None);
        Assert.Equal(second, sut.SelectedProfile);
    }

    [Fact]
    public async Task Reload_keeps_identical_profile_instance_and_never_switches_a_deleted_selection()
    {
        var first = Profile("first", "First");
        var second = Profile("second", "Second");
        var store = new FakeStore(first, second);
        var sut = new ServersViewModel(store, new FakeTransport());
        await sut.LoadAsync(CancellationToken.None);
        sut.SelectedProfile = second;
        await store.UpsertAsync(second with { }, CancellationToken.None);
        await sut.LoadAsync(CancellationToken.None);
        Assert.Same(second, sut.SelectedProfile);
        await store.DeleteAsync(second.Id, CancellationToken.None);
        await sut.LoadAsync(CancellationToken.None);
        Assert.Null(sut.SelectedProfile);
        await sut.LoadAsync(CancellationToken.None);
        Assert.Null(sut.SelectedProfile);
    }

    [Fact]
    public async Task Save_upserts_profile_and_refreshes_selection()
    {
        var store = new FakeStore();
        var sut = new ServersViewModel(store, new FakeTransport());
        var profile = Profile("staging", "Staging");

        await sut.SaveAsync(profile, CancellationToken.None);

        Assert.Equal(profile, store.Upserted);
        Assert.Equal(profile, sut.SelectedProfile);
        Assert.Contains(profile, sut.Profiles);
    }

    [Fact]
    public async Task Delete_removes_selected_profile_without_remote_operation()
    {
        var profile = Profile("old", "Old");
        var store = new FakeStore(profile);
        var transport = new FakeTransport();
        var sut = new ServersViewModel(store, transport);
        await sut.LoadAsync(CancellationToken.None);

        await sut.DeleteSelectedAsync(CancellationToken.None);

        Assert.Equal("old", store.DeletedId);
        Assert.Empty(sut.Profiles);
        Assert.Null(sut.SelectedProfile);
        Assert.Equal(0, transport.TestConnectionCalls);
    }

    [Fact]
    public async Task Test_connection_is_explicit_and_uses_selected_profile()
    {
        var profile = Profile("prod", "Production");
        var transport = new FakeTransport();
        var sut = new ServersViewModel(new FakeStore(profile), transport);
        await sut.LoadAsync(CancellationToken.None);

        await sut.TestSelectedConnectionAsync(CancellationToken.None);

        Assert.Equal(1, transport.TestConnectionCalls);
        Assert.Equal(profile, transport.LastTestedProfile);
    }

    [Fact]
    public async Task Test_draft_does_not_save_or_replace_selection()
    {
        var existing = Profile("existing", "Existing");
        var store = new FakeStore(existing);
        var transport = new FakeTransport();
        var sut = new ServersViewModel(store, transport);
        await sut.LoadAsync(CancellationToken.None);
        var draft = ServerProfilePolicy.Create("draft", "cPanel", "ftp.example.test", null, "account", "/", "credential:draft", ServerTransportKind.Ftps);
        await sut.TestDraftConnectionAsync(draft, CancellationToken.None);
        Assert.Equal(draft, transport.LastTestedProfile);
        Assert.Equal(existing, sut.SelectedProfile);
        Assert.Null(store.Upserted);
    }

    private static ServerProfile Profile(string id, string name) =>
        new(id, name, "example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key-ref");

    private sealed class FakeStore(params ServerProfile[] profiles) : IServerProfileStore
    {
        private readonly List<ServerProfile> _profiles = [.. profiles];
        public ServerProfile? Upserted { get; private set; }
        public string? DeletedId { get; private set; }

        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerProfile>>(_profiles.ToArray());

        public Task UpsertAsync(ServerProfile profile, CancellationToken cancellationToken)
        {
            Upserted = profile;
            _profiles.RemoveAll(item => item.Id == profile.Id);
            _profiles.Add(profile);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken cancellationToken)
        {
            DeletedId = id;
            _profiles.RemoveAll(item => item.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTransport : IRemoteTransport
    {
        public int TestConnectionCalls { get; private set; }
        public ServerProfile? LastTestedProfile { get; private set; }

        public Task TestConnectionAsync(ServerProfile profile, CancellationToken cancellationToken)
        {
            TestConnectionCalls++;
            LastTestedProfile = profile;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task UploadAsync(ServerProfile profile, string localPath, string remotePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task DeleteAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
