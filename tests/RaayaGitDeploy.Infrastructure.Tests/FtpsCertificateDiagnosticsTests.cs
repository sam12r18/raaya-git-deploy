using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpsCertificateDiagnosticsTests
{
    [Theory]
    [InlineData(SslPolicyErrors.None, X509ChainStatusFlags.NoError, true, RemoteTlsFailureReason.CertificatePinChanged)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.NoError, false, RemoteTlsFailureReason.HostnameMismatch)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.UntrustedRoot, false, RemoteTlsFailureReason.CertificateChainUntrusted)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.Revoked, true, RemoteTlsFailureReason.CertificateRevoked)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NotTimeValid, true, RemoteTlsFailureReason.CertificateExpiredOrNotYetValid)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.RevocationStatusUnknown, false, RemoteTlsFailureReason.CertificateRevocationUnavailable)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.OfflineRevocation | X509ChainStatusFlags.RevocationStatusUnknown, false, RemoteTlsFailureReason.CertificateRevocationUnavailable)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NotSignatureValid | X509ChainStatusFlags.RevocationStatusUnknown, false, RemoteTlsFailureReason.CertificateInvalid)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.Revoked | X509ChainStatusFlags.RevocationStatusUnknown, false, RemoteTlsFailureReason.CertificateRevoked)]
    public void Rejected_certificate_classifies_only_public_evidence(SslPolicyErrors policy, X509ChainStatusFlags chain, bool replacement, RemoteTlsFailureReason reason)
    {
        var now = DateTimeOffset.UtcNow;
        var candidate = new FtpsCertificateCandidate("example.test", 21, "CN=test", "test", "CA", now.AddDays(-1), now.AddDays(1), new string('a',64), policy, chain, false, replacement, false);
        Assert.Equal(reason, new FtpsCertificateRejectedException(candidate.Host, candidate.Port, candidate).Reason);
    }

    [Fact]
    public void Missing_candidate_does_not_expose_any_details()
    {
        Assert.Equal(RemoteTlsFailureReason.CertificateMissing, new FtpsCertificateRejectedException("example.test", 21, null).Reason);
    }
}
