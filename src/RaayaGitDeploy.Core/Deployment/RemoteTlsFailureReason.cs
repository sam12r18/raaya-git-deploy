namespace RaayaGitDeploy.Core.Deployment;

/// <summary>Sanitized diagnostics only; never authorizes or relaxes TLS validation.</summary>
public enum RemoteTlsFailureReason
{
    HandshakeUnknown, CertificateMissing, CertificateInvalid,
    CertificateExpiredOrNotYetValid, CertificateRevoked,
    CertificateChainUntrusted, HostnameMismatch, CertificatePinChanged, CertificateRevocationUnavailable
}

public interface IRemoteTlsFailure
{
    RemoteTlsFailureReason Reason { get; }
}
