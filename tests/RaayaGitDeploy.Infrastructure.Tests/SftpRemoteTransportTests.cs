using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class SftpRemoteTransportTests
{
    [Fact]
    public async Task TestConnection_requires_host_key_verification_before_connect_succeeds()
    {
        var client = new FakeSftpClient { PresentedHostKey = "SHA256:server-key" };
        var transport = new SftpRemoteTransport(
            _ => client,
            new FixedHostKeyVerifier("SHA256:trusted-key"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.TestConnectionAsync(Profile(), CancellationToken.None));

        Assert.Contains("host key", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(client.ConnectionAccepted);
    }

    [Fact]
    public async Task TestConnection_accepts_matching_host_key_and_disconnects()
    {
        var client = new FakeSftpClient { PresentedHostKey = "SHA256:trusted-key" };
        var transport = new SftpRemoteTransport(
            _ => client,
            new FixedHostKeyVerifier("SHA256:trusted-key"));

        await transport.TestConnectionAsync(Profile(), CancellationToken.None);

        Assert.True(client.ConnectionAccepted);
        Assert.True(client.Disposed);
    }

    [Fact]
    public async Task Upload_and_delete_delegate_only_after_verified_connection()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var client = new FakeSftpClient { PresentedHostKey = "SHA256:trusted-key" };
            var transport = new SftpRemoteTransport(
                _ => client,
                new FixedHostKeyVerifier("SHA256:trusted-key"));

            await transport.UploadAsync(Profile(), tempFile, "/srv/app/file.txt", CancellationToken.None);
            await transport.DeleteAsync(Profile(), "/srv/app/old.txt", CancellationToken.None);

            Assert.Equal((tempFile, "/srv/app/file.txt"), client.Uploaded);
            Assert.Equal("/srv/app/old.txt", client.DeletedPath);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task RemoteReadRequiresVerifiedHostAndDoesNotMutate()
    {
        var client=new FakeSftpClient {PresentedHostKey="SHA256:trusted-key"};
        var transport=new SftpRemoteTransport(_=>client,new FixedHostKeyVerifier("SHA256:trusted-key"));
        var result=await transport.ReadBlobAsync(Profile(),"/srv/app/file.txt",3,CancellationToken.None);
        Assert.Equal(RemoteBlobReadKind.Content,result.Kind);
        Assert.Equal(new byte[]{1,2,3},result.Bytes);
        Assert.True(client.ConnectionAccepted);
        Assert.True(client.Disposed);
        Assert.Null(client.Uploaded);
        Assert.Null(client.DeletedPath);
        var wrong=new FakeSftpClient {PresentedHostKey="SHA256:changed-key"};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new SftpRemoteTransport(_=>wrong,new FixedHostKeyVerifier("SHA256:trusted-key"))
            .ReadBlobAsync(Profile(),"/srv/app/file.txt",3,CancellationToken.None));
        Assert.False(wrong.Read);
    }

    [Fact]
    public async Task AsyncCredentialFactoryDoesNotConnectWhenResolutionFails()
    {
        var profile=ServerProfilePolicy.Create("p","Synthetic","example.test",22,"user","/","ssh-password:"+Guid.NewGuid().ToString("N"),ServerTransportKind.Sftp,
            authentication:ServerAuthenticationMode.SshPassword,sshHostKeySha256:Convert.ToBase64String(new byte[32]));
        Assert.Throws<InvalidOperationException>(()=>new SshNetSftpClientAdapter(profile));
        await using var adapter=new SshNetSftpClientAdapter(profile,"Synthetic-only");
        // Constructing the actual SSH.NET password adapter never opens a socket.
        var calls=0;
        var transport=new SftpRemoteTransport((_,_)=>{calls++;return ValueTask.FromException<ISftpClientAdapter>(new InvalidOperationException("Credential unavailable."));},new FixedHostKeyVerifier("trusted"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>transport.TestConnectionAsync(profile,CancellationToken.None));
        Assert.Equal(1,calls);
    }

    [Fact]
    public async Task FolderBrowserUsesAsyncCredentialFactoryAndVerifiedConnectionWithoutMutation()
    {
        var client = new FakeSftpClient { PresentedHostKey = "trusted" };
        var calls = 0;
        var transport = new SftpRemoteTransport((_,_) =>
        {
            calls++;
            return ValueTask.FromResult<ISftpClientAdapter>(client);
        }, new FixedHostKeyVerifier("trusted"));
        IRemoteFolderBrowser browser = new RemoteTransportRouter(
            new Dictionary<ServerTransportKind,IRemoteTransport> { [ServerTransportKind.Sftp] = transport });

        var folders = await browser.ListDirectoriesAsync(Profile(), "/srv/app", CancellationToken.None);

        Assert.Equal(new[] { "public" }, folders);
        Assert.Equal(1, calls);
        Assert.True(client.ConnectionAccepted);
        Assert.True(client.Disposed);
        Assert.Equal("/srv/app", client.DirectoryListed);
        Assert.Null(client.Uploaded);
        Assert.Null(client.DeletedPath);
        var wrong = new FakeSftpClient { PresentedHostKey = "changed" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SftpRemoteTransport(
            (_,_) => ValueTask.FromResult<ISftpClientAdapter>(wrong), new FixedHostKeyVerifier("trusted"))
            .ListDirectoriesAsync(Profile(), "/srv/app", CancellationToken.None));
        Assert.Null(wrong.DirectoryListed);
    }

    [Fact]
    public async Task HostEditorKeyAuthenticationNeverEnrollsDuringAnEditorConnection()
    {
        var ct=TestContext.Current.CancellationToken;
        var profile=Profile() with{UsesProjectDestination=true};
        var verifier=new EditorVerifier();
        var client=new FakeSftpClient{PresentedHostKey="trusted"};
        var calls=0;
        var transport=new SftpRemoteTransport(_=>{calls++;return client;},verifier);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>transport.ListEditorEntriesAsync(profile,"/srv/app",ct));
        Assert.Equal(0,calls);
        verifier.Known=true;
        verifier.StillMatches=false; // the previously known key changed before connection
        await Assert.ThrowsAsync<InvalidOperationException>(()=>transport.ListEditorEntriesAsync(profile,"/srv/app",ct));
        Assert.Equal(1,verifier.StrictChecks);
        Assert.Equal(0,verifier.EnrollCalls);
        Assert.Null(client.DirectoryListed);
        verifier.StillMatches=true;
        var entries=await transport.ListEditorEntriesAsync(profile,"/srv/app",ct);
        Assert.Equal("index.php",Assert.Single(entries).Name);
        Assert.Equal(2,verifier.StrictChecks);
        Assert.Equal(0,verifier.EnrollCalls);
        Assert.Null(client.Uploaded);Assert.Null(client.DeletedPath);
    }

    private sealed class EditorVerifier:IHostKeyVerifier
    {
        public bool Known;public bool StillMatches;public int EnrollCalls;public int StrictChecks;
        public bool HasPreviouslyVerifiedKey(ServerProfile profile)=>Known;
        public bool VerifyPreviouslyKnown(ServerProfile profile,string fingerprint){StrictChecks++;return StillMatches&&fingerprint=="trusted";}
        public bool Verify(ServerProfile profile,string fingerprint){EnrollCalls++;return true;}
    }

    private static ServerProfile Profile() => new(
        "prod", "Production", "example.test", 22, "deploy", "/srv/app",
        ServerAuthenticationMode.SshKey, "keys/prod");

    private sealed class FixedHostKeyVerifier(string trustedFingerprint) : IHostKeyVerifier
    {
        public bool Verify(ServerProfile profile, string fingerprint) =>
            string.Equals(fingerprint, trustedFingerprint, StringComparison.Ordinal);
    }

    private sealed class FakeSftpClient : ISftpClientAdapter
    {
        public string PresentedHostKey { get; init; } = string.Empty;
        public bool ConnectionAccepted { get; private set; }
        public bool Disposed { get; private set; }
        public (string Local, string Remote)? Uploaded { get; private set; }
        public string? DeletedPath { get; private set; }
        public bool Read {get;private set;}
        public string? DirectoryListed { get; private set; }
        public Task<RemoteBlobRead> ReadBlobAsync(string remotePath,long expectedSize,CancellationToken ct)
        {
            Assert.True(ConnectionAccepted);
            Read=true;
            return Task.FromResult(new RemoteBlobRead(RemoteBlobReadKind.Content,[1,2,3]));
        }

        public Task ConnectAsync(Func<string, bool> verifyHostKey, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConnectionAccepted = verifyHostKey(PresentedHostKey);
            if (!ConnectionAccepted)
            {
                throw new InvalidOperationException("Host key verification failed.");
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(string path,CancellationToken ct)
        {
            Assert.True(ConnectionAccepted);DirectoryListed=path;
            return Task.FromResult<IReadOnlyList<RemoteEditorEntry>>([new("index.php",RemoteEditorEntryKind.File)]);
        }

        public Task<IReadOnlyList<string>> ListDirectoriesAsync(string remotePath,CancellationToken cancellationToken)
        {
            Assert.True(ConnectionAccepted);
            DirectoryListed=remotePath;
            return Task.FromResult<IReadOnlyList<string>>(new[] { "public", "..", "bad/path" });
        }

        public Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken)
        {
            Uploaded = (localPath, remotePath);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
        {
            DeletedPath = remotePath;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
