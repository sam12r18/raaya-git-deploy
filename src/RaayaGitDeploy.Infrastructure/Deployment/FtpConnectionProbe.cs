using FluentFTP.Exceptions;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

public enum FtpProbeStage { SavedProfile, Credentials, ConnectAndLogin, RootListing, Cleanup, Complete }
public enum FtpProbeFailure { None, CredentialUnavailable, Dns, ConnectionRefused, Timeout, Network, Tls, ExplicitTlsUnavailable, LoginRejected, PathRejected, DataChannel, CommandRejected, ListingParser, Access, Unknown }

/// <summary>Read-only probe output; only fixed types and validated FTP status codes, never raw exception text.</summary>
public sealed record FtpConnectionProbeResult(bool Succeeded, FtpProbeStage Stage, FtpProbeFailure Failure,
    int? EntryCount = null, string? ReplyCode = null, RemoteTlsFailureReason? TlsReason = null, string? ExceptionType = null,
    FtpCertificateEvidence? Certificate = null)
{
    internal static FtpConnectionProbeResult FromException(FtpProbeStage stage, Exception exception)
    {
        var chain = new List<Exception>();
        for (Exception? current = exception; current is not null && chain.Count < 12; current = current.InnerException)
            chain.Add(current);
        var typedTls = chain.OfType<IRemoteTlsFailure>().FirstOrDefault();
        var certificate = chain.OfType<FtpsCertificateRejectedException>().FirstOrDefault()?.Candidate;
        var command = chain.OfType<FtpCommandException>().FirstOrDefault();
        var code = command?.CompletionCode;
        if (code is not {Length: 3} || !code.All(c => c is >= '0' and <= '9')) code = null;
        var socket = chain.OfType<SocketException>().FirstOrDefault();
        var socketError = socket?.SocketErrorCode;
        var failure = stage == FtpProbeStage.Credentials ? FtpProbeFailure.CredentialUnavailable
            : typedTls is not null || chain.Any(e => e is AuthenticationException or FtpInvalidCertificateException) ? FtpProbeFailure.Tls
            : chain.Any(e => e is FtpSecurityNotAvailableException) ? FtpProbeFailure.ExplicitTlsUnavailable
            : chain.Any(e => e is FtpAuthenticationException) || code == "530" ? FtpProbeFailure.LoginRejected
            : code is "425" or "426" ? FtpProbeFailure.DataChannel
            : stage == FtpProbeStage.RootListing && code is ("450" or "550" or "553") ? FtpProbeFailure.PathRejected
            : socketError is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain ? FtpProbeFailure.Dns
            : socketError == SocketError.ConnectionRefused ? FtpProbeFailure.ConnectionRefused
            : socketError == SocketError.TimedOut || chain.Any(e => e is TimeoutException or OperationCanceledException) ? FtpProbeFailure.Timeout
            : socket is not null ? FtpProbeFailure.Network
            : chain.Any(e => e is FtpListParseException) ? FtpProbeFailure.ListingParser
            : chain.Any(e => e is UnauthorizedAccessException) ? FtpProbeFailure.Access
            : command is not null ? FtpProbeFailure.CommandRejected
            : FtpProbeFailure.Unknown;
        var typeName = (socket ?? (Exception?)command ?? chain[^1]).GetType().Name;
        if (typeName.Length > 80 || typeName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) typeName = "Exception";
        return new(false, stage, failure, ReplyCode: code,
            TlsReason: failure == FtpProbeFailure.Tls ? typedTls?.Reason ?? RemoteTlsFailureReason.HandshakeUnknown : null,
            ExceptionType: typeName,
            Certificate: failure == FtpProbeFailure.Tls && certificate is not null ? new(
                certificate.PolicyErrors, certificate.ChainErrors, certificate.Sha256,
                certificate.ValidFromUtc, certificate.ValidUntilUtc) : null);
    }
}

/// <summary>Fixed validation flags and public leaf fingerprint/dates; no arbitrary certificate names or server text.</summary>
public sealed record FtpCertificateEvidence(SslPolicyErrors PolicyErrors, X509ChainStatusFlags ChainErrors, string Sha256,
    DateTimeOffset ValidFromUtc, DateTimeOffset ValidUntilUtc);
