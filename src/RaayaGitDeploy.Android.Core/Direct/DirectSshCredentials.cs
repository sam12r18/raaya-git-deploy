using System.Text.Json;
using System.Text.Json.Serialization;
namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>Secret material; only serialize through encrypted platform secret storage.</summary>
public sealed record DirectSshCredentials(string? Password,string? KeyBase64,string? Passphrase,string HostKeySha256)
{
    public DirectSshCredentials Validate()
    {
        if (string.IsNullOrEmpty(Password)==string.IsNullOrEmpty(KeyBase64))
            throw new ArgumentException("Choose password or private key authentication.");
        if (Password?.Length>8192 || Passphrase?.Length>8192 || KeyBase64?.Length>350000)
            throw new ArgumentException("SSH credential too large.");
        var host=HostKeySha256.Trim().Replace("SHA256:","",StringComparison.Ordinal);
        try { if(Convert.FromBase64String(host.TrimEnd('=')+"=").Length!=32) throw new FormatException(); }
        catch(FormatException) { throw new ArgumentException("Enter the verified SSH SHA256 host fingerprint."); }
        if(KeyBase64 is not null && Convert.FromBase64String(KeyBase64).Length > 256000)
            throw new ArgumentException("SSH private key too large.");
        return this with {HostKeySha256=host.TrimEnd('=')};
    }
    public string Encode()=>JsonSerializer.Serialize(Validate(),DirectSshJsonContext.Default.DirectSshCredentials);
    public static DirectSshCredentials Decode(string value)=>(JsonSerializer.Deserialize(value,DirectSshJsonContext.Default.DirectSshCredentials)
        ??throw new InvalidDataException("Invalid SSH credentials.")).Validate();
}
[JsonSerializable(typeof(DirectSshCredentials))]
internal partial class DirectSshJsonContext:JsonSerializerContext { }
