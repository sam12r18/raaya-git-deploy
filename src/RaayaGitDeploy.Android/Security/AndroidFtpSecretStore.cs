using global::Android.Content;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Android.Security;

/// <summary>Separate per-target encrypted password storage; neither GitHub nor companion token storage is used.</summary>
public sealed class AndroidFtpSecretStore(Context context) : IDirectFtpSecretStore, IFtpCredentialResolver
{
    private IAccessTokenStore Store(string reference)
    {
        const string prefix = "android-ftp:";
        if (!reference.StartsWith(prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(reference[prefix.Length..], "N", out _))
            throw new ArgumentException("Invalid Android FTP credential reference.", nameof(reference));

        return new ProtectedAccessTokenStore(
            new AndroidKeystoreAccessTokenProtector("raaya_git_deploy_direct_ftp_v1"),
            new AndroidProtectedAccessTokenPersistence(context, "raaya_git_deploy_direct_ftp_secure", reference));
    }

    public Task<string?> ReadAsync(string reference, CancellationToken ct) => Store(reference).GetAccessTokenAsync(ct);
    public Task SaveAsync(string reference, string password, CancellationToken ct) => Store(reference).SaveAccessTokenAsync(password, ct);
    public Task ClearAsync(string reference, CancellationToken ct) => Store(reference).ClearAsync(ct);

    public async ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken ct)
    {
        var password = await ReadAsync(profile.KeyReference, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password)) throw new InvalidOperationException("The selected Android FTP password is unavailable.");
        return new FtpCredential(profile.Username, password);
    }
}
