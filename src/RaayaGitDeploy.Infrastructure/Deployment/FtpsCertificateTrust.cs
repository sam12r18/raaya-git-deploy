using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>System TLS validation by default; an explicit certificate pin is an independent, narrowly scoped trust decision.</summary>
public static class FtpsCertificateTrust
{
    public static bool Accepts(X509Certificate? certificate, SslPolicyErrors errors, string? verifiedSha256)
    {
        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
            return false;

        if (verifiedSha256 is null)
            return errors == SslPolicyErrors.None;

        // A configured pin is mandatory even if a different certificate is normally trusted.
        // Never allow an expired/not-yet-valid leaf via pinning.
        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        var now = DateTime.UtcNow;
        return now >= leaf.NotBefore.ToUniversalTime() && now <= leaf.NotAfter.ToUniversalTime() &&
               string.Equals(leaf.GetCertHashString(HashAlgorithmName.SHA256), verifiedSha256, StringComparison.OrdinalIgnoreCase);
    }
}
