using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpRemoteTransportTests
{
    [Fact]
    public async Task TestConnection_UsesPlainFtpForFtpProfile()
    {
        var adapter = new RecordingFtpClientAdapter();
        var transport = CreateTransport(adapter);
        var profile = CreateProfile(ServerTransportKind.Ftp);

        await transport.TestConnectionAsync(profile, CancellationToken.None);

        Assert.True(adapter.Connected);
        Assert.False(adapter.UseTls);
        Assert.Equal("example.test", adapter.Host);
        Assert.Equal(21, adapter.Port);
        Assert.True(adapter.Disposed);
        Assert.Equal("/public_html", adapter.ListedPath);
    }

    [Fact]
    public async Task TestConnection_EnablesTlsForFtpsProfile()
    {
        var adapter = new RecordingFtpClientAdapter();
        var transport = CreateTransport(adapter);
        var profile = CreateProfile(ServerTransportKind.Ftps);

        await transport.TestConnectionAsync(profile, CancellationToken.None);

        Assert.True(adapter.Connected);
        Assert.True(adapter.UseTls);
        Assert.Equal("deploy-user", adapter.Credential?.Username);
        Assert.Equal("secret", adapter.Credential?.Password);
    }

    [Fact]
    public async Task Upload_ConnectsAndDelegatesRemotePath()
    {
        var adapter = new RecordingFtpClientAdapter();
        var transport = CreateTransport(adapter);

        await transport.UploadAsync(
            CreateProfile(ServerTransportKind.Ftps),
            "local.zip",
            "/public_html/app.zip",
            CancellationToken.None);

        Assert.NotNull(adapter.Upload);
        Assert.Equal("local.zip", adapter.Upload.Value.Local);
        Assert.Equal("/public_html/app.zip", adapter.Upload.Value.Remote);
        Assert.True(adapter.Disposed);
    }

    [Fact]
    public async Task TestConnection_RejectsSftpProfileBeforeResolvingCredentials()
    {
        var resolver = new RecordingCredentialResolver();
        var transport = new FtpRemoteTransport(_ => new RecordingFtpClientAdapter(), resolver);
        var profile = new ServerProfile(
            "server-1",
            "SFTP",
            "example.test",
            22,
            "deploy-user",
            "/",
            ServerAuthenticationMode.SshKey,
            "key-ref",
            ServerTransportKind.Sftp);

        await Assert.ThrowsAsync<ArgumentException>(
            () => transport.TestConnectionAsync(profile, CancellationToken.None));

        Assert.False(resolver.Called);
    }

    [Fact]
    public async Task TestConnection_DisposesClientWhenConnectFails()
    {
        var adapter = new RecordingFtpClientAdapter { ConnectException = new InvalidOperationException("connect failed") };
        var transport = CreateTransport(adapter);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.TestConnectionAsync(CreateProfile(ServerTransportKind.Ftps), CancellationToken.None));

        Assert.True(adapter.Disposed);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("stale")]
    [InlineData("permission")]
    [InlineData("interrupted")]
    [InlineData("mismatch")]
    [InlineData("unchanged")]
    public async Task FtpsEditorSavesOnlyExactFreshBytesAndNeverRetries(string scenario)
    {
        var adapter=new RecordingFtpClientAdapter{EditorScenario=scenario};
        var transport=CreateTransport(adapter);
        var target=CreateProfile(ServerTransportKind.Ftps) with{UsesProjectDestination=true,FtpsCertificateSha256=new string('A',64)};
        var ct=TestContext.Current.CancellationToken;
        var original=System.Text.Encoding.UTF8.GetBytes("PASSWORD=old");
        var replacement=scenario=="unchanged"?original:System.Text.Encoding.UTF8.GetBytes("PASSWORD=new");
        var expected=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original));
        var revalidations=0;
        Task Revalidate(CancellationToken _){revalidations++;return Task.CompletedTask;}
        if(scenario is "success" or "unchanged")
        {
            var result=await transport.SaveEditorFileAsync(target,"/public_html/.env",expected,replacement,Revalidate,ct);
            Assert.Equal(scenario=="success"?RemoteEditorSaveState.Verified:RemoteEditorSaveState.Unchanged,result);
            Assert.Equal(replacement,adapter.EditorBytes);
        }
        else
        {
            var result=await Assert.ThrowsAsync<InvalidOperationException>(()=>transport.SaveEditorFileAsync(target,"/public_html/.env",expected,replacement,Revalidate,ct));
            Assert.DoesNotContain("synthetic-secret",result.ToString());
            if(scenario is "interrupted" or "mismatch")Assert.Contains("could not be confirmed",result.Message);
        }
        Assert.Equal(scenario is "success" or "interrupted" or "mismatch"?1:0,adapter.EditorWrites);
        Assert.Null(adapter.Upload);
        Assert.True(adapter.UseTls);
    }

    private static FtpRemoteTransport CreateTransport(RecordingFtpClientAdapter adapter) =>
        new(_ => adapter, new RecordingCredentialResolver());

    private static ServerProfile CreateProfile(ServerTransportKind transport) =>
        new(
            "server-1",
            transport == ServerTransportKind.Ftps ? "cPanel FTPS" : "cPanel FTP",
            "example.test",
            21,
            "deploy-user",
            "/public_html",
            ServerAuthenticationMode.ExternalCredentialReference,
            "credential-ref",
            transport);

    private sealed class RecordingCredentialResolver : IFtpCredentialResolver
    {
        public bool Called { get; private set; }

        public ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken cancellationToken)
        {
            Called = true;
            return ValueTask.FromResult(new FtpCredential("deploy-user", "secret"));
        }
    }

    private sealed class RecordingFtpClientAdapter : IFtpClientAdapter
    {
        public bool Connected { get; private set; }
        public bool UseTls { get; private set; }
        public bool Disposed { get; private set; }
        public string? Host { get; private set; }
        public int Port { get; private set; }
        public FtpCredential? Credential { get; private set; }
        public (string Local, string Remote)? Upload { get; private set; }
        public Exception? ConnectException { get; init; }
        public string? ListedPath { get; private set; }

        public Task ConnectAsync(string host, int port, FtpCredential credential, bool useTls, CancellationToken cancellationToken)
        {
            if (ConnectException is not null)
            {
                throw ConnectException;
            }

            Connected = true;
            Host = host;
            Port = port;
            Credential = credential;
            UseTls = useTls;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken)
        {
            ListedPath = remotePath;
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        public Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken)
        {
            Upload = (localPath, remotePath);
            return Task.CompletedTask;
        }

        public string? EditorScenario {get;init;}
        public byte[] EditorBytes=System.Text.Encoding.UTF8.GetBytes("PASSWORD=old");
        public int EditorWrites;
        public Task<RemoteFilePreview> ReadEditorFileAsync(string path,CancellationToken ct)
        {
            Assert.Equal("/public_html/.env",path);
            if(EditorScenario=="permission")return Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Unsupported));
            if(EditorScenario=="stale")return Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Content,System.Text.Encoding.UTF8.GetBytes("externally changed")));
            return Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Content,EditorBytes.ToArray()));
        }
        public Task OverwriteEditorFileAsync(string path,byte[] content,CancellationToken ct)
        {
            Assert.Equal("/public_html/.env",path);
            EditorWrites++;
            if(EditorScenario=="interrupted")throw new IOException("synthetic-secret");
            if(EditorScenario!="mismatch")EditorBytes=content.ToArray();
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
