namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Filesystem-only browser. Enumerates one directory per expansion; never reads file contents.</summary>
public sealed record ProjectFileRow(string RelativePath, string Name, int Depth, bool IsFolder, bool IsExpanded, bool IsSensitive, DateTime? LastModifiedLocal=null) : System.ComponentModel.INotifyPropertyChanged
{
    private bool? _isChecked = false;
    public bool? IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsChecked)));
        }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Label => new string(' ', Depth * 3) + Name;
    public string ExpandGlyph => IsFolder ? (IsExpanded ? "▾" : "▸") : "";
    public string Kind => IsFolder ? "Folder" : IsSensitive ? "Sensitive file" : "File";
    public bool IsFile => !IsFolder;
    public double Indent => Math.Clamp(Depth, 0, 15) * 14d;
    public double IndentOpacity => Depth > 0 ? 0.65 : 0;
    public double ExpandOpacity => IsFolder ? 1 : 0;
    public double EditorOpacity => IsFile ? 1 : 0;
    public string IconGlyph => IsFolder ? "\uE8B7" : "\uE8A5";
    public string SensitiveLabel => IsSensitive ? "Sensitive" : "";
    public string ModifiedLabel => IsFolder?"":LastModifiedLocal?.ToString("yyyy-MM-dd HH:mm",System.Globalization.CultureInfo.InvariantCulture)??"—";
    public string FormatIconLabel => IsFolder?"":TypeBadge.Length==0?"FILE":TypeBadge;
    public string TypeBadge => IsFolder ? "" : Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".php" => "PHP", ".cs" => "C#", ".js" or ".mjs" or ".cjs" => "JS", ".ts" or ".tsx" => "TS",
        ".jsx" => "JSX", ".vue" => "VUE", ".html" or ".htm" => "HTML", ".css" or ".scss" or ".sass" => "CSS",
        ".json" => "JSON", ".xml" or ".xaml" => "XML", ".py" => "PY", ".java" => "JAVA", ".kt" or ".kts" => "KT",
        ".sql" => "SQL", ".md" => "MD", ".yml" or ".yaml" => "YAML", ".ps1" => "PS",
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".ico" => "IMG",
        ".pdf" => "PDF", ".zip" or ".rar" or ".7z" => "ZIP",
        _ => ""
    };
}

