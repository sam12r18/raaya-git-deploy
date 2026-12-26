using RaayaGitDeploy.Core.Deployment;
using System.Security.Cryptography;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>
/// Resolves Desktop/agent-only FTP credentials. Raw secrets never enter the shared deployment plan/history contracts.
/// </summary>
public interface IFtpCredentialResolver
{
    ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken cancellationToken);
}

public sealed record FtpCredential(string Username, string Password);

/// <summary>
/// Adapter boundary for the concrete FTP/FTPS library. FTPS certificate validation must remain enabled by the adapter.
/// </summary>
public interface IFtpClientAdapter : IAsyncDisposable
{
    Task ConnectAsync(
        string host,
        int port,
        FtpCredential credential,
        bool useTls,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListDirectoriesAsync(string remotePath,CancellationToken cancellationToken) =>
        throw new NotSupportedException("Typed folder listing is not available for this adapter.");
    Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken);
    Task UploadWithProgressAsync(string localPath, string remotePath, IProgress<TransferByteProgress> progress, CancellationToken cancellationToken) =>
        UploadAsync(localPath, remotePath, cancellationToken);
    Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(string directory,CancellationToken ct)=>
        throw new NotSupportedException("Verified editor listing unavailable.");
    Task<RemoteFilePreview> ReadEditorFileAsync(string path,CancellationToken ct)=>
        Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Unsupported));
    Task OverwriteEditorFileAsync(string path,byte[] content,CancellationToken ct)=>
        throw new NotSupportedException("A direct editor overwrite is not supported by this adapter.");
    Task<RemoteFilePreview> ReadFilePreviewAsync(string remotePath,CancellationToken ct) =>
        Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Unsupported));
    Task<RemoteBlobRead> ReadBlobAsync(string remotePath,long expectedSize,CancellationToken ct) =>
        Task.FromResult(new RemoteBlobRead(RemoteBlobReadKind.Unknown,null));
    Task DeleteAsync(string remotePath, CancellationToken cancellationToken);
}

/// <summary>
/// FTP/FTPS transport kept entirely at the Desktop/agent infrastructure boundary.
/// </summary>
public sealed class FtpRemoteTransport : IRemoteTransport, IRemoteBlobReader, IRemoteFolderBrowser, IRemoteFilePreviewReader, IRemoteProjectFileEditorTransport
{
    private readonly Func<ServerProfile, IFtpClientAdapter> _clientFactory;
    private readonly IFtpCredentialResolver _credentialResolver;
    private readonly IServerProfileStore? _profileStore;
    private readonly SemaphoreSlim _firstUseGate = new(1, 1);

    public FtpRemoteTransport(
        Func<ServerProfile, IFtpClientAdapter> clientFactory,
        IFtpCredentialResolver credentialResolver,
        IServerProfileStore? profileStore = null)
    {
        _profileStore = profileStore;
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _credentialResolver = credentialResolver ?? throw new ArgumentNullException(nameof(credentialResolver));
    }

