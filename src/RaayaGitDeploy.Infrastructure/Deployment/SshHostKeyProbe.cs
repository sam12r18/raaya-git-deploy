using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

public sealed record SshProbeEndpoint(string Host,int Port,string Username)
{
    public static SshProbeEndpoint Create(string host,int port,string username)
    {
        host=host.Trim();username=username.Trim();
        if(Uri.CheckHostName(host)==UriHostNameType.Unknown||port is <1 or >65535||string.IsNullOrWhiteSpace(username)||username.Any(char.IsControl))
            throw new ArgumentException("Enter a valid SSH host, port and username before discovering the host key.");
        return new(host.ToLowerInvariant(),port,username);
    }
}

public sealed record SshHostKeyCandidate(SshProbeEndpoint Endpoint,string Algorithm,string Sha256,string LegacyMd5);

public interface ISshHostKeyProbe
{
    Task<SshHostKeyCandidate> DiscoverAsync(SshProbeEndpoint endpoint,CancellationToken ct);
}

/// <summary>Observe only the key presented during SSH key exchange; this session is deliberately never trusted or authenticated.</summary>
public sealed class SshHostKeyProbe : ISshHostKeyProbe
{
    public async Task<SshHostKeyCandidate> DiscoverAsync(SshProbeEndpoint endpoint,CancellationToken ct)
    {
        endpoint=SshProbeEndpoint.Create(endpoint.Host,endpoint.Port,endpoint.Username);
        ct.ThrowIfCancellationRequested();
        // This method has no credential parameter, no credential resolver and no shell/subsystem command.
        // The companion auth client uses the same default ConnectionInfo host-key algorithms.
        using var method=new NoneAuthenticationMethod(endpoint.Username);
        var connection=new ConnectionInfo(endpoint.Host,endpoint.Port,endpoint.Username,method){Timeout=TimeSpan.FromSeconds(15)};
        using var client=new SshClient(connection);
        SshHostKeyCandidate? candidate=null;
        client.HostKeyReceived+=(_,args)=>
        {
            args.CanTrust=false; // Deny BEFORE reading/displaying the candidate. Never send user authentication.
            if(candidate is not null)return;
            var sha=ServerProfilePolicy.NormalizeSshHostKeySha256(args.FingerPrintSHA256);
            if(sha is not null)candidate=new(endpoint,args.HostKeyName,sha,Convert.ToHexString(args.FingerPrint));
        };
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            throw new InvalidOperationException("The untrusted discovery session unexpectedly connected; no host key was accepted.");
        }
        catch(SshConnectionException ex) when(ex.DisconnectReason==DisconnectReason.KeyExchangeFailed&&candidate is not null&&!client.IsConnected)
        {
            timeout.Token.ThrowIfCancellationRequested();
            return SshFirstUseTrust.ValidateCandidate(endpoint,candidate!);
        }
    }
}

/// <summary>Pure checks shared by the UI and tests. No trust store is written by discovery.</summary>
public static class SshFirstUseTrust
{
    public static string? KnownPin(SshProbeEndpoint endpoint,IEnumerable<ServerProfile> savedProfiles,string? manualPin)
    {
        var manual=ServerProfilePolicy.NormalizeSshHostKeySha256(manualPin);
        var pins=savedProfiles.Where(p=>p.Transport==ServerTransportKind.Sftp&&p.Port==endpoint.Port&&
                string.Equals(p.Host.Trim(),endpoint.Host,StringComparison.OrdinalIgnoreCase)&&p.SshHostKeySha256 is not null)
            .Select(p=>ServerProfilePolicy.NormalizeSshHostKeySha256(p.SshHostKeySha256)).Distinct(StringComparer.Ordinal).ToArray();
        if(pins.Length>1)throw new InvalidOperationException("Conflicting saved SSH host keys exist for this endpoint. Connection blocked.");
        if(pins.Length==0)return null;
        if(manual is not null&&!string.Equals(pins[0],manual,StringComparison.Ordinal))
            throw new InvalidOperationException("The SSH host key differs from the saved key. Connection blocked; verify the change with your server administrator.");
        return pins[0]??throw new InvalidOperationException("The saved SSH host key is invalid.");
    }

    public static SshHostKeyCandidate ValidateCandidate(SshProbeEndpoint endpoint,SshHostKeyCandidate candidate,string? manualPin=null)
    {
        if(candidate.Endpoint!=endpoint)throw new InvalidOperationException("The SSH discovery endpoint changed.");
        var pin=ServerProfilePolicy.NormalizeSshHostKeySha256(candidate.Sha256)
            ??throw new InvalidOperationException("SSH discovery returned no valid SHA256 host key.");
        if(candidate.Algorithm.Length is 0 or >128||candidate.Algorithm.Any(char.IsControl)||
            candidate.LegacyMd5.Length!=32||candidate.LegacyMd5.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidOperationException("SSH discovery returned invalid host-key metadata.");
        var manual=ServerProfilePolicy.NormalizeSshHostKeySha256(manualPin);
        if(manual is not null&&!string.Equals(manual,pin,StringComparison.Ordinal))
            throw new InvalidOperationException("The discovered SSH host key differs from the independently supplied fingerprint. Connection blocked.");
        return candidate with{Sha256=pin};
    }
}
