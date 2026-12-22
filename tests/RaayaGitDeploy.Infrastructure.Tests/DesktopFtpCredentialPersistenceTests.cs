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
