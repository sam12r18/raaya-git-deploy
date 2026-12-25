namespace RaayaGitDeploy.Core.Deployment;

/// <summary>Read-only typed listing of immediate real directories (never files or links).</summary>
public interface IRemoteFolderBrowser
{
    Task<IReadOnlyList<string>> ListDirectoriesAsync(ServerProfile profile, string remoteDirectory, CancellationToken cancellationToken);
}

/// <summary>Folder picker paths are explicit; no implicit symlink or parent traversal.</summary>
public static class MappingFolderPaths
{
    public static bool IsSafeChild(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && name is not ("." or "..") &&
        !name.Contains('/') && !name.Contains('\\') && !name.Contains("=>",StringComparison.Ordinal) &&
        !name.Any(char.IsControl) && !name.Contains('\u2028') && !name.Contains('\u2029');

    public static string RemoteChild(string parent,string name)
    {
        if(!IsSafeChild(name)) throw new ArgumentException("Invalid remote folder name.");
        return DeploymentPathMappings.RemoteDirectory(parent).TrimEnd('/')+"/"+name;
    }

    public static string RemoteParent(string path)
    {
        path=DeploymentPathMappings.RemoteDirectory(path);
        if(path=="/")return "/";
        return path[..Math.Max(1,path.LastIndexOf('/'))];
    }

    public static bool IsRemoteWithin(string root,string path)
    {
        root=DeploymentPathMappings.RemoteDirectory(root);
        path=DeploymentPathMappings.RemoteDirectory(path);
        return root=="/" || path==root || path.StartsWith(root+"/",StringComparison.Ordinal);
    }

    public static async Task<IReadOnlyList<string>> ListVerifiedRemoteAsync(IRemoteFolderBrowser browser,ServerProfile connection,string directory,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(browser);
        var path=DeploymentPathMappings.RemoteDirectory(directory);
        var current="/";
        async Task<string[]> List(string folder)
        {
            ct.ThrowIfCancellationRequested();
            var children=await browser.ListDirectoriesAsync(connection,folder,ct).ConfigureAwait(false);
            return children.Where(IsSafeChild).Distinct(StringComparer.Ordinal).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        var entries=await List(current).ConfigureAwait(false);
        foreach(var segment in path.Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!entries.Contains(segment,StringComparer.Ordinal))
                throw new InvalidOperationException("The selected remote directory or an ancestor is not a verified real folder.");
            current=RemoteChild(current,segment);
            entries=await List(current).ConfigureAwait(false);
        }
        return entries;
    }

    public static string LocalPrefix(string projectRoot,string directory)
    {
        var root=Path.GetFullPath(projectRoot);
        var path=Path.GetFullPath(directory);
        var relative=Path.GetRelativePath(root,path);
        if(Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new InvalidOperationException("Choose a folder inside the selected project.");
        if(!Directory.Exists(root) || (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("The project root is not a verified real directory.");
        if(relative==".")return ".";
        var current=root;
        foreach(var part in relative.Split(Path.DirectorySeparatorChar))
        {
            if(!IsSafeChild(part) || part.Equals(".git",StringComparison.OrdinalIgnoreCase) || part.Equals(".env",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The selected local folder is not eligible for a mapping.");
            current=Path.Combine(current,part);
            if(!Directory.Exists(current)||(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("Linked folders cannot be selected by the mapping browser.");
        }
        return relative.Replace(Path.DirectorySeparatorChar,'/');
    }

    public static IReadOnlyList<string> ListLocal(string projectRoot,string directory)
    {
        _=LocalPrefix(projectRoot,directory);
        return new DirectoryInfo(directory).EnumerateDirectories()
            .Where(item=>IsSafeChild(item.Name)&&!item.Name.Equals(".git",StringComparison.OrdinalIgnoreCase)&&
                !item.Name.Equals(".env",StringComparison.OrdinalIgnoreCase)&&!item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .Select(item=>item.Name).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
