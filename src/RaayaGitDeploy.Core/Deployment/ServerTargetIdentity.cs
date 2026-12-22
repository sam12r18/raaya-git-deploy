using System.Security.Cryptography;
using System.Text.Json;

namespace RaayaGitDeploy.Core.Deployment;

/// <summary>Identifies an exact destination without storing credentials in deployment history.</summary>
public static class ServerTargetIdentity
{
    public static string Fingerprint(ServerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        // The normalized host is case-insensitive; user and POSIX destination path are not.
        // Deliberately exclude display name and credential reference.
        var root = profile.RemoteRoot.TrimEnd('/');
        if (root.Length == 0) root = "/";
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Transport = profile.Transport.ToString(),
            Host = profile.Host.Trim().ToLowerInvariant(),
            profile.Port,
            profile.Username,
            RemoteRoot = root
        });
        return Convert.ToHexString(SHA256.HashData(identity));
    }
}
