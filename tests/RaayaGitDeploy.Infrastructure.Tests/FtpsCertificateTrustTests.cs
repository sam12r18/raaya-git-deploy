using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpsCertificateTrustTests
{
    [Fact]
    public void NormalTrustRemainsStrictUntilAnExactVerifiedPinIsConfigured()
    {
        using var certificate = CreateCertificate();
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        Assert.True(FtpsCertificateTrust.Accepts(certificate, SslPolicyErrors.None, null));
        Assert.False(FtpsCertificateTrust.Accepts(certificate, SslPolicyErrors.RemoteCertificateChainErrors, null));
        Assert.False(FtpsCertificateTrust.Accepts(certificate, SslPolicyErrors.RemoteCertificateNameMismatch, null));
        Assert.True(FtpsCertificateTrust.Accepts(certificate, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, fingerprint));
        Assert.False(FtpsCertificateTrust.Accepts(null, SslPolicyErrors.RemoteCertificateNotAvailable, fingerprint));
    }

    [Fact]
    public void AChangedCertificateCannotPassEvenWhenTheSystemTrustsIt()
    {
        using var first = CreateCertificate();
        using var second = CreateCertificate();
        var pin = first.GetCertHashString(HashAlgorithmName.SHA256);
        Assert.False(FtpsCertificateTrust.Accepts(second, SslPolicyErrors.None, pin));
    }

    [Fact]
    public void ExactPinDoesNotPermitAnExpiredCertificate()
    {
        using var certificate = CreateCertificate(expired: true);
        Assert.False(FtpsCertificateTrust.Accepts(certificate, SslPolicyErrors.RemoteCertificateChainErrors, certificate.GetCertHashString(HashAlgorithmName.SHA256)));
    }

    private static X509Certificate2 CreateCertificate(bool expired = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=test.example", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-2), now.AddDays(expired ? -1 : 1));
    }
}
