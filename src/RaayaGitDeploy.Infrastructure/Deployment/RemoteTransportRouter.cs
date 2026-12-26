using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>
/// Keeps transport selection at the Desktop/agent infrastructure boundary.
/// Deployment planning and history remain transport-neutral.
/// </summary>
public sealed class RemoteTransportRouter : IRemoteTransport, IRemoteBlobReader, IRemoteFolderBrowser, IRemoteFilePreviewReader, IRemoteProjectFileEditorTransport
{
    private readonly IReadOnlyDictionary<ServerTransportKind, IRemoteTransport> _transports;

    public RemoteTransportRouter(IEnumerable<KeyValuePair<ServerTransportKind, IRemoteTransport>> transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        _transports = transports.ToDictionary(static pair => pair.Key, static pair => pair.Value);
    }

    public Task TestConnectionAsync(ServerProfile profile, CancellationToken cancellationToken) =>
        Resolve(profile).TestConnectionAsync(profile, cancellationToken);

    public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken) =>
        Resolve(profile).ListAsync(profile, remotePath, cancellationToken);

    public Task<IReadOnlyList<string>> ListDirectoriesAsync(ServerProfile profile,string remoteDirectory,CancellationToken cancellationToken) =>
        Resolve(profile) is IRemoteFolderBrowser browser ? browser.ListDirectoriesAsync(profile,remoteDirectory,cancellationToken)
        : throw new NotSupportedException("This connection does not support verified folder browsing.");

    public Task UploadAsync(ServerProfile profile, string localPath, string remotePath, CancellationToken cancellationToken) =>
        Resolve(profile).UploadAsync(profile, localPath, remotePath, cancellationToken);

    public Task UploadWithProgressAsync(ServerProfile profile, string localPath, string remotePath,
        IProgress<TransferByteProgress> progress, CancellationToken cancellationToken) =>
        Resolve(profile).UploadWithProgressAsync(profile, localPath, remotePath, progress, cancellationToken);

    public Task<IRemoteUploadSession?> OpenUploadSessionAsync(ServerProfile profile, CancellationToken cancellationToken) =>
        Resolve(profile).OpenUploadSessionAsync(profile, cancellationToken);

    public Task DeleteAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken) =>
        Resolve(profile).DeleteAsync(profile, remotePath, cancellationToken);

    public Task<RemoteFilePreview> ReadFilePreviewAsync(ServerProfile profile,string path,CancellationToken ct) =>
        Resolve(profile) is IRemoteFilePreviewReader reader ? reader.ReadFilePreviewAsync(profile,path,ct)
        : Task.FromResult(new RemoteFilePreview(RemoteFilePreviewKind.Unsupported));

    public Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct) =>
        Resolve(profile) is IRemoteBlobReader reader ? reader.ReadBlobAsync(profile,path,expectedSize,ct)
        : Task.FromResult(new RemoteBlobRead(RemoteBlobReadKind.Unknown,null));

    private IRemoteProjectFileEditorTransport Editor(ServerProfile profile)=>
        Resolve(profile) as IRemoteProjectFileEditorTransport??throw new NotSupportedException("Remote host editor is unavailable for this transport.");
    public Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile profile,string directory,CancellationToken ct)=>
        Editor(profile).ListEditorEntriesAsync(profile,directory,ct);
    public Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile profile,string file,CancellationToken ct)=>
        Editor(profile).ReadEditorFileAsync(profile,file,ct);
    public Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile profile,string file,string expectedSha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)=>
        Editor(profile).SaveEditorFileAsync(profile,file,expectedSha,bytes,revalidate,ct);

    private IRemoteTransport Resolve(ServerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (_transports.TryGetValue(profile.Transport, out var transport))
        {
            return transport;
        }

        throw new NotSupportedException($"Remote transport '{profile.Transport}' is not configured on this Desktop/agent host.");
    }
}
