namespace RaayaGitDeploy.Core.Deployment;

public interface IRemoteTransport
{
    Task TestConnectionAsync(ServerProfile profile, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken);
    Task UploadAsync(ServerProfile profile, string localPath, string remotePath, CancellationToken cancellationToken);
    Task UploadWithProgressAsync(ServerProfile profile, string localPath, string remotePath,
        IProgress<TransferByteProgress> progress, CancellationToken cancellationToken) =>
        UploadAsync(profile, localPath, remotePath, cancellationToken);
    Task DeleteAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken);
}
