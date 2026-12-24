using RaayaGitDeploy.Core.Git;
namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Reconcile a moving native selection without blocking the next Ctrl/Shift click.</summary>
public static class LatestHistorySelection
{
    public static async Task ReconcileAsync(Func<GitCommitInfo[]> read, Func<GitCommitInfo[],Task> load)
    {
        while (true)
        {
            var snapshot=read();
            await load(snapshot);
            var current=read();
            if (snapshot.Length==current.Length &&
                snapshot.Select(c=>c.Sha).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(current.Select(c=>c.Sha)))
                return;
        }
    }
}
