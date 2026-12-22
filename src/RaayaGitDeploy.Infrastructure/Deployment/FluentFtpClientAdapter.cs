using FluentFTP;
using System.Security.Authentication;
using System.Security.Cryptography;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>
/// FluentFTP-backed Desktop/agent adapter. FTPS is explicit TLS and certificate validation is fail-closed.
/// </summary>
public sealed class FluentFtpClientAdapter(string? verifiedCertificateSha256 = null) : IFtpClientAdapter
{
    private AsyncFtpClient? _client;
    private readonly string? _verifiedCertificateSha256 = ServerProfilePolicy.NormalizeFtpsCertificateSha256(verifiedCertificateSha256);
    private string? _certificateFailure;

    public async Task ConnectAsync(
        string host,
        int port,
        FtpCredential credential,
        bool useTls,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!useTls && _verifiedCertificateSha256 is not null)
            throw new InvalidOperationException("A verified FTPS certificate cannot be used with an unencrypted connection.");

        if (_client is not null)
        {
            throw new InvalidOperationException("FTP client is already connected or initialized.");
        }

        var client = new AsyncFtpClient(host, credential.Username, credential.Password, port);
        client.Config.EncryptionMode = useTls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None;
        client.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
        client.Config.ValidateAnyCertificate = false;
        client.Config.DataConnectionEncryption = useTls;

        if (useTls)
        {
            client.ValidateCertificate += (_, args) =>
            {
                args.Accept = false;
                try
                {
                    if (FtpsCertificateTrust.Accepts(args.Certificate, args.PolicyErrors, _verifiedCertificateSha256))
                    {
                        args.Accept = true;
                        _certificateFailure = null;
                        return;
                    }

                    var presented = args.Certificate?.GetCertHashString(HashAlgorithmName.SHA256) ?? "(no certificate)";
                    _certificateFailure = $"FTPS rejected the certificate for {host}:{port}. TLS validation: {args.PolicyErrors}. Presented SHA-256: {presented}. " +
                        (_verifiedCertificateSha256 is null
                            ? "Use the hosting provider's certificate hostname, or independently verify this fingerprint before entering it in the target."
                            : "The configured verified fingerprint or certificate validity check failed. Verify the replacement certificate before updating the target.");
                }
                catch (CryptographicException)
                {
                    _certificateFailure = $"FTPS could not read the certificate for {host}:{port}. Check the server certificate with your hosting provider.";
                }
            };
        }

        try
        {
            await client.Connect(cancellationToken).ConfigureAwait(false);
            _client = client;
        }
        catch (Exception ex)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            if (_certificateFailure is not null && ex is not OperationCanceledException)
                throw new AuthenticationException(_certificateFailure, ex);
            throw;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken)
    {
        var client = GetConnectedClient();
        var items = await WithCertificateDiagnosticsAsync(() => client.GetListing(remotePath, cancellationToken)).ConfigureAwait(false);
        return items.Select(item => item.FullName).ToArray();
    }

    public async Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken)
    {
        var client = GetConnectedClient();
        var status = await WithCertificateDiagnosticsAsync(() => client.UploadFile(
            localPath,
            remotePath,
            FtpRemoteExists.Overwrite,
            createRemoteDir: true,
            token: cancellationToken)).ConfigureAwait(false);

        if (status == FtpStatus.Failed)
        {
            throw new IOException($"FTP upload failed for remote path '{remotePath}'.");
        }
    }

    public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
    {
        return WithCertificateDiagnosticsAsync(async () =>
        {
            await GetConnectedClient().DeleteFile(remotePath, cancellationToken).ConfigureAwait(false);
            return true;
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is null)
        {
            return;
        }

        var client = _client;
        _client = null;
        await client.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<T> WithCertificateDiagnosticsAsync<T>(Func<Task<T>> action)
    {
        _certificateFailure = null;
        T result;
        try { result = await action().ConfigureAwait(false); }
        catch (Exception ex) when (_certificateFailure is not null && ex is not OperationCanceledException)
        {
            throw new AuthenticationException(_certificateFailure, ex);
        }
        if (_certificateFailure is not null) throw new AuthenticationException(_certificateFailure);
        return result;
    }

    private AsyncFtpClient GetConnectedClient()
    {
        return _client is { IsConnected: true }
            ? _client
            : throw new InvalidOperationException("FTP client is not connected.");
    }
}
