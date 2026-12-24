using System.Security.Cryptography;

namespace RaayaGitDeploy.Infrastructure.GitCli;

/// <summary>Local, bounded icon assets. Catalogs store only a content-addressed file name.</summary>
public sealed class DesktopProjectIconStore(string directory)
{
    private readonly string _directory = Path.GetFullPath(directory);
    public const int MaxBytes = 1024 * 1024;

    public static bool IsValidName(string? name) => name is { Length: 68 } && name.EndsWith(".png", StringComparison.Ordinal) && name[..64].All(Uri.IsHexDigit)
        || name is { Length: 68 } && name.EndsWith(".jpg", StringComparison.Ordinal) && name[..64].All(Uri.IsHexDigit);

    public string? Resolve(string? name)
    {
        if (!IsValidName(name)) return null;
        var path = Path.Combine(_directory, name!);
        return File.Exists(path) ? path : null;
    }

    public async Task<string> ImportAsync(string source, CancellationToken token)
    {
        await using var stream = File.OpenRead(source);
        if (stream.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Choose a PNG or JPEG icon up to 1 MB.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        var extension = bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}) ? ".png" :
            bytes.AsSpan().StartsWith(new byte[]{255,216,255}) ? ".jpg" : throw new InvalidDataException("Choose a valid PNG or JPEG icon.");
        var name = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + extension;
        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, name);
        if (File.Exists(destination)) return name;
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return name;
    }
}
