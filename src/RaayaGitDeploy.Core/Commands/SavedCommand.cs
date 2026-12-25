using System.Text.Json.Serialization;

namespace RaayaGitDeploy.Core.Commands;

public sealed record SavedCommand(
    string Id,
    string Name,
    string CommandText,
    string? WorkingDirectoryOverride,
    string? ProjectRepositoryPath = null)
{
    // Missing scope on the old JSON format means the formerly shared library.
    [JsonIgnore] public string ScopeLabel => ProjectRepositoryPath is null ? "Global" : "Project";

    public bool IsAvailableForProject(string? currentProject) =>
        ProjectRepositoryPath is null || SameProject(ProjectRepositoryPath, currentProject);

    // Relative overrides are project-relative, never resolved against the app's cwd.
    // Rooted-but-not-fully-qualified paths and relative escapes fail closed.
    public string? ResolveWorkingDirectory(string? repositoryPath)
    {
        try
        {
            var directory = WorkingDirectoryOverride?.Trim();
            if (!string.IsNullOrWhiteSpace(directory) && Path.IsPathFullyQualified(directory))
                return Path.GetFullPath(directory);
            if (string.IsNullOrWhiteSpace(repositoryPath) || !Path.IsPathFullyQualified(repositoryPath))
                return null;
            var root = Path.GetFullPath(repositoryPath);
            if (string.IsNullOrWhiteSpace(directory)) return root;
            if (Path.IsPathRooted(directory)) return null;
            var resolved = Path.GetFullPath(directory, root);
            var relative = Path.GetRelativePath(root, resolved);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)) return null;
            return resolved;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    public static bool SameProject(string? first, string? second)
    {
        if(string.IsNullOrWhiteSpace(first)||string.IsNullOrWhiteSpace(second))return false;
        try
        {
            if(!Path.IsPathFullyQualified(first)||!Path.IsPathFullyQualified(second))return false;
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
                OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
        }
        catch(ArgumentException){return false;}
        catch(NotSupportedException){return false;}
    }
}
