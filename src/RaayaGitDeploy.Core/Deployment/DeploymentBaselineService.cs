namespace RaayaGitDeploy.Core.Deployment;

public sealed class DeploymentBaselineService(IDeploymentHistoryStore store)
{
    // Legacy ID-only lookup is retained for existing callers/tests. The desktop workflow uses
    // the target-aware overload; an edited destination must never inherit the old baseline.
    public Task<DeploymentHistoryEntry?> GetLastSuccessfulAsync(
        string repositoryPath, string serverProfileId, CancellationToken cancellationToken) =>
        FindAsync(repositoryPath, serverProfileId, null, cancellationToken);

    public Task<DeploymentHistoryEntry?> GetLastForTargetAsync(
        string repositoryPath, ServerProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return FindAsync(repositoryPath, profile.Id, ServerTargetIdentity.Fingerprint(profile), cancellationToken);
    }

    private async Task<DeploymentHistoryEntry?> FindAsync(
        string repositoryPath, string serverProfileId, string? fingerprint, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverProfileId);
        var targetRepository = NormalizeRepositoryPath(repositoryPath);
        var entries = await store.LoadAsync(cancellationToken).ConfigureAwait(false);

        return entries.Where(entry =>
                entry.Succeeded && (entry.ServerTargetFingerprint is null || entry.EventKind == DeploymentHistoryEventKind.BaselineMarked || entry.BaselineAdvanced) &&
                !string.IsNullOrWhiteSpace(entry.RepositoryPath) &&
                !string.IsNullOrWhiteSpace(entry.ToHead) &&
                string.Equals(NormalizeRepositoryPath(entry.RepositoryPath!), targetRepository,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.ServerProfileId, serverProfileId, StringComparison.Ordinal) &&
                (fingerprint is null || (string.Equals(entry.ServerTargetFingerprint, fingerprint, StringComparison.Ordinal) &&
                    (entry.EventKind == DeploymentHistoryEventKind.BaselineMarked || entry.BaselineAdvanced))))
            .OrderByDescending(entry => entry.FinishedAt ?? entry.StartedAt)
            .FirstOrDefault();
    }

    private static string NormalizeRepositoryPath(string path) =>
        Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
