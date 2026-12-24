using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

public static class DirectProjectHistory
{
    public static bool Matches(DeploymentHistoryEntry entry,DirectProject? project,IReadOnlyList<DirectProject> projects)
    {
        if(project is null)return true;
        if(entry.ProjectId is not null)return string.Equals(entry.ProjectId,project.Id,StringComparison.Ordinal);
        // Legacy histories did not store the ID. A match is trustworthy only when the old identity is unique.
        bool Legacy(DirectProject p)=>string.Equals(entry.RepositoryPath,"github:"+p.Repository,StringComparison.OrdinalIgnoreCase)&&entry.ServerProfileId==p.ProfileId;
        return Legacy(project)&&projects.Count(Legacy)==1;
    }
}
