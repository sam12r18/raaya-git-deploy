namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Filesystem-only browser. Enumerates one directory per expansion; never reads file contents.</summary>
public sealed record ProjectFileRow(string RelativePath, string Name, int Depth, bool IsFolder, bool IsExpanded, bool IsSensitive)
{
    public string Label => new string(' ', Depth * 3) + Name;
    public string ExpandGlyph => IsFolder ? (IsExpanded ? "▾" : "▸") : "";
    public string Kind => IsFolder ? "Folder" : IsSensitive ? "Sensitive file" : "File";
}

public sealed class ProjectFileBrowser
{
    private readonly Dictionary<string, IReadOnlyList<ProjectFileRow>> _children = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    public string Root { get; }
    public IReadOnlyCollection<string> Selected => _selected.ToArray();

    public ProjectFileBrowser(string root)
    {
        Root = Path.GetFullPath(root);
        ValidateDirectory(Root, "");
        _children[""] = ReadDirectory("", 0);
    }

    public IReadOnlyList<ProjectFileRow> Rows
    {
        get
        {
            var rows = new List<ProjectFileRow>();
            void Visit(string parent)
            {
                foreach (var row in _children[parent])
                {
                    var expanded = row.IsFolder && _expanded.Contains(row.RelativePath);
                    rows.Add(row with { IsExpanded = expanded });
                    if (expanded) Visit(row.RelativePath);
                }
            }
            Visit("");
            return rows;
        }
    }

    public void Toggle(ProjectFileRow row)
    {
        if (!row.IsFolder) return;
        if (_expanded.Remove(row.RelativePath))
        {
            _expanded.RemoveWhere(path => path.StartsWith(row.RelativePath + "/", StringComparison.OrdinalIgnoreCase));
            return;
        }
        // Re-enumerate on expansion, but never descend into children until requested.
        _children[row.RelativePath] = ReadDirectory(row.RelativePath, row.Depth + 1);
        _expanded.Add(row.RelativePath);
    }

    public void SetSelected(ProjectFileRow row, bool selected)
    {
        if (row.IsFolder) return;
        if (selected) _selected.Add(row.RelativePath); else _selected.Remove(row.RelativePath);
    }
    public void ClearSelection() => _selected.Clear();

    private IReadOnlyList<ProjectFileRow> ReadDirectory(string relative, int depth)
    {
        var path = ValidateDirectory(Root, relative);
        var rows = new List<ProjectFileRow>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var name = Path.GetFileName(entry);
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            FileAttributes attr;
            try { attr = File.GetAttributes(entry); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            if (attr.HasFlag(FileAttributes.ReparsePoint)) continue;
            var isFolder = attr.HasFlag(FileAttributes.Directory);
            var rel = relative.Length == 0 ? name : relative + "/" + name;
            rows.Add(new(rel, name, depth, isFolder, false, !isFolder && IsSensitivePath(rel)));
        }
        // Recheck the directory after enumeration; do not retain entries from a replaced junction.
        ValidateDirectory(Root, relative);
        return rows.OrderByDescending(row => row.IsFolder).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsSensitivePath(string relativePath)
    {
        return relativePath.Replace('\\', '/').Split('/').Any(name =>
            name.Equals(".env", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(".npmrc", StringComparison.OrdinalIgnoreCase) || name.Equals(".pypirc", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(".git-credentials", StringComparison.OrdinalIgnoreCase) || name.Equals("auth.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("credentials.json", StringComparison.OrdinalIgnoreCase) || name.Equals("secrets.json", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("id_rsa", StringComparison.OrdinalIgnoreCase) || name.Equals("id_ed25519", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".key", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".p12", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".keystore", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".jks", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".sqlite3", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase));
    }

    public static string ValidateFile(string root, string relative)
    {
        var path = ValidatePath(root, relative, allowRoot: false);
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.Directory))
            throw new InvalidOperationException($"Choose a regular file, not a folder: {relative}");
        return path;
    }

    private static string ValidateDirectory(string root, string relative)
    {
        var path = ValidatePath(root, relative, allowRoot: true);
        if (!Directory.Exists(path)) throw new InvalidOperationException($"Folder no longer exists: {relative}");
        return path;
    }

    private static string ValidatePath(string root, string relative, bool allowRoot)
    {
        var path = Path.GetFullPath(root);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The selected repository root is a symbolic link or junction.");
        if (relative.Length == 0 && allowRoot) return path;
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || relative.Contains('\\') || Path.IsPathRooted(relative))
            throw new InvalidOperationException("Choose a repository-relative path.");
        foreach (var part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.TrimEnd(' ', '.') != part || part.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected path escapes the repository or contains Git metadata.");
            path = Path.Combine(path, part);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException($"Symbolic links and junctions are excluded: {relative}");
        }
        return path;
    }
}
