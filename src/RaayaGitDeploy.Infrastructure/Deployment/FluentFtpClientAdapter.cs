using FluentFTP;
using System.Security.Cryptography;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>
/// FluentFTP-backed Desktop/agent adapter. FTPS is explicit TLS and certificate validation is fail-closed.
/// </summary>
public sealed class FluentFtpClientAdapter(string? verifiedCertificateSha256 = null, bool automaticPin = false) : IFtpClientAdapter
{
    private AsyncFtpClient? _client;
    private readonly string? _verifiedCertificateSha256 = ServerProfilePolicy.NormalizeFtpsCertificateSha256(verifiedCertificateSha256);
    private FtpsCertificateRejectedException? _certificateFailure;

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
        client.Config.ValidateCertificateRevocation = useTls;

        if (useTls)
        {
            client.ValidateCertificate += (_, args) =>
            {
                args.Accept = false;
                try
                {
                    var assessment = FtpsCertificateTrust.Assess(host, port, args.Certificate, args.PolicyErrors,
                        args.Chain?.ChainStatus.Select(status => status.Status).ToArray(), _verifiedCertificateSha256, automaticPin);
                    args.Accept = assessment.Accepted;
                    _certificateFailure = assessment.Accepted ? null : new FtpsCertificateRejectedException(host, port, assessment.Candidate);
                }
                catch (CryptographicException)
                {
                    _certificateFailure = new FtpsCertificateRejectedException(host, port, null);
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
            try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* Preserve the original connect failure. */ }
            if (_certificateFailure is not null && ex is not OperationCanceledException)
                throw _certificateFailure;
            throw;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken)
    {
        var client = GetConnectedClient();
        var items = await FtpListingFallback.GetAsync(
            () => WithCertificateDiagnosticsAsync(() => client.GetListing(remotePath, cancellationToken)),
            () => WithCertificateDiagnosticsAsync(() => client.GetListing(remotePath, FtpListOption.ForceList, cancellationToken))).ConfigureAwait(false);
        return items.Select(item => item.FullName).ToArray();
    }

    public async Task<IReadOnlyList<string>> ListDirectoriesAsync(string remotePath,CancellationToken cancellationToken)
    {
        var client=GetConnectedClient();
        var items=await FtpListingFallback.GetAsync(
            ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(remotePath,cancellationToken)),
            ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(remotePath,FtpListOption.ForceList,cancellationToken))).ConfigureAwait(false);
        return items.Where(item=>item.Type==FtpObjectType.Directory && string.IsNullOrEmpty(item.LinkTarget) && MappingFolderPaths.IsSafeChild(item.Name))
            .Select(item=>item.Name).ToArray();
    }

    private async Task<IReadOnlyList<RemoteEditorEntry>> EditorTypedListingAsync(string directory,CancellationToken ct)
    {
        var client=GetConnectedClient();
        var items=await FtpListingFallback.GetAsync(
            ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(directory,FtpListOption.AllFiles,ct)),
            ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(directory,FtpListOption.ForceList|FtpListOption.AllFiles,ct))).ConfigureAwait(false);
        return items.GroupBy(item=>item.Name,StringComparer.Ordinal).Where(g=>g.Count()==1).Select(g=>g.Single())
            .Where(item=>string.IsNullOrEmpty(item.LinkTarget)&&MappingFolderPaths.IsSafeChild(item.Name)&&item.Type is FtpObjectType.Directory or FtpObjectType.File)
            .Select(item=>new RemoteEditorEntry(item.Name,item.Type==FtpObjectType.Directory?RemoteEditorEntryKind.Directory:RemoteEditorEntryKind.File,
                item.Type==FtpObjectType.File&&item.Size>=0?item.Size:null)).ToArray();
    }
    public Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(string directory,CancellationToken ct)=>
        RemoteEditorPaths.VerifyFolderAsync(directory,EditorTypedListingAsync,ct);

    public async Task<RemoteFilePreview> ReadEditorFileAsync(string path,CancellationToken ct)
    {
        await RemoteEditorPaths.RequireRegularEntryAsync(path,EditorTypedListingAsync,ct).ConfigureAwait(false);
        var result=await ReadFilePreviewAsync(path,ct).ConfigureAwait(false);
        try{
            await RemoteEditorPaths.RequireRegularEntryAsync(path,EditorTypedListingAsync,ct).ConfigureAwait(false);
            return result;
        }catch{if(result.Bytes is not null)CryptographicOperations.ZeroMemory(result.Bytes);throw;}
    }

    public async Task OverwriteEditorFileAsync(string path,byte[] content,CancellationToken ct)
    {
        var client=GetConnectedClient();
        if(client.Config.EncryptionMode!=FtpEncryptionMode.Explicit||!client.Config.DataConnectionEncryption||_verifiedCertificateSha256 is null)
            throw new InvalidOperationException("A pinned encrypted FTPS connection is required.");
        await RemoteEditorPaths.RequireRegularEntryAsync(path,EditorTypedListingAsync,ct).ConfigureAwait(false);
        // FluentFTP 54.2.0 UploadStream/OverwriteInPlace has implicit resume on IOException.
        // Use only one binary STOR instead, never delete/mkdir, retry or write a local temp file.
        // CloseAsync handles the FTP final reply; the caller independently verifies the exact bytes.
        var stream=await client.OpenWrite(path,FtpDataType.Binary,-1L,ct).ConfigureAwait(false);
        await using(stream)
        {
            await stream.WriteAsync(content.AsMemory(),ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            if(stream is not FtpDataStream dataStream)throw new IOException("FTPS editor data stream unavailable.");
            await dataStream.CloseAsync(ct).ConfigureAwait(false);
        }
    }

    public Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken) =>
        UploadCoreAsync(localPath, remotePath, null, cancellationToken);

    public Task UploadWithProgressAsync(string localPath, string remotePath, IProgress<TransferByteProgress> progress, CancellationToken cancellationToken) =>
        UploadCoreAsync(localPath, remotePath, progress, cancellationToken);

    private async Task UploadCoreAsync(string localPath, string remotePath, IProgress<TransferByteProgress>? progress, CancellationToken cancellationToken)
    {
        var client = GetConnectedClient();
        var total = progress is null ? 0L : new FileInfo(localPath).Length;
        var reporter = progress is null ? null : new InlineFtpProgress(progress, total);
        // Small/empty files may never trigger FluentFTP's periodic byte callback.
        // Publish the known local length and the acknowledged completion.
        progress?.Report(new TransferByteProgress(0, total, null));
        var status = await WithCertificateDiagnosticsAsync(() => client.UploadFile(
            localPath,
            remotePath,
            FtpRemoteExists.Overwrite,
            createRemoteDir: true,
            progress: reporter,
            token: cancellationToken)).ConfigureAwait(false);

        if (status == FtpStatus.Failed)
        {
            throw new IOException($"FTP upload failed for remote path '{remotePath}'.");
        }
        if (status == FtpStatus.Success)
            progress?.Report(new TransferByteProgress(total, total, null));
    }

    private sealed class InlineFtpProgress(IProgress<TransferByteProgress> output, long total) : IProgress<FtpProgress>
    {
        public void Report(FtpProgress value)
        {
            if (value.TransferredBytes < 0) return;
            var speed = value.TransferSpeed;
            output.Report(new TransferByteProgress(value.TransferredBytes, total,
                speed > 0 && double.IsFinite(speed) ? speed : null));
        }
    }

    public async Task<RemoteFilePreview> ReadFilePreviewAsync(string path,CancellationToken ct)
    {
        var client=GetConnectedClient();
        var parent=path[..Math.Max(1,path.LastIndexOf('/'))];
        // Inspect the exact parent listing including hidden files. Never follow a listed link
        // or translate an FTP 550 (which may mean permission denied) into missing.
        var listing=await FtpListingFallback.GetAsync(
            ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(parent,FtpListOption.AllFiles,ct)),
            ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(parent,FtpListOption.ForceList|FtpListOption.AllFiles,ct))).ConfigureAwait(false);
        var item=FtpPublicationListing.FindExactFile(path,listing);
        if(item is null)
            return listing.Length==0||FtpPublicationListing.HasExactName(path,listing)?new(RemoteFilePreviewKind.Unsupported):new(RemoteFilePreviewKind.Missing);
        if(!string.IsNullOrEmpty(item.LinkTarget))return new(RemoteFilePreviewKind.Unsupported);
        var size=await WithCertificateDiagnosticsAsync(()=>client.GetFileSize(path,-1,ct)).ConfigureAwait(false);
        if(size>BoundedFilePreview.Limit)return new(RemoteFilePreviewKind.TooLarge);
        return await WithCertificateDiagnosticsAsync(async()=>{
            await using var stream=await client.OpenRead(path,FtpDataType.Binary,0,-1L,ct).ConfigureAwait(false);
            return await BoundedFilePreview.ReadAsync(stream,ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<RemoteBlobRead> ReadBlobAsync(string path,long expectedSize,CancellationToken ct)
    {
        if (expectedSize<0 || expectedSize>BoundedRemoteBlob.MaxBytes) return new(RemoteBlobReadKind.Unknown,null);
        var client=GetConnectedClient();
        var parent=path[..Math.Max(1,path.LastIndexOf('/'))];
        FtpListItem? item=null;
        if(client.HasFeature(FtpCapability.MLST))
        {
            try{item=await WithCertificateDiagnosticsAsync(()=>client.GetObjectInfo(path,false,ct)).ConfigureAwait(false);}
            catch(FluentFTP.Exceptions.FtpCommandException e) when(FtpListingFallback.IsUnsupported(e)){ }
        }
        if(item is null)
        {
            // Some hosts advertise MLST but reject MLSD. LIST still establishes the exact regular file.
            var listing=await FtpListingFallback.GetAsync(
                ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(parent,ct)),
                ()=>WithCertificateDiagnosticsAsync(()=>client.GetListing(parent,FtpListOption.ForceList,ct))).ConfigureAwait(false);
            item=FtpPublicationListing.FindExactFile(path,listing);
            if(item is null)
            {
                // A missing/unreliable or ambiguous listing isn't proof that an item is missing.
                if(listing.Length==0||FtpPublicationListing.HasExactName(path,listing))
                    return new(RemoteBlobReadKind.Unknown,null);
                var exactSize=await WithCertificateDiagnosticsAsync(()=>client.GetFileSize(path,-1,ct)).ConfigureAwait(false);
                return new(exactSize>=0?RemoteBlobReadKind.Unknown:RemoteBlobReadKind.Missing,null);
            }
        }
        // Never follow a listed symlink; compare only regular files from the exact mapped path.
        if(item.Type!=FtpObjectType.File) return new(RemoteBlobReadKind.Unknown,null);
        var size=await WithCertificateDiagnosticsAsync(()=>client.GetFileSize(path,-1,ct)).ConfigureAwait(false);
        if(size>=0 && size!=expectedSize) return new(RemoteBlobReadKind.DifferentSize,null);
        return await WithCertificateDiagnosticsAsync(async()=>{
            // LIST/MLST size is not relied on; RETR is binary and the reader is strictly bounded.
            await using var stream=await client.OpenRead(path,FtpDataType.Binary,0,-1L,ct).ConfigureAwait(false);
            return await BoundedRemoteBlob.ReadAsync(stream,expectedSize,ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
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
            throw _certificateFailure;
        }
        if (_certificateFailure is not null) throw _certificateFailure;
        return result;
    }

    private AsyncFtpClient GetConnectedClient()
    {
        return _client is { IsConnected: true }
            ? _client
            : throw new InvalidOperationException("FTP client is not connected.");
    }
}