    public async Task TestConnectionAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        // A stale editor must not accidentally re-enter first-use trust for an
        // existing saved target that was pinned by an earlier deployment.
        if (profile.Transport == ServerTransportKind.Ftps && profile.FtpsCertificateSha256 is null && _profileStore is not null)
        {
            var saved = (await _profileStore.LoadAsync(cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(candidate => candidate.Id == profile.Id &&
                    ServerProfilePolicy.HasSameConnection(candidate, profile.Host, profile.Port, profile.Username, profile.Transport));
            if (saved?.FtpsCertificateSha256 is { } savedPin)
                profile = profile with { FtpsCertificateSha256 = savedPin, FtpsCertificateAutoPinned = saved.FtpsCertificateAutoPinned };
        }
        await using var client = await ConnectAsync(profile, cancellationToken).ConfigureAwait(false);
        // Validate that the selected deployment root is accessible, not just the login.
        await client.ListAsync(profile.RemoteRoot, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Test the saved target with the same strict connection policy as transfers; no file changes.</summary>
    public async Task<FtpConnectionProbeResult> ProbeSavedConnectionAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        var stage = FtpProbeStage.SavedProfile;
        IFtpClientAdapter? client = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            client = await ConnectForSavedProfileAsync(profile, cancellationToken, value => stage = value).ConfigureAwait(false);
            stage = FtpProbeStage.RootListing;
            var entries = await client.ListAsync(profile.RemoteRoot, cancellationToken).ConfigureAwait(false);
            stage = FtpProbeStage.Cleanup;
            await client.DisposeAsync().ConfigureAwait(false);
            client = null;
            return new(true, FtpProbeStage.Complete, FtpProbeFailure.None, entries.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { return FtpConnectionProbeResult.FromException(stage, ex); }
        finally
        {
            if (client is not null)
                try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* Preserve primary failure. */ }
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(
        ServerProfile profile,
        string remotePath,
        CancellationToken cancellationToken)
    {
        await using var client = await ConnectForSavedProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        return await client.ListAsync(remotePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListDirectoriesAsync(ServerProfile profile,string remotePath,CancellationToken cancellationToken)
    {
        remotePath=DeploymentPathMappings.RemoteDirectory(remotePath);
        await using var client=await ConnectForSavedProfileAsync(profile,cancellationToken).ConfigureAwait(false);
        return (await client.ListDirectoriesAsync(remotePath,cancellationToken).ConfigureAwait(false))
            .Where(MappingFolderPaths.IsSafeChild).ToArray();
    }

    public async Task UploadAsync(
        ServerProfile profile,
        string localPath,
        string remotePath,
        CancellationToken cancellationToken)
    {
        await using var client = await ConnectForSavedProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        await client.UploadAsync(localPath, remotePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task UploadWithProgressAsync(ServerProfile profile, string localPath, string remotePath,
        IProgress<TransferByteProgress> progress, CancellationToken cancellationToken)
    {
        await using var client = await ConnectForSavedProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        await client.UploadWithProgressAsync(localPath, remotePath, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Open a private connection for one reviewed, sequential upload-only run.</summary>
    public async Task<IRemoteUploadSession?> OpenUploadSessionAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        ServerProfile? connectedProfile = null;
        FtpCredential? connectedCredential = null;
        var client = await ConnectForSavedProfileAsync(profile, cancellationToken, onConnected: (effective, credential) =>
        {
            connectedProfile = effective;
            connectedCredential = credential;
        }).ConfigureAwait(false);
        try
        {
            return new FtpUploadSession(this, client,
                connectedProfile ?? throw new InvalidOperationException("FTP connected profile unavailable."),
                connectedCredential ?? throw new InvalidOperationException("FTP connected credential unavailable."));
        }
        catch
        {
            try { await client.DisposeAsync().ConfigureAwait(false); } catch { }
            throw;
        }
    }

    private sealed class FtpUploadSession(
        FtpRemoteTransport owner, IFtpClientAdapter client, ServerProfile effective, FtpCredential connectedCredential)
        : IRemoteUploadSession
    {
        private bool _faulted;
        private bool _disposed;
        private int _inUse;

        public async Task UploadAsync(string localPath, string remotePath, IProgress<TransferByteProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (_disposed || _faulted || Interlocked.CompareExchange(ref _inUse, 1, 0) != 0)
                throw new InvalidOperationException("This reviewed FTP upload connection is no longer available for a file.");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Recheck the exact saved target, credentials and trust policy
                // before each mutation, without reauthenticating the connection.
                if (owner._profileStore is not null)
                {
                    ServerProfile current;
                    try { current = await owner.ReadExactSavedTargetAsync(effective, cancellationToken).ConfigureAwait(false); }
                    catch (InvalidOperationException exception)
                    { throw new RemoteUploadSessionInvalidatedException(exception.Message, exception); }
                    if (effective.Transport == ServerTransportKind.Ftps &&
                        (!string.Equals(effective.FtpsCertificateSha256, current.FtpsCertificateSha256, StringComparison.OrdinalIgnoreCase) ||
                            effective.FtpsCertificateAutoPinned != current.FtpsCertificateAutoPinned))
                        throw new RemoteUploadSessionInvalidatedException("The saved FTPS certificate setting changed. Review the target and run Dry Run again.");
                }
                var credential = await owner._credentialResolver.ResolveAsync(effective, cancellationToken).ConfigureAwait(false);
                if (credential != connectedCredential)
                    throw new RemoteUploadSessionInvalidatedException("The saved FTP credential changed. Review the target and run Dry Run again.");
                cancellationToken.ThrowIfCancellationRequested();
                if (progress is null)
                    await client.UploadAsync(localPath, remotePath, cancellationToken).ConfigureAwait(false);
                else
                    await client.UploadWithProgressAsync(localPath, remotePath, progress, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _faulted = true;
                throw;
            }
            finally { Interlocked.Exchange(ref _inUse, 0); }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile profile,string directory,CancellationToken ct)
    {
        directory=RemoteEditorPaths.RequireDirectory(profile,directory);
        if(profile.Transport!=ServerTransportKind.Ftps)throw new InvalidOperationException("Unencrypted FTP is not allowed in the remote editor.");
        await using var client=await ConnectForSavedProfileAsync(profile,ct).ConfigureAwait(false);
        return await client.ListEditorEntriesAsync(directory,ct).ConfigureAwait(false);
    }
    public async Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile profile,string path,CancellationToken ct)
    {
        path=RemoteEditorPaths.RequireFile(profile,path);
        if(profile.Transport!=ServerTransportKind.Ftps)throw new InvalidOperationException("Unencrypted FTP is not allowed in the remote editor.");
        await using var client=await ConnectForSavedProfileAsync(profile,ct).ConfigureAwait(false);
        return await client.ReadEditorFileAsync(path,ct).ConfigureAwait(false);
    }
    public async Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile profile,string file,string expectedSha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)
    {
        file=RemoteEditorPaths.RequireFile(profile,file);
        if(profile.Transport!=ServerTransportKind.Ftps)throw new InvalidOperationException("Unencrypted FTP is not allowed in the remote editor.");
        if(bytes.Length>BoundedFilePreview.Limit)throw new InvalidOperationException("The remote regular file is unavailable or too large.");
        var wanted=Convert.ToHexString(SHA256.HashData(bytes));
        var writeStarted=false;
        try
        {
            await using var client=await ConnectForSavedProfileAsync(profile,ct).ConfigureAwait(false);
            async Task<string> SnapshotAsync()
            {
                var preview=await client.ReadEditorFileAsync(file,ct).ConfigureAwait(false);
                try
                {
                    if(preview.Kind!=RemoteFilePreviewKind.Content||preview.Bytes is null||preview.Bytes.Length>BoundedFilePreview.Limit)
                        throw new InvalidOperationException("The current remote bytes could not be verified.");
                    return Convert.ToHexString(SHA256.HashData(preview.Bytes));
                }
                finally{if(preview.Bytes is not null)CryptographicOperations.ZeroMemory(preview.Bytes);}
            }
            await revalidate(ct).ConfigureAwait(false);
            if(await SnapshotAsync().ConfigureAwait(false)!=expectedSha)
                throw new InvalidOperationException("The host file has changed since it was opened. Reopen and compare; nothing was saved.");
            if(wanted==expectedSha)return RemoteEditorSaveState.Unchanged;
            await revalidate(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            // The final STOR is in-place and non-atomic. Never delete, create a directory, or retry.
            writeStarted=true;
            await client.OverwriteEditorFileAsync(file,bytes,ct).ConfigureAwait(false);
            if(await SnapshotAsync().ConfigureAwait(false)!=wanted)
                throw new InvalidOperationException("Remote bytes did not match.");
            await revalidate(ct).ConfigureAwait(false);
            return RemoteEditorSaveState.Verified;
        }
        catch(Exception) when(writeStarted)
        {
            // Cancellation/disconnect/readback failure may have changed the target; never claim unchanged.
            throw new InvalidOperationException("Direct FTPS overwrite or readback could not be confirmed. The destination may be incomplete or damaged. Reopen and inspect the remote file before retrying; no automatic retry was attempted.");
        }
    }

    public async Task<RemoteFilePreview> ReadFilePreviewAsync(ServerProfile profile,string path,CancellationToken ct)
    {
        await using var client=await ConnectForSavedProfileAsync(profile,ct).ConfigureAwait(false);
        return await client.ReadFilePreviewAsync(path,ct).ConfigureAwait(false);
    }

    public async Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)
    {
        await using var client=await ConnectForSavedProfileAsync(profile,ct).ConfigureAwait(false);
        return await client.ReadBlobAsync(path,expectedSize,ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(
        ServerProfile profile,
        string remotePath,
        CancellationToken cancellationToken)
    {
        await using var client = await ConnectForSavedProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        await client.DeleteAsync(remotePath, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IFtpClientAdapter> ConnectForSavedProfileAsync(ServerProfile profile, CancellationToken cancellationToken,
        Action<FtpProbeStage>? onStage = null, Action<ServerProfile, FtpCredential>? onConnected = null)
    {
        if (profile.Transport != ServerTransportKind.Ftps || _profileStore is null)
            return await ConnectAsync(profile, cancellationToken, onStage, onConnected).ConfigureAwait(false);

        // Serialized first-use decision: concurrent operations cannot race and
        // each trust a different certificate for the same saved destination.
        await _firstUseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var saved = await ReadExactSavedTargetAsync(profile, cancellationToken).ConfigureAwait(false);
            if (profile.FtpsCertificateSha256 is not null &&
                !string.Equals(profile.FtpsCertificateSha256, saved.FtpsCertificateSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The saved FTPS certificate setting changed. Review the target and run Dry Run again.");
            var effective = profile with { FtpsCertificateSha256 = saved.FtpsCertificateSha256, FtpsCertificateAutoPinned = saved.FtpsCertificateAutoPinned };
            try { return await ConnectAsync(effective, cancellationToken, onStage, onConnected).ConfigureAwait(false); }
            catch (FtpsCertificateRejectedException ex) when (effective.FtpsCertificateSha256 is null && ex.Candidate is { CanAutoPin: true })
            {
                var presented = ex.Candidate!;
                if (!string.Equals(presented.Host, effective.Host, StringComparison.OrdinalIgnoreCase) || presented.Port != effective.Port)
                    throw;
                var pinned = effective with { FtpsCertificateSha256 = presented.Sha256, FtpsCertificateAutoPinned = true };
                var client = await ConnectAsync(pinned, cancellationToken, onStage, onConnected).ConfigureAwait(false);
                try
                {
                    // Confirm the remote root and TLS-protected data path before
                    // persisting the pin or allowing any remote mutation.
                    onStage?.Invoke(FtpProbeStage.RootListing);
                    await client.ListAsync(pinned.RemoteRoot, cancellationToken).ConfigureAwait(false);
                    onStage?.Invoke(FtpProbeStage.SavedProfile);
                    var latest = await ReadExactSavedTargetAsync(effective, cancellationToken).ConfigureAwait(false);
                    if (latest.FtpsCertificateSha256 is null)
                        await _profileStore.UpsertAsync(latest with { FtpsCertificateSha256 = presented.Sha256, FtpsCertificateAutoPinned = true }, cancellationToken).ConfigureAwait(false);
                    else if (!string.Equals(latest.FtpsCertificateSha256, presented.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A different certificate was already saved for this FTPS target. Connection blocked.");
                    return client;
                }
                catch
                {
                    try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* Preserve primary failure. */ }
                    throw;
                }
            }
        }
        finally { _firstUseGate.Release(); }
    }

    private async Task<ServerProfile> ReadExactSavedTargetAsync(ServerProfile expected, CancellationToken cancellationToken)
    {
        var current = (await _profileStore!.LoadAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(profile => profile.Id == expected.Id);
        if (current is null || current.UsesProjectDestination || current.KeyReference != expected.KeyReference ||
            current.AuthenticationMode != expected.AuthenticationMode ||
            (expected.UsesProjectDestination
                ? !ServerProfilePolicy.HasSameConnection(current,expected.Host,expected.Port,expected.Username,expected.Transport)
                : ServerTargetIdentity.Fingerprint(current) != ServerTargetIdentity.Fingerprint(expected)))
            throw new InvalidOperationException("The saved FTPS target changed or is no longer available. Save the target and run Dry Run again.");
        return current;
    }

    private async Task<IFtpClientAdapter> ConnectAsync(
        ServerProfile profile,
        CancellationToken cancellationToken,
        Action<FtpProbeStage>? onStage = null,
        Action<ServerProfile, FtpCredential>? onConnected = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        if (profile.Transport is not (ServerTransportKind.Ftp or ServerTransportKind.Ftps))
        {
            throw new ArgumentException("FTP transport only accepts FTP or FTPS server profiles.", nameof(profile));
        }

        if (profile.AuthenticationMode != ServerAuthenticationMode.ExternalCredentialReference)
        {
            throw new InvalidOperationException("FTP/FTPS requires an external Desktop/agent credential reference.");
        }

        onStage?.Invoke(FtpProbeStage.Credentials);
        var credential = await _credentialResolver.ResolveAsync(profile, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(credential.Username) || string.IsNullOrEmpty(credential.Password))
        {
            throw new InvalidOperationException("The referenced FTP credential is incomplete.");
        }

        onStage?.Invoke(FtpProbeStage.ConnectAndLogin);
        var client = _clientFactory(profile)
            ?? throw new InvalidOperationException("FTP client factory returned no client.");

        try
        {
            await client.ConnectAsync(
                profile.Host,
                profile.Port,
                credential,
                useTls: profile.Transport == ServerTransportKind.Ftps,
                cancellationToken).ConfigureAwait(false);
            onConnected?.Invoke(profile, credential);
            return client;
        }
        catch
        {
            try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* Preserve primary failure. */ }
            throw;
        }
    }
}

