namespace RaayaGitDeploy.Core.Deployment;

public sealed class DeploymentPlanner
{
    public DeploymentPlan Plan(
        string repositoryRoot,
        string remoteRoot,
        IEnumerable<string> localPaths,
        bool dryRun = false)
    {
        ArgumentNullException.ThrowIfNull(localPaths);

        return Plan(
            repositoryRoot,
            remoteRoot,
            localPaths.Select(path => new DeploymentQueueItem(
                path,
                DeploymentQueueSource.GitSelection)),
            dryRun);
    }

    public DeploymentPlan Plan(
        string repositoryRoot,
        string remoteRoot,
        IEnumerable<DeploymentQueueItem> items,
        bool dryRun = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteRoot);
        ArgumentNullException.ThrowIfNull(items);

        var normalizedRepositoryRoot = Path.GetFullPath(repositoryRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedRemoteRoot = NormalizeRemoteRoot(remoteRoot);
        var operations = new List<DeploymentOperation>();

        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentException.ThrowIfNullOrWhiteSpace(item.LocalPath);

            var normalizedLocalPath = Path.IsPathRooted(item.LocalPath)
                ? Path.GetFullPath(item.LocalPath)
                : Path.GetFullPath(Path.Combine(normalizedRepositoryRoot, item.LocalPath));
            var relativePath = Path.GetRelativePath(normalizedRepositoryRoot, normalizedLocalPath);

            if (relativePath == "." || IsOutsideRepository(relativePath))
            {
                throw new InvalidOperationException(
                    $"Deployment path must remain inside the repository root: {item.LocalPath}");
            }

            var remotePath = string.IsNullOrWhiteSpace(item.RemotePath)
                ? MapRemotePath(normalizedRemoteRoot, relativePath)
                : ValidateExplicitRemotePath(normalizedRemoteRoot, item.RemotePath);

            var kind = item.Action switch
            {
                DeploymentQueueAction.Upload => DeploymentOperationKind.Upload,
                DeploymentQueueAction.Delete => DeploymentOperationKind.Delete,
                _ => throw new ArgumentOutOfRangeException(nameof(item.Action), item.Action, "Unsupported deployment queue action.")
            };

            operations.Add(new DeploymentOperation(kind, normalizedLocalPath, remotePath));
        }

        return new DeploymentPlan(operations, dryRun);
    }

    public DeploymentPlan Plan(
        string repositoryRoot, ServerProfile profile, IEnumerable<DeploymentQueueItem> items, bool dryRun = false,
        IReadOnlyList<string>? exclusions = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(items);
        var rules = DeploymentPathMappings.Normalize(profile.PathMappings, profile.RemoteRoot);
        var excluded=ProjectPathExclusions.Normalize(exclusions);
        if (rules.Count == 0&&excluded.Count==0) return Plan(repositoryRoot, profile.RemoteRoot, items, dryRun);
        var root = Path.GetFullPath(repositoryRoot);
        // Validate every local path with the existing containment planner, then apply the chosen mapping.
        var queued = items.ToArray();
        var unmapped = Plan(root, profile.RemoteRoot, queued.Select(item=>item with { RemotePath = null }), dryRun);
        var mapped = new List<DeploymentOperation>();
        var destinations = new HashSet<string>(StringComparer.Ordinal);
        for (var i=0;i<queued.Length;i++)
        {
            var relative = Path.GetRelativePath(root, unmapped.Operations[i].LocalPath);
            if(ProjectPathExclusions.Match(excluded,relative) is {} exclusion)
            {
                mapped.Add(new(DeploymentOperationKind.Skip,unmapped.Operations[i].LocalPath,string.Empty,ProjectPathExclusions.Reason(exclusion),ProjectExcluded:true));
                continue;
            }
            if(rules.Count==0)
            {
                mapped.Add(Plan(root,profile.RemoteRoot,[queued[i]],dryRun).Operations[0]);
                continue;
            }
            var (destination, protectedReason) = DeploymentPathMappings.ResolveForPlan(rules, relative);
            if (protectedReason is not null)
            {
                // A protected path is never assigned a destination or transferred. Preserve its
                // exact reason in the same partial-deployment report as an unmapped file.
                mapped.Add(new DeploymentOperation(DeploymentOperationKind.Skip, unmapped.Operations[i].LocalPath,
                    string.Empty, protectedReason));
                continue;
            }
            if (!string.IsNullOrWhiteSpace(queued[i].RemotePath) &&
                !string.Equals(queued[i].RemotePath, destination, StringComparison.Ordinal))
                throw new InvalidOperationException("Explicit remote path conflicts with the configured folder mapping.");
            if (destination is null)
            {
                mapped.Add(new DeploymentOperation(DeploymentOperationKind.Skip, unmapped.Operations[i].LocalPath, string.Empty,
                    "No destination folder mapping for: " + relative.Replace('\\', '/')));
                continue;
            }
            if (!destinations.Add(destination))
                throw new InvalidOperationException($"Multiple local operations map to the same remote file: {destination}");
            mapped.Add(unmapped.Operations[i] with { RemotePath = ValidateExplicitRemotePath(NormalizeRemoteRoot(profile.RemoteRoot), destination) });
        }
        return new DeploymentPlan(mapped, dryRun);
    }

    private static string MapRemotePath(string normalizedRemoteRoot, string relativePath)
    {
        var remoteRelativePath = relativePath.Replace('\\', '/');
        return normalizedRemoteRoot.Length == 0
            ? $"/{remoteRelativePath}"
            : $"{normalizedRemoteRoot}/{remoteRelativePath}";
    }

    private static string ValidateExplicitRemotePath(string normalizedRemoteRoot, string remotePath)
    {
        var normalized = NormalizeRemoteRoot(remotePath);
        if (normalizedRemoteRoot.Length == 0)
            return normalized.Length == 0 ? "/" : normalized;

        if (!string.Equals(normalized, normalizedRemoteRoot, StringComparison.Ordinal) &&
            !normalized.StartsWith($"{normalizedRemoteRoot}/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Remote deployment path must remain inside the configured remote root: {remotePath}");
        }

        return normalized;
    }

    private static bool IsOutsideRepository(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
            return true;

        return relativePath.Equals("..", StringComparison.Ordinal)
            || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static string NormalizeRemoteRoot(string remoteRoot)
    {
        var normalized = remoteRoot.Replace('\\', '/');
        if (!normalized.StartsWith("/", StringComparison.Ordinal))
            throw new ArgumentException("Remote root must be an absolute POSIX path.", nameof(remoteRoot));

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."))
            throw new ArgumentException("Remote root must not contain traversal segments.", nameof(remoteRoot));

        return segments.Length == 0 ? string.Empty : $"/{string.Join('/', segments)}";
    }
}
