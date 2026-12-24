using FluentFTP.Exceptions;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>Retry only an unsupported metadata command with LIST on the existing authenticated connection.</summary>
public static class FtpListingFallback
{
    public static bool IsUnsupported(FtpCommandException e) => e.CompletionCode is "500" or "501" or "502" or "504";

    public static async Task<T> GetAsync<T>(Func<Task<T>> normal, Func<Task<T>> forceList)
    {
        try { return await normal().ConfigureAwait(false); }
        catch (FtpCommandException e) when (IsUnsupported(e))
        {
            return await forceList().ConfigureAwait(false);
        }
    }
}
