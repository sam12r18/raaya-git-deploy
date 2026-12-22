namespace RaayaGitDeploy.Core.Deployment;

/// <summary>Enumerate explicitly chosen files/folders without traversing outside the repository.</summary>
public static class DeploymentOutputPaths
{
    private const int MaximumFiles = 10000;

    public static IReadOnlyList<string> Expand(string repositoryRoot, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var root = Path.GetFullPath(repositoryRoot);
        var typed = relativePath.Trim().Replace('\\', '/');
        var parts = typed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (typed.StartsWith('/') || typed.Contains(':') || Path.IsPathRooted(typed) || parts.Length == 0 ||
            parts.Any(part => part is "." or ".."))
            throw new InvalidOperationException("Enter a file or folder path relative to the repository, not the repository root.");

        var path = root;
        RejectLink(root);
        foreach (var part in parts)
        {
            RejectPrivateSegment(part);
            path = Path.Combine(path, part);
            RejectLink(path);
        }

        List<string> files = [];
        Visit(path, files);
        if (files.Count == 0) throw new InvalidOperationException("The selected folder is empty. Run the build first or choose another path.");
        return files.OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void Visit(string path, List<string> files)
    {
        RejectLink(path);
        RejectPrivateSegment(Path.GetFileName(path));
        if (File.Exists(path))
        {
            if (files.Count >= MaximumFiles) throw new InvalidOperationException("The folder contains too many files for one reviewed deployment.");
            files.Add(Path.GetFullPath(path));
            return;
        }
        if (!Directory.Exists(path)) throw new InvalidOperationException($"Deployment path was not found: {path}");
        foreach (var entry in Directory.EnumerateFileSystemEntries(path)) Visit(entry, files);
    }

    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"Symbolic links and junctions cannot be queued for deployment: {path}");
    }

    private static void RejectPrivateSegment(string name)
    {
        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The selected output contains Git metadata or environment configuration: {name}. Choose a narrower path.");
    }
}
