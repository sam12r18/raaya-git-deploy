using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>Project-specific path policy; contains no credential or TLS data.</summary>
public sealed record DirectProjectDestination(string RemoteRoot,IReadOnlyList<DeploymentPathMapping> Mappings,string TargetFingerprint)
{
    public static DirectProjectDestination Create(ServerProfile host,string root,IEnumerable<DeploymentPathMapping>? mappings)
    {
        if(host.UsesProjectDestination)throw new ArgumentException("Select a saved host connection, not a derived project target.");
        var normalizedRoot=DeploymentPathMappings.RemoteDirectory(root);
        var normalizedMappings=DeploymentPathMappings.Normalize(mappings,normalizedRoot);
        var effective=host with{RemoteRoot=normalizedRoot,PathMappings=normalizedMappings};
        return new(normalizedRoot,normalizedMappings,ServerTargetIdentity.Fingerprint(effective));
    }
    public void Validate()
    {
        if(TargetFingerprint is null||TargetFingerprint.Length!=64||!TargetFingerprint.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid project target fingerprint.");
        if(RemoteRoot!=DeploymentPathMappings.RemoteDirectory(RemoteRoot)||Mappings is null||
            !Mappings.SequenceEqual(DeploymentPathMappings.Normalize(Mappings,RemoteRoot)))
            throw new ArgumentException("Invalid project destination mappings.");
    }
    public ServerProfile? Resolve(ServerProfile? host)
    {
        if(host is null||host.UsesProjectDestination)return null;
        Validate();
        var effective=host with{RemoteRoot=RemoteRoot,PathMappings=Mappings,UsesProjectDestination=true};
        return ServerTargetIdentity.Fingerprint(effective)==TargetFingerprint?effective:null;
    }

    /// <summary>Copy existing paths only when old target identity can be established without guessing.</summary>
    public static DirectProjectDestination? Legacy(DirectProject project,ServerProfile host,
        IReadOnlyList<DirectProject> projects,IReadOnlyList<DeploymentHistoryEntry> history)
    {
        if(project.Destination is not null||project.ProfileId!=host.Id||host.UsesProjectDestination)return null;
        var fingerprint=ServerTargetIdentity.Fingerprint(host);
        var scopedHistory=history.Where(r=>DirectProjectHistory.Matches(r,project,projects)&&r.ServerProfileId==host.Id).ToArray();
        var publications=project.Publications??[];
        var evidence=publications.Select(p=>p.Result.TargetFingerprint).Concat(scopedHistory.Select(r=>r.ServerTargetFingerprint))
            .Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal).ToArray();
        if(evidence.Any(x=>x!=fingerprint))return null;
        var hasConfirmedEvidence=publications.Any(p=>p.Result.State!=DirectPublicationState.Unknown&&p.Result.TargetFingerprint==fingerprint)||
            scopedHistory.Any(r=>r.ServerTargetFingerprint==fingerprint);
        if(!hasConfirmedEvidence&&projects.Count(p=>p.ProfileId==host.Id)!=1)return null;
        var migrated=Create(host,host.RemoteRoot,host.PathMappings);
        return migrated.TargetFingerprint==fingerprint?migrated:null;
    }
}

/// <summary>Read-only projection of exactly one saved project. A stale service cannot resolve another project's target.</summary>
public sealed class DirectProjectTargetStore(DirectProjectWorkspace workspace,IServerProfileStore connections,DirectProject expected):IServerProfileStore
{
    public void RequireScope(string repository,string branch,string head,string? projectId)
    {
        if(projectId!=expected.Id||repository!=expected.Repository||branch!=expected.Branch||head!=expected.PulledHead)
            throw new InvalidOperationException("The selected Git revision does not belong to this project.");
    }
    public async Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken ct)
    {
        var project=(await workspace.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>p.Id==expected.Id);
        if(project is null||project.Repository!=expected.Repository||project.Branch!=expected.Branch||
            project.GitHubAccountId!=expected.GitHubAccountId||project.GitHubUser!=expected.GitHubUser||
            project.PulledHead!=expected.PulledHead||project.ProfileId!=expected.ProfileId||
            project.Destination?.TargetFingerprint!=expected.Destination?.TargetFingerprint||
            !ProjectPathExclusions.Normalize(project.ExcludedPaths).SequenceEqual(ProjectPathExclusions.Normalize(expected.ExcludedPaths),StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected project changed. Review the destination again.");
        var host=(await connections.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>p.Id==project.ProfileId);
        return project.Destination?.Resolve(host) is ServerProfile destination ? [destination] : [];
    }
    public Task UpsertAsync(ServerProfile profile,CancellationToken ct)=>throw new InvalidOperationException("Project target projections cannot write host connections.");
    public Task DeleteAsync(string id,CancellationToken ct)=>throw new InvalidOperationException("Project target projections cannot delete host connections.");
}
