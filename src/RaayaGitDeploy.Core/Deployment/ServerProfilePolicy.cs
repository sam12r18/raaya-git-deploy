namespace RaayaGitDeploy.Core.Deployment;

/// <summary>
/// Keeps transport-specific defaults and profile validation at the server-profile boundary.
/// Deployment planning/history must remain transport-neutral.
/// </summary>
public static class ServerProfilePolicy
{
    public static int DefaultPort(ServerTransportKind transport) => transport switch
    {
        ServerTransportKind.Sftp => 22,
        ServerTransportKind.Ftp => 21,
        ServerTransportKind.Ftps => 21,
        _ => throw new ArgumentOutOfRangeException(nameof(transport), transport, null)
    };

    public static ServerProfile Create(
        string id,
        string displayName,
        string host,
        int? port,
        string username,
        string remoteRoot,
        string credentialReference,
        ServerTransportKind transport,
        IEnumerable<DeploymentPathMapping>? pathMappings = null,
        string? ftpsCertificateSha256 = null,
        bool ftpsCertificateAutoPinned = false,
        ServerAuthenticationMode? authentication = null,
        string? sshHostKeySha256 = null)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Profile id is required.", nameof(id));
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("Profile name is required.", nameof(displayName));
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Host is required.", nameof(host));
        if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("Username is required.", nameof(username));
        if (string.IsNullOrWhiteSpace(remoteRoot)) throw new ArgumentException("Remote root is required.", nameof(remoteRoot));
        if (string.IsNullOrWhiteSpace(credentialReference)) throw new ArgumentException("Credential reference is required.", nameof(credentialReference));

        if (Uri.CheckHostName(host.Trim()) == UriHostNameType.Unknown)
            throw new ArgumentException("Enter a host name or IP address without a URL scheme, path, or port.", nameof(host));

        var root = remoteRoot.Trim().Replace('\\', '/');
        if (!root.StartsWith("/", StringComparison.Ordinal) || root.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment is "." or ".."))
            throw new ArgumentException("Remote root must be an absolute path visible to the FTP/SSH account, for example / or /public_html.", nameof(remoteRoot));

        var resolvedPort = port ?? DefaultPort(transport);
        if (resolvedPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");

        var authenticationMode = authentication ?? (transport == ServerTransportKind.Sftp
            ? ServerAuthenticationMode.SshKey
            : ServerAuthenticationMode.ExternalCredentialReference);
        var sshPin=NormalizeSshHostKeySha256(sshHostKeySha256);
        ValidateAuthentication(transport,authenticationMode,credentialReference.Trim(),sshPin);

        var mappings = DeploymentPathMappings.Normalize(pathMappings, root);
        var pin = NormalizeFtpsCertificateSha256(ftpsCertificateSha256);
        if (pin is not null && transport != ServerTransportKind.Ftps)
            throw new ArgumentException("A verified TLS certificate fingerprint is only valid for explicit FTPS.", nameof(ftpsCertificateSha256));
        if (ftpsCertificateAutoPinned && pin is null)
            throw new ArgumentException("An automatic FTPS trust decision requires a certificate fingerprint.", nameof(ftpsCertificateAutoPinned));
        return new ServerProfile(
            id.Trim(),
            displayName.Trim(),
            host.Trim(),
            resolvedPort,
            username.Trim(),
            root,
            authenticationMode,
            credentialReference.Trim(),
            transport,
            mappings.Count == 0 ? null : mappings,
            pin,
            ftpsCertificateAutoPinned,
            SshHostKeySha256:sshPin);
    }
    public static string? NormalizeSshHostKeySha256(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        var pin=value.Trim();
        if(pin.StartsWith("SHA256:",StringComparison.Ordinal))pin=pin[7..];
        try
        {
            var bytes=Convert.FromBase64String(pin.TrimEnd('=')+"=");
            var canonical=Convert.ToBase64String(bytes).TrimEnd('=');
            if(bytes.Length!=32||canonical!=pin.TrimEnd('='))throw new FormatException();
            return canonical;
        }
        catch(FormatException){throw new ArgumentException("Enter the independently verified SSH SHA256 host-key fingerprint (OpenSSH format).");}
    }

    public static bool IsSshPasswordReference(string? reference)=>
        reference is not null&&reference.StartsWith("ssh-password:",StringComparison.Ordinal)&&Guid.TryParseExact(reference[13..],"N",out _);

    public static void ValidateAuthentication(ServerTransportKind transport,ServerAuthenticationMode mode,string reference,string? sshPin)
    {
        if(transport==ServerTransportKind.Sftp&&mode==ServerAuthenticationMode.SshPassword)
        {
            if(!IsSshPasswordReference(reference)||NormalizeSshHostKeySha256(sshPin) is null)
                throw new ArgumentException("SFTP password authentication requires a protected password reference and verified SSH SHA256 host key.");
        }
        else if((transport==ServerTransportKind.Sftp?mode!=ServerAuthenticationMode.SshKey:mode!=ServerAuthenticationMode.ExternalCredentialReference)||sshPin is not null||IsSshPasswordReference(reference))
            throw new ArgumentException("The selected authentication method does not match the transport.");
    }

    public static bool SshPasswordHostKeyMatches(ServerProfile profile,string? presented)
    {
        if(profile.Transport!=ServerTransportKind.Sftp||profile.AuthenticationMode!=ServerAuthenticationMode.SshPassword)return false;
        try
        {
            var expected=NormalizeSshHostKeySha256(profile.SshHostKeySha256);
            return expected is not null&&string.Equals(expected,NormalizeSshHostKeySha256(presented),StringComparison.Ordinal);
        }
        catch(ArgumentException){return false;}
    }

    public static string? NormalizeFtpsCertificateSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = string.Concat(value.Where(c => c != ':' && c != '-' && !char.IsWhiteSpace(c))).ToUpperInvariant();
        if (normalized.Length != 64 || normalized.Any(c => !Uri.IsHexDigit(c)))
            throw new ArgumentException("Enter the certificate SHA-256 fingerprint (64 hexadecimal digits).", nameof(value));
        return normalized;
    }

    /// <summary>A saved password or verified certificate must not silently cross account or protocol boundaries.</summary>
    public static bool HasSameConnection(ServerProfile profile, string host, int port, string username, ServerTransportKind transport) =>
        string.Equals(profile.Host, host.Trim(), StringComparison.OrdinalIgnoreCase) &&
        profile.Port == port && string.Equals(profile.Username, username.Trim(), StringComparison.Ordinal) &&
        profile.Transport == transport;
}
