using Renci.SshNet;
using Renci.SshNet.Common;
using RaayaGitDeploy.Android.Security;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android;

/// <summary>Android SFTP uses encrypted platform secrets, never an on-disk cleartext private key.</summary>
public sealed class AndroidSftpRemoteTransport(AndroidSshSecretStore secrets) : IRemoteTransport,IRemoteBlobReader,IRemoteProjectFileEditorTransport
{
    private async Task<T> WithClient<T>(ServerProfile profile,Func<SftpClient,Task<T>> action,CancellationToken ct)
    {
        if(profile.Transport!=ServerTransportKind.Sftp) throw new ArgumentException("SFTP only.");
        var secret=await secrets.ReadAsync(profile.KeyReference,ct).ConfigureAwait(false);
        using var key=secret.KeyBase64 is null?null:ParseKey(secret);
        AuthenticationMethod method=key is null
            ? new PasswordAuthenticationMethod(profile.Username,secret.Password!)
            : new PrivateKeyAuthenticationMethod(profile.Username,key);
        var connection=new ConnectionInfo(profile.Host,profile.Port,profile.Username,method) {Timeout=TimeSpan.FromSeconds(30)};
        using var client=new SftpClient(connection){OperationTimeout=TimeSpan.FromSeconds(60)};
        client.HostKeyReceived+=(_,e)=>e.CanTrust=string.Equals(e.FingerPrintSHA256,secret.HostKeySha256,StringComparison.Ordinal);
        await client.ConnectAsync(ct).ConfigureAwait(false);
        return await action(client).ConfigureAwait(false);
    }
    public static PrivateKeyFile ParseKey(RaayaGitDeploy.Android.Core.Direct.DirectSshCredentials secret)
    {
        using var memory=new MemoryStream(Convert.FromBase64String(secret.KeyBase64!));
        return secret.Passphrase is null?new PrivateKeyFile(memory):new PrivateKeyFile(memory,secret.Passphrase);
    }
    public Task TestConnectionAsync(ServerProfile profile,CancellationToken ct)=>ListAsync(profile,profile.RemoteRoot,ct);
    public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile,string remotePath,CancellationToken ct)=>WithClient<IReadOnlyList<string>>(profile,async client=>{
        var result=new List<string>();
        await foreach(var entry in client.ListDirectoryAsync(remotePath,ct).ConfigureAwait(false)) result.Add(entry.FullName);
        return result;
    },ct);
    public Task UploadAsync(ServerProfile profile,string localPath,string remotePath,CancellationToken ct)=>WithClient(profile,async client=>{
        // Absolute normalized destination comes from the immutable deployment policy.
        var parts=remotePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
        string parent="";
        foreach(var part in parts.Take(parts.Length-1))
        {
            parent+="/"+part;
            if(!await client.ExistsAsync(parent,ct).ConfigureAwait(false)) await client.CreateDirectoryAsync(parent,ct).ConfigureAwait(false);
            var attributes=await client.GetAttributesAsync(parent,ct).ConfigureAwait(false);
            if(!attributes.IsDirectory||attributes.IsSymbolicLink)throw new IOException("Unsafe SFTP directory.");
        }
        if(await client.ExistsAsync(remotePath,ct).ConfigureAwait(false))
        {
            var attr=await client.GetAttributesAsync(remotePath,ct).ConfigureAwait(false);
            if(!attr.IsRegularFile||attr.IsSymbolicLink)throw new IOException("Unsafe SFTP destination.");
        }
        await using var stream=File.OpenRead(localPath);
        await client.UploadFileAsync(stream,remotePath,ct).ConfigureAwait(false);
        return true;
    },ct);
    public Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile profile,string directory,CancellationToken ct)=>
        WithClient(profile,client=>{
            var path=RemoteEditorPaths.RequireDirectory(profile,directory);
            var connection=new RaayaGitDeploy.Infrastructure.Deployment.SftpProjectFileEditorConnection(client);
            return RemoteEditorPaths.VerifyFolderAsync(path,connection.ListAsync,ct);
        },ct);
    public Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile profile,string file,CancellationToken ct)=>
        WithClient(profile,client=>new RaayaGitDeploy.Infrastructure.Deployment.SftpProjectFileEditorConnection(client)
            .ReadAsync(RemoteEditorPaths.RequireFile(profile,file),ct),ct);
    public Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile profile,string file,string expectedSha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)=>
        WithClient(profile,client=>RemoteAtomicEditor.SaveAsync(new RaayaGitDeploy.Infrastructure.Deployment.SftpProjectFileEditorConnection(client),
            RemoteEditorPaths.RequireFile(profile,file),expectedSha,bytes,revalidate,ct),ct);
    public Task DeleteAsync(ServerProfile profile,string remotePath,CancellationToken ct)=>throw new NotSupportedException("Mobile deployment never deletes remote files.");
    public Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)=>WithClient(profile,async client=>{
        if(expectedSize<0||expectedSize>BoundedRemoteBlob.MaxBytes) return new RemoteBlobRead(RemoteBlobReadKind.Unknown,null);
        try {
            var attrs=await client.GetAttributesAsync(path,ct).ConfigureAwait(false);
            if(!attrs.IsRegularFile||attrs.IsSymbolicLink)return new RemoteBlobRead(RemoteBlobReadKind.Unknown,null);
            if(attrs.Size!=expectedSize)return new RemoteBlobRead(RemoteBlobReadKind.DifferentSize,null);
            await using var stream=await client.OpenAsync(path,FileMode.Open,FileAccess.Read,ct).ConfigureAwait(false);
            return await BoundedRemoteBlob.ReadAsync(stream,expectedSize,ct).ConfigureAwait(false);
        } catch(SftpPathNotFoundException){return new RemoteBlobRead(RemoteBlobReadKind.Missing,null);}
    },ct);
}
