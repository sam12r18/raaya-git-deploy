using System.Collections.ObjectModel;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Deployment;

public sealed class DeploymentQueueViewModel
{
    private readonly ObservableCollection<DeploymentQueueItem> _items = [];

    public IReadOnlyList<DeploymentQueueItem> Items => _items;
    public long Version { get; private set; }
    public HistoryQueueContext? HistoryContext { get; private set; }

    public void AddHistorySelection(HistoryDeploymentPreview preview, string targetFingerprint)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFingerprint);
        if (_items.Count != 0) throw new InvalidOperationException("Clear the existing Deploy Queue before adding a history selection.");
        if (preview.Changes.Count == 0) throw new InvalidOperationException("No history files to queue.");
        if (preview.Changes.Any(change => change.Kind is not (GitChangeKind.Modified or GitChangeKind.Deleted)))
            throw new InvalidOperationException("History selection must contain reviewed final HEAD operations.");
        var items = preview.Changes.Select(change => new DeploymentQueueItem(change.Path, DeploymentQueueSource.GitSelection,
            Action: change.Kind == GitChangeKind.Deleted ? DeploymentQueueAction.Delete : DeploymentQueueAction.Upload)).ToArray();
        AddGitChanges(preview.Context.RootPath, preview.Changes);
        HistoryContext = new HistoryQueueContext(new PendingGitRange(preview.Context.RootPath, preview.Context.BranchName,
            preview.Context.HeadSha, preview.Context.HeadSha, items, CanAdvanceBaseline: false), targetFingerprint);
    }

    internal void AddSelectedUploadItems(GitRepositoryContext context, IReadOnlyList<DeploymentQueueItem> selected, string fingerprint)
    {
        if (_items.Count != 0 || selected.Count == 0 || selected.Any(item => item.Action != DeploymentQueueAction.Upload))
            throw new InvalidOperationException("Select upload files from the queue.");
        foreach (var item in selected)
            _items.Add(item with { LocalPath = Path.GetFullPath(item.LocalPath, context.RootPath) });
        HistoryContext = new HistoryQueueContext(new PendingGitRange(context.RootPath, context.BranchName,
            context.HeadSha, context.HeadSha, _items.ToArray(), CanAdvanceBaseline: false), fingerprint);
        Version++;
    }

    /// <summary>Append a verified browser selection atomically, without touching the advanced target or existing files.</summary>
    public int AddProjectFiles(string root, IReadOnlyCollection<string> files)
    {
        RequireNoHistorySelection();
        if (files.Count == 0) throw new InvalidOperationException("Select project files first.");
        var repositoryRoot = Path.GetFullPath(root);
        var planned = _items.ToDictionary(item => Path.GetFullPath(item.LocalPath, repositoryRoot), item => item.Action, StringComparer.OrdinalIgnoreCase);
        var additions = new List<DeploymentQueueItem>();
        foreach (var file in files)
        {
            var full = ProjectFileBrowser.ValidateFile(repositoryRoot, file);
            if (planned.TryGetValue(full, out var action))
            {
                if (action != DeploymentQueueAction.Upload) throw new InvalidOperationException($"This file is already queued for deletion: {file}");
                continue;
            }
            planned.Add(full, DeploymentQueueAction.Upload);
            additions.Add(new DeploymentQueueItem(full, DeploymentQueueSource.ProjectBrowser));
        }
        foreach (var item in additions) _items.Add(item);
        if (additions.Count > 0) Version++;
        return additions.Count;
    }

    internal void AddManualBrowserFiles(string root, IReadOnlyList<string> files)
    {
        if (_items.Count != 0 || files.Count == 0) throw new InvalidOperationException("Select regular project files first.");
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            _items.Add(new DeploymentQueueItem(ProjectFileBrowser.ValidateFile(root, file), DeploymentQueueSource.ManualFile));
        Version++;
    }

    internal void AdoptReviewedUpload(DeploymentQueueViewModel reviewed)
    {
        if (reviewed.HistoryContext is null || reviewed.Items.Count == 0 || reviewed.Items.Any(item => item.Action != DeploymentQueueAction.Upload))
            throw new InvalidOperationException("Invalid direct upload queue.");
        Clear();
        foreach (var item in reviewed.Items) _items.Add(item);
        HistoryContext = reviewed.HistoryContext;
        Version++;
    }

    private void RequireNoHistorySelection()
    {
        if (HistoryContext is not null)
            throw new InvalidOperationException("This queue is pinned to a history selection. Clear it before adding unrelated files.");
    }

    public void AddGitSelection(string localPath) => Add(localPath, DeploymentQueueSource.GitSelection);

    /// <summary>Convert an actual reviewed Git selection without losing delete/rename provenance.</summary>
    public void AddGitChanges(string repositoryRoot, IEnumerable<GitChange> changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changes);
        RequireNoHistorySelection();
        var root = Path.GetFullPath(repositoryRoot);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string FullPath(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            if (Path.IsPathRooted(relativePath)) throw new InvalidOperationException("Git change paths must be repository-relative.");
            var full = Path.GetFullPath(Path.Combine(root, relativePath));
            var relative = Path.GetRelativePath(root, full);
            if (relative == "." || relative == ".." || Path.IsPathRooted(relative) ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("Git change path is outside the repository.");
            return full;
        }

        // Validate the entire selection before mutating the queue.
        var pending = new List<DeploymentQueueItem>();
        foreach (var change in changes)
        {
            switch (change.Kind)
            {
                case GitChangeKind.Conflicted:
                    throw new InvalidOperationException($"Resolve the Git conflict before deployment: {change.Path}");
                case GitChangeKind.Renamed:
                    if (string.IsNullOrWhiteSpace(change.OriginalPath))
                        throw new InvalidOperationException("Renamed file is missing its original path.");
                    pending.Add(new DeploymentQueueItem(FullPath(change.OriginalPath), DeploymentQueueSource.GitSelection, Action: DeploymentQueueAction.Delete));
                    pending.Add(new DeploymentQueueItem(FullPath(change.Path), DeploymentQueueSource.GitSelection));
                    break;
                case GitChangeKind.Deleted:
                    pending.Add(new DeploymentQueueItem(FullPath(change.Path), DeploymentQueueSource.GitSelection, Action: DeploymentQueueAction.Delete));
                    break;
                default:
                    pending.Add(new DeploymentQueueItem(FullPath(change.Path), DeploymentQueueSource.GitSelection));
                    break;
            }
        }

        var planned = _items.ToDictionary(item => Path.GetFullPath(item.LocalPath, root), item => item.Action, comparer);
        var additions = new List<DeploymentQueueItem>();
        foreach (var item in pending)
        {
            if (planned.TryGetValue(item.LocalPath, out var previous))
            {
                if (previous != item.Action) throw new InvalidOperationException("The selected changes would both upload and delete the same path. Clear the queue and review the current changes.");
                continue;
            }
            planned.Add(item.LocalPath, item.Action);
            additions.Add(item);
        }
        foreach (var item in additions) _items.Add(item);
        if (additions.Count > 0) Version++;
    }

    public int AddRepositoryPath(string repositoryRoot, string relativePath, bool generated)
    {
        RequireNoHistorySelection();
        var paths = DeploymentOutputPaths.Expand(repositoryRoot, relativePath);
        var root = Path.GetFullPath(repositoryRoot);
        var input = Path.Combine(root, relativePath.Trim().Replace('\\', Path.DirectorySeparatorChar));
        var source = generated ? DeploymentQueueSource.GeneratedRule :
            Directory.Exists(input) ? DeploymentQueueSource.ManualFolder : DeploymentQueueSource.ManualFile;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var planned = new Dictionary<string, DeploymentQueueAction>(comparer);
        foreach (var item in _items)
        {
            var existing = Path.GetFullPath(item.LocalPath, root);
            if (planned.TryGetValue(existing, out var prior) && prior != item.Action)
                throw new InvalidOperationException("The existing queue contains conflicting actions.");
            planned[existing] = item.Action;
        }
        var additions = new List<DeploymentQueueItem>();
        foreach (var path in paths)
        {
            if (planned.TryGetValue(path, out var action))
            {
                if (action != DeploymentQueueAction.Upload)
                    throw new InvalidOperationException("A selected output path is already queued for deletion. Review the queue first.");
                continue;
            }
            planned.Add(path, DeploymentQueueAction.Upload);
            additions.Add(new DeploymentQueueItem(path, source));
        }
        foreach (var item in additions) _items.Add(item);
        if (additions.Count > 0) Version++;
        return additions.Count;
    }

    public void AddFile(string localPath) => Add(localPath, DeploymentQueueSource.ManualFile);

    public void AddFolder(string localPath) => Add(localPath, DeploymentQueueSource.ManualFolder);

    public void Remove(DeploymentQueueItem item)
    {
        if (_items.Remove(item)) Version++;
        if (_items.Count == 0) HistoryContext = null;
    }

    public void Clear()
    {
        HistoryContext = null;
        if (_items.Count == 0) return;
        _items.Clear();
        Version++;
    }

    private void Add(string localPath, DeploymentQueueSource source)
    {
        RequireNoHistorySelection();
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        var normalizedPath = Normalize(localPath);
        if (_items.Any(item => string.Equals(Normalize(item.LocalPath), normalizedPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _items.Add(new DeploymentQueueItem(normalizedPath, source));
        Version++;
    }

    private static string Normalize(string path)
    {
        var normalized = path.Replace('\\', '/');
        var segments = new List<string>();

        foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == ".." && segments.Count > 0 && segments[^1] != "..")
            {
                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }
}

public sealed record HistoryQueueContext(PendingGitRange Range, string TargetFingerprint);
