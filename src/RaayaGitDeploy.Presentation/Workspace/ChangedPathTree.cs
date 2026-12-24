using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>A repository-relative tree containing only the currently reviewed changed files.</summary>
public sealed record ChangedPathRow(string Path, string Name, int Depth, bool IsFolder, string Kind,
    IReadOnlyList<object> Files, bool IsExpanded, string? HistoryTooltip = null, GitChangeKind? KindForColor = null)
{
    public string Tooltip => HistoryTooltip ?? Path;
    public string IconGlyph => IsFolder ? "\uE8B7" : "\uE8A5";
    public double Indent => Depth * 16;
    public string Chevron => IsFolder ? (IsExpanded ? "▾" : "▸") : "";
    public GitChangeKind? VisualKind => IsFolder ? null : KindForColor ?? (Files.FirstOrDefault() switch
    {
        GitChange git => git.Kind,
        ChangeItemViewModel vm => vm.Kind,
        _ => null
    });
    public string Label => new string(' ', Depth * 3) + (IsFolder ? (IsExpanded ? "▾  " : "▸  ") : "    ") + Name;
}

public static class ChangedPathTree
{
    public static IReadOnlyList<ChangedPathRow> Build(IEnumerable<object> changes, IReadOnlySet<string> collapsed,
        Func<GitChange, string>? historyKind = null, Func<GitChange, string>? historyTooltip = null, Func<GitChange, GitChangeKind>? historyVisualKind = null)
    {
        var entries = changes.Select(change => (Change: change, Path: change switch
        {
            GitChange git => git.Path,
            ChangeItemViewModel vm => vm.Path,
            _ => throw new ArgumentException("Unsupported path item.")
        })).ToArray();
        var rows = new List<ChangedPathRow>();
        void Visit(string prefix, int depth, IEnumerable<(object Change, string Path)> descendants)
        {
            var grouped = descendants.GroupBy(entry => entry.Path[prefix.Length..].Split('/')[0], StringComparer.Ordinal)
                .Select(group => (Name: group.Key, Items: group.ToArray()))
                .OrderByDescending(group => group.Items.Any(item => item.Path.Length > prefix.Length + group.Name.Length))
                .ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var group in grouped)
            {
                var path = prefix + group.Name;
                var folders = group.Items.Where(item => item.Path.Length > path.Length).ToArray();
                var files = group.Items.Where(item => item.Path == path).ToArray();
                if (folders.Length > 0)
                {
                    var expanded = !collapsed.Contains(path);
                    rows.Add(new(path, group.Name, depth, true, $"{folders.Length} files", folders.Select(item => item.Change).ToArray(), expanded));
                    if (expanded) Visit(path + "/", depth + 1, folders);
                }
                foreach (var file in files)
                {
                    var state = file.Change switch { GitChange git => historyKind?.Invoke(git) ?? git.Kind.ToString(), ChangeItemViewModel vm => vm.Kind.ToString(), _ => "" };
                    rows.Add(new(path, group.Name, depth, false, state, new[] { file.Change }, false,
                        file.Change is GitChange history ? historyTooltip?.Invoke(history) : null,
                        file.Change is GitChange historyColor ? historyVisualKind?.Invoke(historyColor) : null));
                }
            }
        }
        Visit("", 0, entries);
        return rows;
    }

    public static IReadOnlyList<T> SelectFiles<T>(IEnumerable<ChangedPathRow> selection) => selection.SelectMany(row => row.Files).OfType<T>().Distinct().ToArray();
}
