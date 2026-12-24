using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>A snapshot of the presented public certificate, safe to display after the TLS handshake has been refused.</summary>
public sealed record FtpsCertificateCandidate(
    string Host,
    int Port,
    string Subject,
    string SubjectAlternativeNames,
    string Issuer,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc,
    string Sha256,
    SslPolicyErrors PolicyErrors,
    X509ChainStatusFlags ChainErrors,
    bool CanTrust,
    bool IsReplacement,
    bool CanAutoPin);

public sealed record FtpsCertificateAssessment(bool Accepted, FtpsCertificateCandidate? Candidate);

/// <summary>System TLS validation by default; exact leaf pinning only after an explicit trust decision.</summary>
public static class FtpsCertificateTrust
{
    private const SslPolicyErrors ReviewablePolicyErrors =
        SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors;
    private const X509ChainStatusFlags ReviewableChainErrors =
        X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;

    public static FtpsCertificateAssessment Assess(
        string host,
        int port,
        X509Certificate? certificate,
        SslPolicyErrors errors,
        IReadOnlyList<X509ChainStatusFlags>? chainStatus,
        string? verifiedSha256,
        bool automaticPin = false)
    {
        if (certificate is null) return new(false, null);

        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        var utcNow = DateTimeOffset.UtcNow;
        var validFromUtc = new DateTimeOffset(leaf.NotBefore.ToUniversalTime());
        var validUntilUtc = new DateTimeOffset(leaf.NotAfter.ToUniversalTime());
        var fingerprint = leaf.GetCertHashString(HashAlgorithmName.SHA256);
        var chainErrors = (chainStatus ?? []).Aggregate(X509ChainStatusFlags.NoError, (result, flag) => result | flag);
        // Only a private/untrusted or incomplete CA chain and a name mismatch are
        // reviewable. Expiry, revocation, invalid signatures/usages, unknown
        // revocation status, unavailable certificate, and unsupported errors fail closed.
        var chainEvidenceAvailable = !errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) ||
                                     (chainStatus is { Count: > 0 } && chainErrors != X509ChainStatusFlags.NoError);
        var canTrust = utcNow >= validFromUtc && utcNow <= validUntilUtc &&
                       (errors & ~ReviewablePolicyErrors) == 0 &&
                       chainEvidenceAvailable &&
                       (chainErrors & ~ReviewableChainErrors) == 0;
        var samePin = string.Equals(fingerprint, verifiedSha256, StringComparison.OrdinalIgnoreCase);
        var validChain = chainErrors == X509ChainStatusFlags.NoError &&
                         (errors == SslPolicyErrors.None ||
                          (errors == SslPolicyErrors.RemoteCertificateNameMismatch && chainStatus is not null));
        // Automatic pinning only allows a hostname difference, never a later
        // change to an invalid/untrusted chain. Manually independently verified
        // private-certificate pins retain the explicitly approved contract.
        var accepted = canTrust && (verifiedSha256 is null
            ? errors == SslPolicyErrors.None && chainErrors == X509ChainStatusFlags.NoError
            : samePin && (!automaticPin || validChain));
        if (accepted) return new(true, null);

        var names = leaf.Extensions.Cast<X509Extension>()
            .FirstOrDefault(extension => extension.Oid?.Value == "2.5.29.17")?.Format(multiLine: true);
        return new(false, new FtpsCertificateCandidate(
            host, port, leaf.Subject, names ?? "(not supplied)", leaf.Issuer,
            validFromUtc, validUntilUtc, fingerprint, errors, chainErrors, canTrust,
            verifiedSha256 is not null && !samePin,
            verifiedSha256 is null && canTrust && validChain &&
            errors == SslPolicyErrors.RemoteCertificateNameMismatch));
    }
}

/// <summary>Transport failure containing only public certificate information, never a password or key.</summary>
public sealed class FtpsCertificateRejectedException : AuthenticationException, IRemoteTlsFailure
{
    public FtpsCertificateRejectedException(string host, int port, FtpsCertificateCandidate? candidate, Exception? inner = null)
        : base(Describe(host, port, candidate), inner)
    {
        Candidate = candidate;
        Reason = Classify(candidate);
    }

    public FtpsCertificateCandidate? Candidate { get; }
    public RemoteTlsFailureReason Reason { get; }

    private static RemoteTlsFailureReason Classify(FtpsCertificateCandidate? candidate)
    {
        if (candidate is null || candidate.PolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
            return RemoteTlsFailureReason.CertificateMissing;
        if (candidate.ChainErrors.HasFlag(X509ChainStatusFlags.Revoked))
            return RemoteTlsFailureReason.CertificateRevoked;
        var now = DateTimeOffset.UtcNow;
        if (candidate.ChainErrors.HasFlag(X509ChainStatusFlags.NotTimeValid) || now < candidate.ValidFromUtc || now > candidate.ValidUntilUtc)
            return RemoteTlsFailureReason.CertificateExpiredOrNotYetValid;
        const X509ChainStatusFlags untrusted = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;
        const X509ChainStatusFlags revocationUnavailable = X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;
        // A failure to obtain revocation evidence is not proof that the leaf is revoked or malformed.
        // This is a diagnostic distinction only; Assess continues to reject all of these flags.
        if ((candidate.ChainErrors & revocationUnavailable) != 0 &&
            (candidate.ChainErrors & ~revocationUnavailable) == X509ChainStatusFlags.NoError)
            return RemoteTlsFailureReason.CertificateRevocationUnavailable;
        if ((candidate.ChainErrors & ~untrusted) != X509ChainStatusFlags.NoError)
            return RemoteTlsFailureReason.CertificateInvalid;
        if (candidate.PolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) || (candidate.ChainErrors & untrusted) != 0)
            return RemoteTlsFailureReason.CertificateChainUntrusted;
        if (candidate.IsReplacement) return RemoteTlsFailureReason.CertificatePinChanged;
        if (candidate.PolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            return RemoteTlsFailureReason.HostnameMismatch;
        return RemoteTlsFailureReason.CertificateInvalid;
    }

    private static string Describe(string host, int port, FtpsCertificateCandidate? candidate)
    {
        var prefix = $"FTPS could not verify the server identity for {host}:{port}. This is a certificate trust problem, not an FTP password error.";
        if (candidate is null)
            return $"{prefix} The server certificate is missing or unreadable. Ask your hosting provider to correct it.";
        if (!candidate.CanTrust)
            return $"{prefix} The certificate is invalid or cannot be safely trusted ({candidate.PolicyErrors}; {candidate.ChainErrors}; valid until {candidate.ValidUntilUtc:u}). Ask your hosting provider to correct it. TLS will not be bypassed.";
        if (candidate.IsReplacement)
            return $"{prefix} The saved certificate has changed. Connection blocked. Verify the replacement with your hosting provider before deliberately resetting or replacing the saved fingerprint in Advanced certificate settings. Presented SHA-256: {candidate.Sha256}.";
        if (candidate.CanAutoPin)
            return $"{prefix} The certificate chain is valid but its hostname differs. First-use pinning may record this exact certificate after a successful encrypted connection test; manual fingerprint entry is not required.";
        return $"{prefix} The certificate chain is not normally trusted. Automatic trust is not permitted. Ask your hosting provider to correct the certificate; use Advanced certificate settings only if you have independently verified its exact SHA-256.";
    }
}
