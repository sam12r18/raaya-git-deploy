using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpUploadSessionTests
{
    private static readonly string FirstPin = new('A', 64);
    private static readonly string ReplacementPin = new('B', 64);

    private static ServerProfile Profile(ServerTransportKind protocol) => ServerProfilePolicy.Create(
        "server-1", "Target", "ftp.example.test", 21, "account", "/app", "credential-ref", protocol);

    private static DeploymentOperation[] Operations() =>
        Enumerable.Range(0, 3).Select(i => new DeploymentOperation(DeploymentOperationKind.Upload, $"local{i}", $"/app/assets/{i}.js")).ToArray();

    [Theory]
    [InlineData(ServerTransportKind.Ftp)]
    [InlineData(ServerTransportKind.Ftps)]
    public async Task DesktopRouterAndExecutorReuseExactlyOneAuthenticatedConnectionForAllFiles(ServerTransportKind protocol)
    {
        var profile = Profile(protocol);
        var store = new Store(profile);
        var resolver = new Resolver();
        var clients = new List<Adapter>();
        var paths = new List<string>();
        var ftp = new FtpRemoteTransport(_ =>
        {
            var client = new Adapter(paths);
            clients.Add(client);
            return client;
        }, resolver, store);
        var router = new RemoteTransportRouter([new(protocol, ftp)]);
        var plan = new DeploymentPlan(Operations(), false);

        var result = await new DeploymentExecutor(router).ExecuteAsync(profile, plan, TestContext.Current.CancellationToken,
            preferReusableUploadConnection: true);

        Assert.True(result.Succeeded);
        var connected = Assert.Single(clients);
        Assert.Equal(1, connected.Connects);
        Assert.Equal(protocol == ServerTransportKind.Ftps, connected.UseTls);
        Assert.Equal(1, connected.Disposals);
        Assert.Equal(Operations().Select(x => x.RemotePath), paths);
        Assert.Equal(4, resolver.Calls); // One authentication + validation before each mutation.
    }

    [Fact]
    public async Task FirstUseFtpsPinIsPersistedBeforeMutationAndControlConnectionIsReused()
    {
        var profile = Profile(ServerTransportKind.Ftps);
        var store = new Store(profile);
        var paths = new List<string>();
        var clients = new List<Adapter>();
        var ftp = new FtpRemoteTransport(p =>
        {
            var client = new Adapter(paths, p.FtpsCertificateSha256 is null ? Rejected(p) : null)
            {
                BeforeUpload = () =>
                {
                    Assert.Equal(FirstPin, store.Profile.FtpsCertificateSha256);
                    Assert.True(store.Profile.FtpsCertificateAutoPinned);
                },
                BeforeList = () => Assert.Null(store.Profile.FtpsCertificateSha256)
            };
            clients.Add(client);
            return client;
        }, new Resolver(), store);
        var result = await new DeploymentExecutor(ftp).ExecuteAsync(profile, new(Operations(), false),
            TestContext.Current.CancellationToken, preferReusableUploadConnection: true);

        Assert.True(result.Succeeded);
        Assert.Equal(2, clients.Count); // One rejected discovery, one pinned session.
        Assert.All(clients, client => Assert.True(client.UseTls));
        Assert.All(clients, client => Assert.Equal(1, client.Disposals));
        Assert.Equal(1, store.Writes);
        Assert.Equal(Operations().Select(x => x.RemotePath), paths);
    }

    [Theory]
    [InlineData("pin")]
    [InlineData("credential")]
    [InlineData("root")]
    public async Task ChangedTargetTrustOrCredentialBlocksTheRemainingReviewedRun(string change)
    {
        var profile = Profile(ServerTransportKind.Ftps) with { FtpsCertificateSha256 = FirstPin };
        var store = new Store(profile);
        var resolver = new Resolver();
        var paths = new List<string>();
        var clients = new List<Adapter>();
        var ftp = new FtpRemoteTransport(_ =>
        {
            var client = new Adapter(paths)
            {
                AfterUpload = () =>
                {
                    if (change == "pin") store.Profile = store.Profile with { FtpsCertificateSha256 = ReplacementPin };
                    else if (change == "credential") resolver.Credential = new("account", "rotated-synthetic");
                    else store.Profile = store.Profile with { RemoteRoot = "/other" };
                }
            };
            clients.Add(client);
            return client;
        }, resolver, store);
        var result = await new DeploymentExecutor(ftp).ExecuteAsync(profile, new(Operations(), false),
            TestContext.Current.CancellationToken, preferReusableUploadConnection: true);

        Assert.False(result.Succeeded);
        Assert.Single(clients);
        Assert.Single(paths);
        Assert.Equal(1, clients[0].Disposals);
        Assert.Equal([DeploymentItemStatus.Succeeded, DeploymentItemStatus.Failed, DeploymentItemStatus.Blocked],
            result.Items.Select(x => x.Status).ToArray());
        Assert.Contains("Review again", result.Items[2].Error!);
    }

    private static FtpsCertificateRejectedException Rejected(ServerProfile p) =>
        new(p.Host, p.Port, new FtpsCertificateCandidate(p.Host, p.Port, "CN=synthetic", "synthetic", "CA",
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), FirstPin,
            SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.NoError, true, false, true));

    private sealed class Resolver : IFtpCredentialResolver
    {
        public FtpCredential Credential { get; set; } = new("account", "synthetic");
        public int Calls { get; private set; }
        public ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Calls++; return ValueTask.FromResult(Credential); }
    }

    private sealed class Store(ServerProfile profile) : IServerProfileStore
    {
        public ServerProfile Profile { get; set; } = profile;
        public int Writes { get; private set; }
        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ServerProfile>>([Profile]);
        public Task UpsertAsync(ServerProfile value, CancellationToken token) { Profile = value; Writes++; return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Adapter(List<string> paths, Exception? connectError = null) : IFtpClientAdapter
    {
        public int Connects { get; private set; }
        public int Disposals { get; private set; }
        public bool UseTls { get; private set; }
        public Action? BeforeList { get; init; }
        public Action? BeforeUpload { get; init; }
        public Action? AfterUpload { get; init; }
        public Task ConnectAsync(string host, int port, FtpCredential credential, bool useTls, CancellationToken token)
        {
            Connects++;
            UseTls = useTls;
            if (connectError is not null) throw connectError;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<string>> ListAsync(string path, CancellationToken token)
        { BeforeList?.Invoke(); return Task.FromResult<IReadOnlyList<string>>([]); }
        public Task UploadAsync(string localPath, string remotePath, CancellationToken token)
        { BeforeUpload?.Invoke(); paths.Add(remotePath); AfterUpload?.Invoke(); return Task.CompletedTask; }
        public Task DeleteAsync(string path, CancellationToken token) => throw new NotSupportedException();
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
    }
}
