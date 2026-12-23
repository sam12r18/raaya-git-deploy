namespace RaayaGitDeploy.Core.Deployment;

public enum RemoteBlobReadKind { Unknown, Missing, DifferentSize, Content }
public sealed record RemoteBlobRead(RemoteBlobReadKind Kind, byte[]? Bytes);
public interface IRemoteBlobReader
{
    Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile, string path, long expectedSize, CancellationToken ct);
}

/// <summary>Reads at most expectedSize+1 bytes from an already authenticated remote stream.</summary>
public static class BoundedRemoteBlob
{
    public const long MaxBytes = 20 * 1024 * 1024;
    public static async Task<RemoteBlobRead> ReadAsync(Stream stream,long expectedSize,CancellationToken ct)
    {
        if (expectedSize < 0 || expectedSize > MaxBytes) return new(RemoteBlobReadKind.Unknown,null);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (buffer.Length <= expectedSize)
        {
            var n = await stream.ReadAsync(chunk.AsMemory(0,(int)Math.Min(chunk.Length,expectedSize-buffer.Length+1)),ct).ConfigureAwait(false);
            if (n==0) break;
            await buffer.WriteAsync(chunk.AsMemory(0,n),ct).ConfigureAwait(false);
        }
        return buffer.Length==expectedSize ? new(RemoteBlobReadKind.Content,buffer.ToArray()) : new(RemoteBlobReadKind.DifferentSize,null);
    }
}
