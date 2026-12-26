using RaayaGitDeploy.Core.Deployment;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using System.Security.Cryptography;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>One already authenticated, pinned SFTP client. No local temporary file or shell command.</summary>
public sealed class SftpProjectFileEditorConnection(SftpClient client):IRemoteAtomicEditConnection
{
    public async Task<IReadOnlyList<RemoteEditorEntry>> ListAsync(string directory,CancellationToken ct)
    {
        var entries=await Task.Run(()=>client.ListDirectory(directory).ToArray(),ct).ConfigureAwait(false);
        return entries.GroupBy(e=>e.Name,StringComparer.Ordinal).Where(g=>g.Count()==1).Select(g=>g.Single())
            .Where(e=>!e.IsSymbolicLink&&MappingFolderPaths.IsSafeChild(e.Name)&&(e.IsDirectory||e.IsRegularFile))
            .Select(e=>new RemoteEditorEntry(e.Name,e.IsDirectory?RemoteEditorEntryKind.Directory:RemoteEditorEntryKind.File,e.IsRegularFile?e.Length:null)).ToArray();
    }
    private static int Mode(SftpFileAttributes a)=>
        (a.OwnerCanRead?256:0)|(a.OwnerCanWrite?128:0)|(a.OwnerCanExecute?64:0)|
        (a.GroupCanRead?32:0)|(a.GroupCanWrite?16:0)|(a.GroupCanExecute?8:0)|
        (a.OthersCanRead?4:0)|(a.OthersCanWrite?2:0)|(a.OthersCanExecute?1:0)|
        (a.IsUIDBitSet?2048:0)|(a.IsGroupIDBitSet?1024:0)|(a.IsStickyBitSet?512:0);
    public async Task<RemoteEditorMetadata> StatAsync(string file,CancellationToken ct)
    {
        var a=await client.GetAttributesAsync(file,ct).ConfigureAwait(false);
        return new(a.Size,a.UserId,a.GroupId,Mode(a),a.LastWriteTimeUtc,a.IsRegularFile&&!a.IsSymbolicLink);
    }
    public async Task<RemoteFilePreview> ReadAsync(string file,CancellationToken ct)
    {
        try{
            await RemoteEditorPaths.RequireRegularEntryAsync(file,ListAsync,ct).ConfigureAwait(false);
            var before=await StatAsync(file,ct).ConfigureAwait(false);
            if(!before.RegularFile)return new(RemoteFilePreviewKind.Unsupported);
            if(before.Size<0||before.Size>BoundedFilePreview.Limit)return new(RemoteFilePreviewKind.TooLarge);
            await using var stream=await client.OpenAsync(file,FileMode.Open,FileAccess.Read,ct).ConfigureAwait(false);
            var result=await BoundedFilePreview.ReadAsync(stream,ct).ConfigureAwait(false);
            try{
                await RemoteEditorPaths.RequireRegularEntryAsync(file,ListAsync,ct).ConfigureAwait(false);
                var after=await StatAsync(file,ct).ConfigureAwait(false);
                if(before!=after||result.Bytes?.LongLength!=before.Size)
                {
                    if(result.Bytes is not null)CryptographicOperations.ZeroMemory(result.Bytes);
                    return result.Kind==RemoteFilePreviewKind.TooLarge?result:new(RemoteFilePreviewKind.Unsupported);
                }
                return result;
            }catch{if(result.Bytes is not null)CryptographicOperations.ZeroMemory(result.Bytes);throw;}
        }
        catch(SftpPathNotFoundException){return new(RemoteFilePreviewKind.Missing);}
        catch(SftpPermissionDeniedException){return new(RemoteFilePreviewKind.AccessDenied);}
    }
    public async Task CreateEmptyExclusiveAsync(string file,CancellationToken ct)
    {
        RequireStage(file);
        await using var stream=await client.OpenAsync(file,FileMode.CreateNew,FileAccess.Write,ct).ConfigureAwait(false);
    }
    public Task SetModeAsync(string file,int mode,CancellationToken ct)
    {
        RequireStage(file);
        return Task.Run(()=>client.ChangePermissions(file,checked((short)mode)),ct);
    }
    public async Task WriteExistingAsync(string file,byte[] bytes,CancellationToken ct)
    {
        RequireStage(file);
        await RemoteEditorPaths.RequireRegularEntryAsync(file,ListAsync,ct).ConfigureAwait(false);
        var before=await StatAsync(file,ct).ConfigureAwait(false);
        if(!before.RegularFile||before.Mode!=384||before.Size!=0)throw new InvalidOperationException("The private staging file changed.");
        await using var stream=await client.OpenAsync(file,FileMode.Open,FileAccess.Write,ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes,ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
    public Task AtomicReplaceAsync(string stage,string target,CancellationToken ct)
    {
        RequireStage(stage);
        if(MappingFolderPaths.RemoteParent(stage)!=MappingFolderPaths.RemoteParent(target))
            throw new InvalidOperationException("Atomic replacement requires the same remote folder.");
        // OpenSSH POSIX rename extension. If unsupported/denied, no fallback to delete or STOR.
        return Task.Run(()=>client.RenameFile(stage,target,isPosix:true),ct);
    }
    public Task DeleteStageAsync(string stage,CancellationToken ct)
    {
        RequireStage(stage);
        return client.DeleteFileAsync(stage,ct);
    }
    private static void RequireStage(string path)
    {
        var name=path[(path.LastIndexOf('/')+1)..];
        if(!name.StartsWith(RemoteEditorPaths.StagePrefix,StringComparison.Ordinal)||!name.EndsWith(".tmp",StringComparison.Ordinal)||
            !Guid.TryParseExact(name[RemoteEditorPaths.StagePrefix.Length..^4],"N",out _))
            throw new InvalidOperationException("Only a generated private staging file can be changed.");
    }
}
