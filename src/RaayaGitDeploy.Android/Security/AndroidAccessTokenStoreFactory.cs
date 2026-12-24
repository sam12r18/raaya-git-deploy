using Android.Content;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Security;

/// <summary>
/// Composes the Mobile session boundary so callers cannot accidentally persist a raw token.
/// Validation happens before Keystore protection; persistence receives encrypted bytes only.
/// </summary>
public static class AndroidAccessTokenStoreFactory
{
    public static IAccessTokenStore Create(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var protectedStore = new ProtectedAccessTokenStore(
            new AndroidKeystoreAccessTokenProtector(),
            new AndroidProtectedAccessTokenPersistence(context));
        return new ValidatedAccessTokenStore(protectedStore);
    }

    public static IAccessTokenStore CreateForProjectGitHub(Context context,string projectId)
    {
        if(!Guid.TryParseExact(projectId,"N",out _)) throw new ArgumentException("Invalid project id.");
        return new ValidatedAccessTokenStore(new ProtectedAccessTokenStore(
            new AndroidKeystoreAccessTokenProtector("raaya_git_deploy_project_github_v1"),
            new AndroidProtectedAccessTokenPersistence(context,"raaya_git_deploy_project_github_secure",projectId)));
    }

    public static IAccessTokenStore CreateForManagedGitHub(Context context,long accountId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if(accountId<=0)throw new ArgumentOutOfRangeException(nameof(accountId));
        return new ValidatedAccessTokenStore(new ProtectedAccessTokenStore(
            new AndroidKeystoreAccessTokenProtector("raaya_git_deploy_managed_github_v1"),
            new AndroidProtectedAccessTokenPersistence(context,"raaya_git_deploy_managed_github_secure",accountId.ToString(global::System.Globalization.CultureInfo.InvariantCulture))));
    }

    public static IAccessTokenStore CreateForGitHub(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ValidatedAccessTokenStore(new ProtectedAccessTokenStore(
            new AndroidKeystoreAccessTokenProtector("raaya_git_deploy_direct_github_v1"),
            new AndroidProtectedAccessTokenPersistence(context, "raaya_git_deploy_direct_github_secure", "protected_github_token")));
    }
}

