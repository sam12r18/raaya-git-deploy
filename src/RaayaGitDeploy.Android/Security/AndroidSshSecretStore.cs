using global::Android.Content;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Security;

public sealed class AndroidSshSecretStore(Context context)
{
    private IAccessTokenStore Store(string reference)
    {
        if (!reference.StartsWith("android-ssh:",StringComparison.Ordinal)||!Guid.TryParseExact(reference[12..],"N",out _))
            throw new ArgumentException("Invalid SSH reference.");
        return new ProtectedAccessTokenStore(
            new AndroidKeystoreAccessTokenProtector("raaya_git_deploy_ssh_v1"),
            new AndroidProtectedAccessTokenPersistence(context,"raaya_git_deploy_ssh_secure",reference));
    }
    public async Task<DirectSshCredentials> ReadAsync(string reference,CancellationToken ct)
        => DirectSshCredentials.Decode(await Store(reference).GetAccessTokenAsync(ct)??throw new InvalidOperationException("SSH credentials unavailable."));
    public Task SaveAsync(string reference,DirectSshCredentials credentials,CancellationToken ct) => Store(reference).SaveAccessTokenAsync(credentials.Encode(),ct);
    public Task ClearAsync(string reference,CancellationToken ct)=>Store(reference).ClearAsync(ct);
}
