using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Deployment;

/// <summary>History belongs to the repository, not a server name (servers can be shared).</summary>
public static class ProjectDeploymentHistory
{
    public static bool SameRepository(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            if (!Path.IsPathFullyQualified(left) || !Path.IsPathFullyQualified(right)) return false;
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public static IReadOnlyList<DeploymentHistoryEntry> ForRepository(IEnumerable<DeploymentHistoryEntry> entries, string? root) =>
        entries.Where(entry => SameRepository(entry.RepositoryPath, root)).OrderByDescending(entry => entry.StartedAt).ToArray();
}

/// <summary>One UI scope, independent of global storage. A late read can never attach to a new project.</summary>
public sealed class ProjectDeploymentHistoryScope
{
    private long _generation;
    public string? RepositoryPath { get; private set; }
    public IReadOnlyList<DeploymentHistoryEntry> Entries { get; private set; } = [];
    public bool SelectProject(string? root)
    {
        if ((root is null && RepositoryPath is null) || ProjectDeploymentHistory.SameRepository(root, RepositoryPath)) return false;
        RepositoryPath = root;
        Entries = [];
        _generation++;
        return true;
    }
    public long BeginRead() => ++_generation;
    public bool Apply(long generation, IEnumerable<DeploymentHistoryEntry> entries)
    {
        if (generation != _generation) return false;
        Entries = ProjectDeploymentHistory.ForRepository(entries, RepositoryPath);
        return true;
    }
}

public sealed record DeploymentHistoryRow(DeploymentHistoryEntry Entry)
{
    public string Id => Entry.Id;
    public string Target => Entry.ServerDisplayName;
    public string Date => Entry.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string Revision => $"{Entry.Branch ?? "Manual"} · {(Entry.ToHead is { Length: > 0 } sha ? sha[..Math.Min(8, sha.Length)] : "No commit pin")}";
    public string FullRevision => Entry.ToHead ?? "No commit pin";
    public string Status => Entry.EventKind == DeploymentHistoryEventKind.BaselineMarked ? "Baseline" : Entry.Succeeded ? "Succeeded" : Entry.FailedCount + Entry.BlockedCount > 0 ? (Entry.UploadedCount > 0 ? "Partial" : "Incomplete") : "Skipped / incomplete";
    public string Summary => Entry.Summary;
    public string Baseline => Entry.BaselineAdvanced ? "Baseline advanced" : "Baseline unchanged";
    public int Retryable => Entry.Items.Count(item => item.Operation.Kind == DeploymentOperationKind.Upload && item.Status is DeploymentItemStatus.Failed or DeploymentItemStatus.Blocked);
}

public sealed record DeploymentHistoryFileRow(DeploymentItemResult Item, string Root)
{
    public string LocalPath => string.IsNullOrWhiteSpace(Item.Operation.LocalPath) ? "No local file" : Path.GetRelativePath(Root, Item.Operation.LocalPath).Replace('\\', '/');
    public string FullLocalPath => Item.Operation.LocalPath;
    public string RemotePath => string.IsNullOrWhiteSpace(Item.Operation.RemotePath) ? "No remote destination" : Item.Operation.RemotePath;
    public string Kind => Item.Operation.Kind.ToString();
    public string Status => Item.Status.ToString();
    public string Reason => Item.Error ?? Item.Operation.SkipReason ?? "";
}
