using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpsAutomaticPinTransportTests
{
    private static readonly string FirstPin = new('A', 64);
    private static readonly string ReplacementPin = new('B', 64);

    [Fact]
    public async Task Derived_target_pins_connection_without_changing_legacy_root_and_rejects_changed_credentials()
    {
        var raw=Profile();
        var store=new Store(raw);
        var target=raw with {RemoteRoot="/project",PathMappings=[new(".", "/project/site")],UsesProjectDestination=true};
        var uploads=0;
        var transport=new FtpRemoteTransport(p=>new Adapter(p.FtpsCertificateSha256 is null?Rejected(p,FirstPin,true):null,
            onUpload:()=>uploads++),new Resolver(),store);
        await transport.UploadAsync(target,"local","/project/site/file",CancellationToken.None);
        Assert.Equal(1,uploads);
        Assert.Equal(raw.RemoteRoot,store.Profile.RemoteRoot);
        Assert.False(store.Profile.UsesProjectDestination);
        Assert.Equal(FirstPin,store.Profile.FtpsCertificateSha256);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>transport.UploadAsync(target with {KeyReference="changed"},"local","/project/site/file",CancellationToken.None));
        Assert.Equal(1,uploads);
    }

    [Fact]
    public async Task FirstSavedDeploymentPinsOnlyAfterEncryptedLoginAndRootListingAndBeforeMutation()
    {
        var profile = Profile();
        var store = new Store(profile);
        var visited = new List<string?>();
        var uploads = 0;
        var transport = new FtpRemoteTransport(p =>
        {
            visited.Add(p.FtpsCertificateSha256);
            return new Adapter(p.FtpsCertificateSha256 == FirstPin ? null : Rejected(p, FirstPin, canAutoPin: true),
                onList: () => Assert.Null(store.Profile.FtpsCertificateSha256),
                onUpload: () => { Assert.Equal(FirstPin, store.Profile.FtpsCertificateSha256); uploads++; });
        }, new Resolver(), store);
        await transport.UploadAsync(profile, "local", "/remote", CancellationToken.None);
        Assert.Equal(new string?[] { null, FirstPin }, visited);
        Assert.Equal(FirstPin, store.Profile.FtpsCertificateSha256);
        Assert.True(store.Profile.FtpsCertificateAutoPinned);
        Assert.Equal(1, uploads);

        visited.Clear();
        var next = new FtpRemoteTransport(p =>
        {
            visited.Add(p.FtpsCertificateSha256);
            Assert.True(p.FtpsCertificateAutoPinned);
            return new Adapter(null, onUpload: () => uploads++);
        }, new Resolver(), store);
        // Even a stale in-memory deployment plan cannot re-enter first-use trust.
        await next.UploadAsync(profile, "local", "/remote", CancellationToken.None);
        Assert.Equal(new[] { FirstPin }, visited);
        Assert.Equal(2, uploads);
    }

    [Fact]
    public async Task RootFailureDoesNotSavePinOrStartTransfer()
    {
        var profile = Profile();
        var store = new Store(profile);
        var transport = new FtpRemoteTransport(p =>
            new Adapter(p.FtpsCertificateSha256 is null ? Rejected(p, FirstPin, canAutoPin: true) : null,
                onList: () => throw new IOException("Synthetic root failure"),
                onUpload: () => throw new Exception("Upload must not start")), new Resolver(), store);
        await Assert.ThrowsAsync<IOException>(() => transport.UploadAsync(profile, "local", "/remote", CancellationToken.None));
        Assert.Null(store.Profile.FtpsCertificateSha256);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public async Task ChangedOrUntrustedCertificateNeverAutoPinsOrMutates()
    {
        var profile = Profile();
        var store = new Store(profile with { FtpsCertificateSha256 = FirstPin });
        var transport = new FtpRemoteTransport(p =>
        {
            Assert.Equal(FirstPin, p.FtpsCertificateSha256);
            return new Adapter(Rejected(p, ReplacementPin, canAutoPin: false), onUpload: () => throw new Exception("Upload must not start"));
        }, new Resolver(), store);
        await Assert.ThrowsAsync<FtpsCertificateRejectedException>(() => transport.UploadAsync(profile, "local", "/remote", CancellationToken.None));
        Assert.Equal(FirstPin, store.Profile.FtpsCertificateSha256);
        Assert.Equal(0, store.Writes);

        var unpinnedStore = new Store(profile);
        var untrusted = new FtpRemoteTransport(p => new Adapter(Rejected(p, FirstPin, canAutoPin: false)), new Resolver(), unpinnedStore);
        await Assert.ThrowsAsync<FtpsCertificateRejectedException>(() => untrusted.UploadAsync(profile, "local", "/remote", CancellationToken.None));
        Assert.Equal(0, unpinnedStore.Writes);
    }

    private static ServerProfile Profile() => ServerProfilePolicy.Create("target", "Target", "ftp.example.test", 21, "account", "/", "credential:target", ServerTransportKind.Ftps);
    private static FtpsCertificateRejectedException Rejected(ServerProfile p, string fingerprint, bool canAutoPin) =>
        new(p.Host, p.Port, new FtpsCertificateCandidate(p.Host, p.Port, "CN=synthetic", "synthetic", "CA", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), fingerprint,
            SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.NoError, true, p.FtpsCertificateSha256 is not null, canAutoPin));

    private sealed class Resolver : IFtpCredentialResolver
    {
        public ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken cancellationToken) => ValueTask.FromResult(new FtpCredential("account", "synthetic"));
    }

    private sealed class Store(ServerProfile profile) : IServerProfileStore
    {
        public ServerProfile Profile { get; private set; } = profile;
        public int Writes { get; private set; }
        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ServerProfile>>([Profile]);
        public Task UpsertAsync(ServerProfile value, CancellationToken cancellationToken) { Profile = value; Writes++; return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Adapter(Exception? error, Action? onList = null, Action? onUpload = null) : IFtpClientAdapter
    {
        public Task ConnectAsync(string host, int port, FtpCredential credential, bool useTls, CancellationToken cancellationToken)
        {
            Assert.True(useTls);
            if (error is not null) throw error;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken) { onList?.Invoke(); return Task.FromResult<IReadOnlyList<string>>([]); }
        public Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken) { onUpload?.Invoke(); return Task.CompletedTask; }
        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
