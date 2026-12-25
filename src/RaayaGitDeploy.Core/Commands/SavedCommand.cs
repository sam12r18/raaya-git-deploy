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
