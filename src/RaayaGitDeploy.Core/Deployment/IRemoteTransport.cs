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
    Task<IRemoteUploadSession?> OpenUploadSessionAsync(ServerProfile profile, CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUploadSession?>(null);
}

/// <summary>One reviewed upload run, with one file operation at a time.</summary>
public interface IRemoteUploadSession : IAsyncDisposable
{
    Task UploadAsync(string localPath, string remotePath, IProgress<TransferByteProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Review/trust/credential changed while an approved upload connection was open.</summary>
public sealed class RemoteUploadSessionInvalidatedException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner)
{
}
