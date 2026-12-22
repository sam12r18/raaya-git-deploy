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
        IEnumerable<DeploymentPathMapping>? pathMappings = null)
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

        var authenticationMode = transport == ServerTransportKind.Sftp
            ? ServerAuthenticationMode.SshKey
            : ServerAuthenticationMode.ExternalCredentialReference;

        var mappings = DeploymentPathMappings.Normalize(pathMappings, root);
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
            mappings.Count == 0 ? null : mappings);
    }
}
