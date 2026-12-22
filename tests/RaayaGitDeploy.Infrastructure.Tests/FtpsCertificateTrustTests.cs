using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpsCertificateTrustTests
{
    private static readonly X509ChainStatusFlags[] UntrustedRoot = [X509ChainStatusFlags.UntrustedRoot];

    [Fact]
    public void NormalTrustNeedsNoPromptAndNameMismatchProducesOneReviewableCandidate()
    {
        using var certificate = CreateCertificate();
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var normal = Assess(certificate, SslPolicyErrors.None);
        Assert.True(normal.Accepted);
        Assert.Null(normal.Candidate);

        var mismatch = Assess(certificate, SslPolicyErrors.RemoteCertificateNameMismatch, []);
        Assert.False(mismatch.Accepted);
        var candidate = Assert.IsType<FtpsCertificateCandidate>(mismatch.Candidate);
        Assert.True(candidate.CanTrust);
        Assert.True(candidate.CanAutoPin);
        Assert.False(Assess(certificate, SslPolicyErrors.RemoteCertificateNameMismatch).Candidate!.CanAutoPin);
        Assert.Equal("ftp.example.test", candidate.Host);
        Assert.Equal(21, candidate.Port);
        Assert.Equal(fingerprint, candidate.Sha256);
        Assert.Contains("test.example", candidate.Subject);
        Assert.Contains("test.example", candidate.Issuer);
        Assert.Contains("test.example", candidate.SubjectAlternativeNames);
        Assert.True(candidate.ValidUntilUtc > DateTimeOffset.UtcNow);
        Assert.True(FtpsCertificateTrust.Assess("ftp.example.test", 21, certificate, SslPolicyErrors.RemoteCertificateNameMismatch, [], candidate.Sha256, automaticPin: true).Accepted);
    }

    [Fact]
    public void SelfSignedChainMayBeExplicitlyPinnedButMissingCertificateOrChainEvidenceCannot()
    {
        using var certificate = CreateCertificate();
        var errors = SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch;
        var initial = Assess(certificate, errors, UntrustedRoot);
        Assert.False(initial.Accepted);
        var candidate = Assert.IsType<FtpsCertificateCandidate>(initial.Candidate);
        Assert.True(candidate.CanTrust);
        Assert.False(candidate.CanAutoPin);
        Assert.True(Assess(certificate, errors, UntrustedRoot, candidate.Sha256).Accepted);
        Assert.False(FtpsCertificateTrust.Assess("ftp.example.test", 21, certificate, errors, UntrustedRoot, candidate.Sha256, automaticPin: true).Accepted);
        Assert.False(Assess(certificate, errors, null, candidate.Sha256).Accepted);
        Assert.False(Assess(certificate, errors, [], candidate.Sha256).Accepted);
        Assert.False(Assess(null, SslPolicyErrors.RemoteCertificateNotAvailable, pin: candidate.Sha256).Accepted);
    }

    [Fact]
    public void AChangedCertificateCannotPassEvenWhenTheSystemTrustsIt()
    {
        using var first = CreateCertificate();
        using var second = CreateCertificate();
        var pin = first.GetCertHashString(HashAlgorithmName.SHA256);
        var changed = Assess(second, SslPolicyErrors.None, pin: pin);
        Assert.False(changed.Accepted);
        var candidate = Assert.IsType<FtpsCertificateCandidate>(changed.Candidate);
        Assert.True(candidate.CanTrust);
        Assert.True(candidate.IsReplacement);
        Assert.False(candidate.CanAutoPin);
        Assert.NotEqual(pin, candidate.Sha256);
        // Only a new explicit decision supplies the replacement pin.
        Assert.True(Assess(second, SslPolicyErrors.None, pin: candidate.Sha256).Accepted);
    }

    [Theory]
    [InlineData(X509ChainStatusFlags.Revoked)]
    [InlineData(X509ChainStatusFlags.NotSignatureValid)]
    [InlineData(X509ChainStatusFlags.NotTimeValid)]
    [InlineData(X509ChainStatusFlags.NotValidForUsage)]
    [InlineData(X509ChainStatusFlags.RevocationStatusUnknown)]
    public void HardChainErrorsCannotBeTrustedEvenWithAnExactPin(X509ChainStatusFlags flag)
    {
        using var certificate = CreateCertificate();
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var rejected = Assess(certificate, SslPolicyErrors.RemoteCertificateChainErrors, [flag | X509ChainStatusFlags.UntrustedRoot], pin);
        Assert.False(rejected.Accepted);
        Assert.False(Assert.IsType<FtpsCertificateCandidate>(rejected.Candidate).CanTrust);
        Assert.False(rejected.Candidate!.CanAutoPin);
    }

    [Fact]
    public void ExactPinDoesNotPermitAnExpiredCertificate()
    {
        using var certificate = CreateCertificate(expired: true);
        var rejected = Assess(certificate, SslPolicyErrors.RemoteCertificateChainErrors, UntrustedRoot, certificate.GetCertHashString(HashAlgorithmName.SHA256));
        Assert.False(rejected.Accepted);
        Assert.False(Assert.IsType<FtpsCertificateCandidate>(rejected.Candidate).CanTrust);
        Assert.False(rejected.Candidate!.CanAutoPin);
    }

    private static FtpsCertificateAssessment Assess(X509Certificate? certificate, SslPolicyErrors errors, IReadOnlyList<X509ChainStatusFlags>? flags = null, string? pin = null) =>
        FtpsCertificateTrust.Assess("ftp.example.test", 21, certificate, errors, flags, pin);

    private static X509Certificate2 CreateCertificate(bool expired = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=test.example", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("test.example");
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-2), now.AddDays(expired ? -1 : 1));
    }
}
