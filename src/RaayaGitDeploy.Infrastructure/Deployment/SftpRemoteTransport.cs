using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

public interface IHostKeyVerifier
{
    bool Verify(ServerProfile profile, string fingerprint);
    bool HasPreviouslyVerifiedKey(ServerProfile profile)=>false;
    bool VerifyPreviouslyKnown(ServerProfile profile,string fingerprint)=>false;
}

public interface ISftpClientAdapter : IAsyncDisposable
{
    Task ConnectAsync(Func<string, bool> verifyHostKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListDirectoriesAsync(string remotePath,CancellationToken cancellationToken) =>
        throw new NotSupportedException("Typed folder listing is not available for this adapter.");
    Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken);
    Task DeleteAsync(string remotePath, CancellationToken cancellationToken);
    Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(string path,CancellationToken ct)=>
        throw new NotSupportedException("Verified editor listing unavailable.");
    Task<RemoteFilePreview> ReadEditorFileAsync(string path,CancellationToken ct)=>
        Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Unsupported));
    Task<RemoteEditorSaveState> SaveEditorFileAsync(string path,string expectedSha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)=>
        throw new NotSupportedException("Atomic editor replacement unavailable.");
    Task<RemoteFilePreview> ReadFilePreviewAsync(string remotePath,CancellationToken ct) =>
        Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Unsupported));
    Task<RemoteBlobRead> ReadBlobAsync(string remotePath,long expectedSize,CancellationToken ct)=>
        Task.FromResult(new RemoteBlobRead(RemoteBlobReadKind.Unknown,null));
}

public sealed class SftpRemoteTransport : IRemoteTransport, IRemoteBlobReader, IRemoteFolderBrowser, IRemoteFilePreviewReader, IRemoteProjectFileEditorTransport
{
    private readonly Func<ServerProfile,CancellationToken,ValueTask<ISftpClientAdapter>> _clientFactory;
    private readonly IHostKeyVerifier _hostKeyVerifier;

    public SftpRemoteTransport(
        Func<ServerProfile, ISftpClientAdapter> clientFactory,
        IHostKeyVerifier hostKeyVerifier)
    {
        ArgumentNullException.ThrowIfNull(clientFactory);
        _clientFactory = (profile,_)=>ValueTask.FromResult(clientFactory(profile));
        _hostKeyVerifier = hostKeyVerifier ?? throw new ArgumentNullException(nameof(hostKeyVerifier));
    }

    public SftpRemoteTransport(Func<ServerProfile,CancellationToken,ValueTask<ISftpClientAdapter>> clientFactory,IHostKeyVerifier hostKeyVerifier)
    {
        _clientFactory=clientFactory??throw new ArgumentNullException(nameof(clientFactory));
        _hostKeyVerifier=hostKeyVerifier??throw new ArgumentNullException(nameof(hostKeyVerifier));
    }

    public async Task TestConnectionAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        await using var client = await ConnectVerifiedAsync(profile, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListAsync(
        ServerProfile profile,
        string remotePath,
        CancellationToken cancellationToken)
    {
        await using var client = await ConnectVerifiedAsync(profile, cancellationToken).ConfigureAwait(false);
        return await client.ListAsync(remotePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListDirectoriesAsync(ServerProfile profile,string remotePath,CancellationToken cancellationToken)
    {
        remotePath=DeploymentPathMappings.RemoteDirectory(remotePath);
        await using var client=await ConnectVerifiedAsync(profile,cancellationToken).ConfigureAwait(false);
        return (await client.ListDirectoriesAsync(remotePath,cancellationToken).ConfigureAwait(false))
            .Where(MappingFolderPaths.IsSafeChild).ToArray();
    }

    public async Task UploadAsync(
        ServerProfile profile,
        string localPath,
        string remotePath,
        CancellationToken cancellationToken)
    {
        await using var client = await ConnectVerifiedAsync(profile, cancellationToken).ConfigureAwait(false);
        await client.UploadAsync(localPath, remotePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(
        ServerProfile profile,
        string remotePath,
        CancellationToken cancellationToken)
    {
        await using var client = await ConnectVerifiedAsync(profile, cancellationToken).ConfigureAwait(false);
        await client.DeleteAsync(remotePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RemoteFilePreview> ReadFilePreviewAsync(ServerProfile profile,string path,CancellationToken ct)
    {
        await using var client=await ConnectVerifiedAsync(profile,ct).ConfigureAwait(false);
        return await client.ReadFilePreviewAsync(path,ct).ConfigureAwait(false);
    }

    public async Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)
    {
        if(expectedSize<0||expectedSize>BoundedRemoteBlob.MaxBytes)return new(RemoteBlobReadKind.Unknown,null);
        await using var client=await ConnectVerifiedAsync(profile,ct).ConfigureAwait(false);
        return await client.ReadBlobAsync(path,expectedSize,ct).ConfigureAwait(false);
    }

    private void RequireEditorTrust(ServerProfile profile)
    {
        if(profile.Transport!=ServerTransportKind.Sftp||
            (profile.AuthenticationMode==ServerAuthenticationMode.SshPassword
                ?string.IsNullOrWhiteSpace(profile.SshHostKeySha256)
                :!_hostKeyVerifier.HasPreviouslyVerifiedKey(profile)))
            throw new InvalidOperationException("Test the saved SSH connection and establish verified host-key trust before using the editor.");
    }
    public async Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile profile,string directory,CancellationToken ct)
    {
        directory=RemoteEditorPaths.RequireDirectory(profile,directory);RequireEditorTrust(profile);
        await using var client=await ConnectVerifiedAsync(profile,ct,editor:true).ConfigureAwait(false);
        return await client.ListEditorEntriesAsync(directory,ct).ConfigureAwait(false);
    }
    public async Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile profile,string file,CancellationToken ct)
    {
        file=RemoteEditorPaths.RequireFile(profile,file);RequireEditorTrust(profile);
        await using var client=await ConnectVerifiedAsync(profile,ct,editor:true).ConfigureAwait(false);
        return await client.ReadEditorFileAsync(file,ct).ConfigureAwait(false);
    }
    public async Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile profile,string file,string expectedSha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)
    {
        file=RemoteEditorPaths.RequireFile(profile,file);RequireEditorTrust(profile);
        await using var client=await ConnectVerifiedAsync(profile,ct,editor:true).ConfigureAwait(false);
        return await client.SaveEditorFileAsync(file,expectedSha,bytes,revalidate,ct).ConfigureAwait(false);
    }

    private async Task<ISftpClientAdapter> ConnectVerifiedAsync(
        ServerProfile profile,
        CancellationToken cancellationToken,bool editor=false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        var client = await _clientFactory(profile,cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("SFTP client factory returned no client.");

        try
        {
            await client.ConnectAsync(
                fingerprint => editor&&profile.AuthenticationMode!=ServerAuthenticationMode.SshPassword
                    ?_hostKeyVerifier.VerifyPreviouslyKnown(profile,fingerprint)
                    :_hostKeyVerifier.Verify(profile,fingerprint),
                cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
