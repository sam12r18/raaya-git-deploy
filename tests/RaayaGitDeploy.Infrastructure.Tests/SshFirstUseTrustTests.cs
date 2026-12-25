using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class SshFirstUseTrustTests
{
    private static string Pin(byte n)=>Convert.ToBase64String(Enumerable.Repeat(n,32).ToArray()).TrimEnd('=');
    private static ServerProfile Profile(string host,int port,string account,string pin)=>
        ServerProfilePolicy.Create(Guid.NewGuid().ToString("N"),"Synthetic",host,port,account,"/","ssh-password:"+Guid.NewGuid().ToString("N"),ServerTransportKind.Sftp,
            authentication:ServerAuthenticationMode.SshPassword,sshHostKeySha256:pin);

    [Fact]
    public void SavedPinIsHostPortScopedAcrossAccountsAndCannotBeReplaced()
    {
        var endpoint=SshProbeEndpoint.Create(" EXAMPLE.TEST ",22,"new-user");
        Assert.Equal("example.test",endpoint.Host);
        var known=Profile("example.test",22,"old-user",Pin(1));
        Assert.Equal(Pin(1),SshFirstUseTrust.KnownPin(endpoint,[known],null));
        Assert.Equal(Pin(1),SshFirstUseTrust.KnownPin(endpoint,[known],"SHA256:"+Pin(1)));
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.KnownPin(endpoint,[known],Pin(2)));
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.KnownPin(endpoint,[known,Profile("example.test",22,"other-user",Pin(2))],null));
        Assert.Null(SshFirstUseTrust.KnownPin(endpoint,[Profile("other.example.test",22,"old-user",Pin(2)),Profile("example.test",2222,"old-user",Pin(2))],null));
    }

    [Fact]
    public async Task ProfileStoreRejectsChangedKnownHostKeyAcrossSavedAccounts()
    {
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var ct=TestContext.Current.CancellationToken;
        try{
            var store=new JsonServerProfileStore(Path.Combine(folder,"connections.json"));
            var profile=Profile("example.test",22,"first",Pin(1));
            await store.UpsertAsync(profile,ct);
            await store.UpsertAsync(Profile("example.test",22,"second",Pin(1)),ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.UpsertAsync(Profile("example.test",22,"third",Pin(2)),ct));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.UpsertAsync(profile with{SshHostKeySha256=Pin(2)},ct));
            Assert.Equal(2,(await store.LoadAsync(ct)).Count);
        }finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public void DiscoveryCandidateMustMatchReviewedEndpointAndOptionalManualFingerprint()
    {
        var endpoint=SshProbeEndpoint.Create("example.test",22,"user");
        var candidate=new SshHostKeyCandidate(endpoint,"ssh-ed25519","SHA256:"+Pin(1),new string('A',32));
        Assert.Equal(Pin(1),SshFirstUseTrust.ValidateCandidate(endpoint,candidate).Sha256);
        Assert.Equal(Pin(1),SshFirstUseTrust.ValidateCandidate(endpoint,candidate,Pin(1)).Sha256);
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.ValidateCandidate(endpoint,candidate,Pin(2)));
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.ValidateCandidate(endpoint with{Username="other"},candidate));
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.ValidateCandidate(endpoint with{Port=2222},candidate));
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.ValidateCandidate(endpoint,candidate with{LegacyMd5="bad"}));
        Assert.Throws<InvalidOperationException>(()=>SshFirstUseTrust.ValidateCandidate(endpoint,candidate with{Algorithm="bad\nname"}));
    }

    [Fact]
    public void LegacyKnownHostComparisonNeverEnrollsAndRejectsChangedKey()
    {
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var path=Path.Combine(folder,"known-hosts");Directory.CreateDirectory(folder);
        try{
            var verifier=new TofuHostKeyVerifier(path);
            var fingerprint=new string('A',32);
            Assert.True(verifier.IsCompatibleWithKnownKey("example.test",22,fingerprint));
            Assert.False(File.Exists(path)); // discovery cannot enroll a host
            File.WriteAllText(path,$"example.test:22 {fingerprint}\n");
            var before=File.ReadAllText(path);
            Assert.True(verifier.IsCompatibleWithKnownKey("EXAMPLE.TEST",22,fingerprint.ToLowerInvariant()));
            Assert.False(verifier.IsCompatibleWithKnownKey("example.test",22,new string('B',32)));
            Assert.True(verifier.IsCompatibleWithKnownKey("example.test",2222,new string('B',32)));
            Assert.Equal(before,File.ReadAllText(path));
        }finally{Directory.Delete(folder,true);}
    }
}