public sealed class ProjectFileBrowser
{
    private readonly Dictionary<string, IReadOnlyList<ProjectFileRow>> _children = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _folderInventories = new(StringComparer.OrdinalIgnoreCase);
    public const int MaximumSelectionFiles = 10000;
    public string Root { get; }
    public int LastInvalidatedSelectionCount { get; private set; }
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
                    rows.Add(row with { IsExpanded = expanded, IsChecked = SelectionState(row) });
                    if (expanded) Visit(row.RelativePath);
                }
            }
            Visit("");
            return rows;
        }
    }

    public void Toggle(ProjectFileRow row)
    {
        LastInvalidatedSelectionCount = 0;
        if (!row.IsFolder) return;
        if (_expanded.Remove(row.RelativePath))
        {
            _expanded.RemoveWhere(path => path.StartsWith(row.RelativePath + "/", StringComparison.OrdinalIgnoreCase));
            return;
        }
        // Re-enumerate on expansion, but never descend into children until requested.
        var children = ReadDirectory(row.RelativePath, row.Depth + 1);
        var prefix = row.RelativePath + "/";
        var names = children.Select(child => child.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = _selected.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            !names.Contains(prefix + path[prefix.Length..].Split('/')[0])).ToArray();
        LastInvalidatedSelectionCount = removed.Length;
        _selected.ExceptWith(removed);
        foreach (var pair in _folderInventories.Where(pair => pair.Key == row.RelativePath ||
                     row.RelativePath.StartsWith(pair.Key + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            var known = pair.Value.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (known.Any(path => !names.Contains(prefix + path[prefix.Length..].Split('/')[0])) ||
                children.Any(child => !known.Any(path => child.IsFolder
                    ? path.StartsWith(child.RelativePath + "/", StringComparison.OrdinalIgnoreCase)
                    : string.Equals(path, child.RelativePath, StringComparison.OrdinalIgnoreCase))))
                _folderInventories.Remove(pair.Key);
        }
        _children[row.RelativePath] = children;
        _expanded.Add(row.RelativePath);
    }

    public void RefreshFileMetadata(string relativePath)
    {
        var path=ValidateFile(Root,relativePath);
        var parent=relativePath.Contains('/')?relativePath[..relativePath.LastIndexOf('/')]:"";
        if(_children.TryGetValue(parent,out var rows))
            _children[parent]=rows.Select(row=>row.RelativePath==relativePath?row with {LastModifiedLocal=File.GetLastWriteTime(path)}:row).ToArray();
    }

    public bool? SelectionState(ProjectFileRow row)
    {
        if (!row.IsFolder) return _selected.Contains(row.RelativePath);
        var prefix = row.RelativePath + "/";
        if (!_selected.Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return false;
        if (_folderInventories.TryGetValue(row.RelativePath, out var inventory))
            return inventory.Count > 0 && inventory.All(_selected.Contains) ? true : null;
        var ancestorInventory = _folderInventories.Where(pair => row.RelativePath.StartsWith(pair.Key + "/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(pair => pair.Key.Length).FirstOrDefault().Value;
        if (ancestorInventory is not null)
        {
            var descendants = ancestorInventory.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (descendants.Length > 0) return descendants.All(_selected.Contains) ? true : null;
        }
        // An explicitly expanded tree may also be fully selected file by file.
        bool? AllKnownSelected(string folder)
        {
            if (_folderInventories.TryGetValue(folder, out var files))
                return files.All(_selected.Contains);
            if (!_children.TryGetValue(folder, out var children)) return null;
            foreach (var child in children)
            {
                if (child.IsFolder && AllKnownSelected(child.RelativePath) != true) return null;
                if (!child.IsFolder && !_selected.Contains(child.RelativePath)) return null;
            }
            return true;
        }
        return AllKnownSelected(row.RelativePath) == true ? true : null;
    }

    /// <summary>Atomically prepare a bounded recursive selection; neither errors nor cancellation mutate selection.</summary>
    public IReadOnlyList<string> EnumerateFolderSelection(ProjectFileRow row, CancellationToken token = default)
    {
        if (!row.IsFolder) throw new InvalidOperationException("Select a folder first.");
        var files = new List<string>();
        var paths = new Stack<string>();
        paths.Push(row.RelativePath);
        var directories = 0;
        while (paths.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var folder = paths.Pop();
            if (++directories > MaximumSelectionFiles)
                throw new InvalidOperationException("This folder contains too many subfolders. Choose a narrower folder.");
            var directory = ValidateDirectory(Root, folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry);
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
                // Unlike visual browsing, an inaccessible item aborts a recursive selection.
                var attrs = File.GetAttributes(entry);
                if (attrs.HasFlag(FileAttributes.ReparsePoint)) continue;
                var relative = folder + "/" + name;
                if (attrs.HasFlag(FileAttributes.Directory))
                {
                    if (directories + paths.Count >= MaximumSelectionFiles)
                        throw new InvalidOperationException("This folder contains too many subfolders. Choose a narrower folder.");
                    paths.Push(relative);
                }
                else
                {
                    if (files.Count >= MaximumSelectionFiles)
                        throw new InvalidOperationException($"This folder contains more than {MaximumSelectionFiles} files. Choose a narrower folder.");
                    ValidateFile(Root, relative);
                    files.Add(relative);
                }
            }
            ValidateDirectory(Root, folder);
        }
        return files;
    }

    public void SelectFolder(ProjectFileRow row, IReadOnlyList<string> files)
    {
        if (!row.IsFolder || files.Any(path => !path.StartsWith(row.RelativePath + "/", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Folder selection contains an unrelated path.");
        if (_selected.Union(files, StringComparer.OrdinalIgnoreCase).Count() > MaximumSelectionFiles)
            throw new InvalidOperationException($"Select at most {MaximumSelectionFiles} files at a time.");
        foreach (var key in _folderInventories.Keys.Where(key => key.StartsWith(row.RelativePath + "/", StringComparison.OrdinalIgnoreCase) ||
                     row.RelativePath.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
            _folderInventories.Remove(key);
        _folderInventories[row.RelativePath] = files.ToArray();
        _selected.UnionWith(files);
    }

    public void DeselectFolder(ProjectFileRow row)
    {
        if (!row.IsFolder) return;
        _selected.RemoveWhere(path => path.StartsWith(row.RelativePath + "/", StringComparison.OrdinalIgnoreCase));
    }

    public void SetSelected(ProjectFileRow row, bool selected)
    {
        if (row.IsFolder) return;
        if (selected) { if (_selected.Count >= MaximumSelectionFiles && !_selected.Contains(row.RelativePath)) throw new InvalidOperationException($"Select at most {MaximumSelectionFiles} files at a time."); _selected.Add(row.RelativePath); } else _selected.Remove(row.RelativePath);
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
            DateTime? modified=null;
            if(!isFolder)try { modified=File.GetLastWriteTime(entry); } catch(IOException){} catch(UnauthorizedAccessException){}
            rows.Add(new(rel, name, depth, isFolder, false, !isFolder && IsSensitivePath(rel),modified));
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
