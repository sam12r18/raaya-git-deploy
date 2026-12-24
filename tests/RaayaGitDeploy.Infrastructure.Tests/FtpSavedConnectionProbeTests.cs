using FluentFTP.Exceptions;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpSavedConnectionProbeTests
{
    private static ServerProfile Profile() => ServerProfilePolicy.Create("target", "Target", "ftp.example.test", 21, "account", "/", "credential:target", ServerTransportKind.Ftps);
    [Fact]
    public async Task LoginSuccessAndRootFailureAreSeparateWithoutMutation()
    {
        var adapter = new Adapter(listError: new FtpCommandException("550", "synthetic secret/path"));
        var result = await new FtpRemoteTransport(_ => adapter, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Equal(FtpProbeStage.RootListing, result.Stage);
        Assert.Equal(FtpProbeFailure.PathRejected, result.Failure);
        Assert.Equal("550", result.ReplyCode);
        Assert.True(adapter.Connected);
        Assert.Equal(1, adapter.Lists);
        Assert.DoesNotContain("secret", result.ToString());
    }

    [Fact]
    public async Task FailedLoginIsNotRootFailureAndCleanupDoesNotMaskPrimaryError()
    {
        var adapter = new Adapter(connectError: new FtpAuthenticationException("530", "synthetic secret"), disposeError: new IOException("cleanup"));
        var result = await new FtpRemoteTransport(_ => adapter, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Equal(FtpProbeStage.ConnectAndLogin, result.Stage);
        Assert.Equal(FtpProbeFailure.LoginRejected, result.Failure);
        Assert.Equal("530", result.ReplyCode);
        Assert.Equal(0, adapter.Lists);
        Assert.DoesNotContain("secret", result.ToString());
    }

    [Fact]
    public async Task MissingCredentialIsReportedBeforeConnection()
    {
        var result = await new FtpRemoteTransport(_ => throw new Exception("client must not initialize"), new Resolver(new InvalidOperationException("synthetic secret"))).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Equal(FtpProbeStage.Credentials, result.Stage);
        Assert.Equal(FtpProbeFailure.CredentialUnavailable, result.Failure);
    }

    [Fact]
    public async Task WrappedDnsAndTlsErrorsAreDistinguished()
    {
        var dns = new Adapter(connectError: new FtpException("outer", new SocketException((int)SocketError.HostNotFound)));
        var result = await new FtpRemoteTransport(_ => dns, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.Equal(FtpProbeFailure.Dns, result.Failure);
        var tls = new Adapter(connectError: new FtpException("outer", new AuthenticationException("synthetic secret")));
        result = await new FtpRemoteTransport(_ => tls, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.Equal(FtpProbeFailure.Tls, result.Failure);
        Assert.Equal(RemoteTlsFailureReason.HandshakeUnknown, result.TlsReason);
    }

    [Fact]
    public async Task DataChannelErrorIsNotReportedAsInvalidPassword()
    {
        var adapter = new Adapter(listError: new FtpCommandException("425", "synthetic"));
        var result = await new FtpRemoteTransport(_ => adapter, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.Equal(FtpProbeStage.RootListing, result.Stage);
        Assert.Equal(FtpProbeFailure.DataChannel, result.Failure);
    }

    [Fact]
    public async Task EmptyAccessibleRootIsSuccessAndNeverWritesFiles()
    {
        var adapter = new Adapter();
        var result = await new FtpRemoteTransport(_ => adapter, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal(0, result.EntryCount);
        Assert.Equal(1, adapter.Lists);
    }

    [Fact]
    public async Task CancelledProbeDoesNotReportFailureOrSuccess()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FtpRemoteTransport(_ => new Adapter(), new Resolver()).ProbeSavedConnectionAsync(Profile(), cts.Token));
    }

    [Theory]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown)]
    [InlineData(X509ChainStatusFlags.OfflineRevocation | X509ChainStatusFlags.RevocationStatusUnknown)]
    [InlineData(X509ChainStatusFlags.NotSignatureValid)]
    public async Task RejectedCertificateProbeRetainsSpecificFlagsWithoutRawCertificateStrings(X509ChainStatusFlags flags)
    {
        var now = DateTimeOffset.UtcNow;
        var publicFingerprint = new string('A', 64);
        var candidate = new FtpsCertificateCandidate("ftp.example.test", 21, "CN=synthetic-secret", "synthetic-secret", "synthetic-secret", now.AddDays(-1), now.AddDays(1), publicFingerprint,
            SslPolicyErrors.RemoteCertificateChainErrors, flags, false, false, false);
        var adapter = new Adapter(connectError: new FtpsCertificateRejectedException(candidate.Host, candidate.Port, candidate));
        var result = await new FtpRemoteTransport(_ => adapter, new Resolver()).ProbeSavedConnectionAsync(Profile(), CancellationToken.None);
        Assert.Equal(FtpProbeFailure.Tls, result.Failure);
        Assert.Equal(FtpProbeStage.ConnectAndLogin, result.Stage);
        var report = result.ToString();
        Assert.Contains(flags.ToString(), report);
        Assert.Contains(publicFingerprint, report);
        Assert.DoesNotContain("synthetic-secret", report);
        Assert.Equal(0, adapter.Lists);
    }

    private sealed class Resolver(Exception? error = null) : IFtpCredentialResolver
    {
        public ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken ct) => error is null ? ValueTask.FromResult(new FtpCredential("account", "synthetic")) : ValueTask.FromException<FtpCredential>(error);
    }
    private sealed class Adapter(Exception? connectError = null, Exception? listError = null, Exception? disposeError = null) : IFtpClientAdapter
    {
        public bool Connected { get; private set; }
        public int Lists { get; private set; }
        public Task ConnectAsync(string host, int port, FtpCredential credential, bool useTls, CancellationToken ct)
        {
            Assert.True(useTls);
            if (connectError is not null) return Task.FromException(connectError);
            Connected = true; return Task.CompletedTask;
        }
        public Task<IReadOnlyList<string>> ListAsync(string path, CancellationToken ct)
        {
            Assert.True(Connected); Lists++; return listError is null ? Task.FromResult<IReadOnlyList<string>>([]) : Task.FromException<IReadOnlyList<string>>(listError);
        }
        public Task UploadAsync(string local, string remote, CancellationToken ct) => throw new Exception("Unexpected upload");
        public Task DeleteAsync(string remote, CancellationToken ct) => throw new Exception("Unexpected delete");
        public ValueTask DisposeAsync() => disposeError is null ? ValueTask.CompletedTask : ValueTask.FromException(disposeError);
    }
}
