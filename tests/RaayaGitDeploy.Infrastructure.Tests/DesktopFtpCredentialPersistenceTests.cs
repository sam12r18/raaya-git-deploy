using System.Runtime.Versioning;
using RaayaGitDeploy.App.Services;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class DesktopFtpCredentialPersistenceTests
{
    [Fact]
    public async Task SavedPasswordSurvivesNewStoreInstanceAndCannotCrossConnectionIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Real current-user DPAPI requires Windows.");
            return;
        }
        await VerifyWindowsPersistenceAsync();
    }

    [Fact]
    public async Task SshPasswordIsEncryptedAndScopedToExactAuthentication()
    {
        if(!OperatingSystem.IsWindows()){Assert.Skip("Real current-user DPAPI requires Windows.");return;}
        await VerifySshPersistenceAsync();
    }

    [SupportedOSPlatform("windows")]
    private static async Task VerifySshPersistenceAsync()
    {
        var directory=Path.Combine(Path.GetTempPath(),"raaya-ssh-tests",Guid.NewGuid().ToString("N"));
        const string password="Synthetic-SSH-Password-987";
        var token=TestContext.Current.CancellationToken;
        try
        {
            var profile=ServerProfilePolicy.Create("p","Synthetic","example.test",22,"deploy","/",DesktopFtpCredentialStore.NewSshPasswordReference(),ServerTransportKind.Sftp,
                authentication:ServerAuthenticationMode.SshPassword,sshHostKeySha256:Convert.ToBase64String(new byte[32]));
            var store=new DesktopFtpCredentialStore(directory);
            await store.SaveAsync(profile,password,token);
            var profiles=new RaayaGitDeploy.Infrastructure.Deployment.JsonServerProfileStore(Path.Combine(directory,"profiles.json"));
            await profiles.UpsertAsync(profile,token);
            var reloaded=Assert.Single(await profiles.LoadAsync(token));
            var reopened=new DesktopFtpCredentialStore(directory);
            Assert.True(reopened.HasSavedPassword(reloaded));
            Assert.Equal(password,(await reopened.ResolveAsync(reloaded,token)).Password);
            Assert.Equal(password,(await reopened.ResolveAsync(reloaded with{RemoteRoot="/project",UsesProjectDestination=true},token)).Password);
            Assert.DoesNotContain(password,await File.ReadAllTextAsync(profiles.StoragePath,token));
            Assert.Throws<InvalidOperationException>(()=>reopened.UseTemporary(reloaded with{AuthenticationMode=ServerAuthenticationMode.SshKey},password));
            await Assert.ThrowsAsync<InvalidOperationException>(async()=>{_=await reopened.ResolveAsync(reloaded with{Host="other.example.test"},token);});
            await Assert.ThrowsAsync<InvalidOperationException>(async()=>{_=await reopened.ResolveAsync(reloaded with{Username="other"},token);});
            await Assert.ThrowsAsync<InvalidOperationException>(async()=>{_=await reopened.ResolveAsync(reloaded with{Transport=ServerTransportKind.Ftp,AuthenticationMode=ServerAuthenticationMode.ExternalCredentialReference},token);});
            var temporary=reloaded with{KeyReference=DesktopFtpCredentialStore.NewSshPasswordReference()};
            using(reopened.UseTemporary(temporary,password))Assert.Equal(password,(await reopened.ResolveAsync(temporary,token)).Password);
            await Assert.ThrowsAsync<InvalidOperationException>(async()=>{_=await reopened.ResolveAsync(temporary,token);});
            reopened.Delete(reloaded.KeyReference);
            Assert.False(reopened.HasSavedPassword(reloaded));
        } finally {if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }

    [SupportedOSPlatform("windows")]
    private static async Task VerifyWindowsPersistenceAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "raaya-ftp-tests", Guid.NewGuid().ToString("N"));
        const string password = "Synthetic-Test-Password-987";
        var token = TestContext.Current.CancellationToken;
        try
        {
            var first = new DesktopFtpCredentialStore(directory);
            var profile = ServerProfilePolicy.Create("p", "Test", "ftp.example.test", 21, "account", "/", DesktopFtpCredentialStore.NewReference(), ServerTransportKind.Ftps);
            Assert.False(first.HasSavedPassword(profile));
            await first.SaveAsync(profile, password, token);

            var profileStore = new RaayaGitDeploy.Infrastructure.Deployment.JsonServerProfileStore(Path.Combine(directory, "profiles.json"));
            await profileStore.UpsertAsync(profile, token);
            var reloaded = Assert.Single(await profileStore.LoadAsync(token));
            var second = new DesktopFtpCredentialStore(directory);
            Assert.True(second.HasSavedPassword(reloaded));
            Assert.Equal(password, (await second.ResolveAsync(reloaded, token)).Password);
            Assert.Equal(password, (await second.ResolveAsync(reloaded with { RemoteRoot = "/other" }, token)).Password);
            Assert.DoesNotContain(password, await File.ReadAllTextAsync(profileStore.StoragePath, token));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { _ = await second.ResolveAsync(reloaded with { Host = "different.example.test" }, token); });
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { _ = await second.ResolveAsync(reloaded with { Port = 2121 }, token); });
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { _ = await second.ResolveAsync(reloaded with { Username = "different" }, token); });
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { _ = await second.ResolveAsync(reloaded with { Transport = ServerTransportKind.Ftp }, token); });
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
