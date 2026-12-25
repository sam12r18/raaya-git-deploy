namespace RaayaGitDeploy.Core.Deployment;

public enum RemoteFilePreviewKind { Content, Missing, TooLarge, Unsupported, AccessDenied }
public sealed record RemoteFilePreview(RemoteFilePreviewKind Kind, byte[]? Bytes=null);

/// <summary>Read-only, bounded actual host file inspection. Does not use expected local size or write any file.</summary>
public interface IRemoteFilePreviewReader
{
    Task<RemoteFilePreview> ReadFilePreviewAsync(ServerProfile profile,string path,CancellationToken ct);
}

public static class BoundedFilePreview
{
    public const int Limit=256*1024;
    public static async Task<RemoteFilePreview> ReadAsync(Stream stream,CancellationToken ct)
    {
        using var buffer=new MemoryStream();
        var chunk=new byte[8192];
        while(buffer.Length<=Limit)
        {
            var n=await stream.ReadAsync(chunk.AsMemory(0,(int)Math.Min(chunk.Length,Limit-buffer.Length+1)),ct).ConfigureAwait(false);
            if(n==0)break;
            await buffer.WriteAsync(chunk.AsMemory(0,n),ct).ConfigureAwait(false);
        }
        return buffer.Length>Limit?new(RemoteFilePreviewKind.TooLarge):new(RemoteFilePreviewKind.Content,buffer.ToArray());
    }
}
