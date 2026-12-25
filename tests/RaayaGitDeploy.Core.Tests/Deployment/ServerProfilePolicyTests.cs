using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Core.Tests.Deployment;

public sealed class ServerProfilePolicyTests
{
    [Theory]
    [InlineData(ServerTransportKind.Sftp, 22)]
    [InlineData(ServerTransportKind.Ftp, 21)]
    [InlineData(ServerTransportKind.Ftps, 21)]
    public void DefaultPort_UsesTransportConvention(ServerTransportKind transport, int expectedPort)
    {
        Assert.Equal(expectedPort, ServerProfilePolicy.DefaultPort(transport));
    }

    [Fact]
    public void Create_PreservesTransportAndUsesDefaultPort()
    {
        var profile = ServerProfilePolicy.Create(
            "cpanel",
            "cPanel production",
            "ftp.example.com",
            null,
            "deploy-user",
            "/public_html",
            "credential:cpanel-production",
            ServerTransportKind.Ftps);

        Assert.Equal(ServerTransportKind.Ftps, profile.Transport);
        Assert.Equal(21, profile.Port);
        Assert.Equal("credential:cpanel-production", profile.KeyReference);
    }

    [Theory]
    [InlineData("https://ftp.example.com")]
    [InlineData("ftp.example.com/public_html")]
    [InlineData("ftp.example.com:21")]
    public void Create_rejects_url_in_host_field(string host)
    {
        Assert.Throws<ArgumentException>(() => ServerProfilePolicy.Create(
            "server", "Server", host, 21, "user", "/", "credential:server", ServerTransportKind.Ftps));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void Create_RejectsInvalidPort(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ServerProfilePolicy.Create(
            "server", "Server", "example.com", port, "user", "/app", "credential:server", ServerTransportKind.Ftp));
    }
    [Fact]
    public void Create_NormalizesVerifiedPinForFtpsOnly()
    {
        var colonSeparated = string.Join(":", Enumerable.Repeat("aB", 32));
        var profile = ServerProfilePolicy.Create("server", "Server", "ftp.example.com", 21, "user", "/", "credential:server", ServerTransportKind.Ftps, ftpsCertificateSha256: colonSeparated);
        Assert.Equal(string.Concat(Enumerable.Repeat("AB", 32)), profile.FtpsCertificateSha256);
        Assert.Throws<ArgumentException>(() => ServerProfilePolicy.Create("server", "Server", "ftp.example.com", 21, "user", "/", "credential:server", ServerTransportKind.Ftp, ftpsCertificateSha256: colonSeparated));
        Assert.Throws<ArgumentException>(() => ServerProfilePolicy.Create("server", "Server", "ftp.example.com", 21, "user", "/", "credential:server", ServerTransportKind.Ftps, ftpsCertificateSha256: "not-a-fingerprint"));
    }

    [Fact]
    public void CredentialScopeIgnoresRootButRejectsChangedAccountHostPortOrProtocol()
    {
        var profile = ServerProfilePolicy.Create("server", "Server", "ftp.example.com", 21, "user", "/", "credential:server", ServerTransportKind.Ftps);
        Assert.True(ServerProfilePolicy.HasSameConnection(profile, "FTP.EXAMPLE.COM", 21, "user", ServerTransportKind.Ftps));
        Assert.False(ServerProfilePolicy.HasSameConnection(profile, "other.example.com", 21, "user", ServerTransportKind.Ftps));
        Assert.False(ServerProfilePolicy.HasSameConnection(profile, "ftp.example.com", 22, "user", ServerTransportKind.Ftps));
        Assert.False(ServerProfilePolicy.HasSameConnection(profile, "ftp.example.com", 21, "another-user", ServerTransportKind.Ftps));
        Assert.False(ServerProfilePolicy.HasSameConnection(profile, "ftp.example.com", 21, "user", ServerTransportKind.Ftp));
    }
    [Fact]
    public void SshPassword_RequiresOpaqueReferenceAndVerifiedHostKey()
    {
        var pin=Convert.ToBase64String(new byte[32]).TrimEnd('=');
        var otherPin=Convert.ToBase64String(Enumerable.Repeat((byte)1,32).ToArray()).TrimEnd('=');
        var reference="ssh-password:"+Guid.NewGuid().ToString("N");
        ServerProfile Create(string refValue,string? pinValue,ServerTransportKind protocol=ServerTransportKind.Sftp)=>
            ServerProfilePolicy.Create("p","Test","example.test",22,"account","/",refValue,protocol,
                authentication:ServerAuthenticationMode.SshPassword,sshHostKeySha256:pinValue);
        var profile=Create(reference,"SHA256:"+pin);
        Assert.Equal(pin,profile.SshHostKeySha256);
        Assert.Equal(ServerAuthenticationMode.SshPassword,profile.AuthenticationMode);
        Assert.True(ServerProfilePolicy.SshPasswordHostKeyMatches(profile,pin));
        Assert.False(ServerProfilePolicy.SshPasswordHostKeyMatches(profile,otherPin));
        Assert.False(ServerProfilePolicy.SshPasswordHostKeyMatches(profile,"not-a-pin"));
        Assert.Throws<ArgumentException>(()=>Create(reference,null));
        Assert.Throws<ArgumentException>(()=>Create("plain-secret",pin));
        Assert.Throws<ArgumentException>(()=>Create(reference,pin,ServerTransportKind.Ftps));
        var key=ServerProfilePolicy.Create("p","Test","example.test",22,"account","/","private-key-path",ServerTransportKind.Sftp);
        Assert.Equal(ServerAuthenticationMode.SshKey,key.AuthenticationMode);
        Assert.False(ServerProfilePolicy.SshPasswordHostKeyMatches(key,pin));
        Assert.Equal(ServerTargetIdentity.Fingerprint(key),ServerTargetIdentity.Fingerprint(profile));
    }
}
