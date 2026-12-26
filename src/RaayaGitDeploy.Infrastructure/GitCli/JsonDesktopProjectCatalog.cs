using System.Text.Json;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.GitCli;

/// <summary>Local path and explicit destination binding only; never credentials.</summary>
public sealed record DesktopProjectEntry(string RepositoryPath,string? TargetId=null,string? TargetFingerprint=null,bool PreviewBeforeUpload=false,string? TargetLabel=null,string? BranchName=null,int? Ahead=null,int? Behind=null,IReadOnlyList<DesktopCommitPublication>? Publications=null,IReadOnlyList<string>? ExcludedPaths=null,string? IconFile=null,IReadOnlyList<ProjectTestRule>? TestRules=null,IReadOnlyList<ProjectTestRunRecord>? TestRuns=null,string? DisplayName=null,string? GroupName=null,string? ProjectRemoteRoot=null,IReadOnlyList<DeploymentPathMapping>? ProjectPathMappings=null,IReadOnlyList<DesktopManualPublication>? ManualPublications=null)
{
    public IReadOnlyList<ProjectTestRule> ValidatedTestRules()=> (TestRules??[]).Select(ProjectTestRule.Normalize).ToArray();
    public ProjectTestRunRecord? LastTestRun(string head,IEnumerable<string> selected)
    {
        var ids=selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rules=ValidatedTestRules();
        return TestRuns?.FirstOrDefault(run=>string.Equals(run.TestedHead,head,StringComparison.OrdinalIgnoreCase)&&ids.SetEquals(run.SelectedCommits)&&rules.Any(rule=>rule.Id==run.RuleId&&rule.Fingerprint==run.RuleFingerprint));
    }
    public IReadOnlyList<string> ExclusionRules()=>ProjectPathExclusions.Normalize(ExcludedPaths);
    public CommitPublicationResult? PublicationFor(string commit,ServerProfile profile)
    {
        var result=Publications?.FirstOrDefault(p=>string.Equals(p.CommitSha,commit,StringComparison.OrdinalIgnoreCase)&&p.Result.TargetFingerprint==ServerTargetIdentity.Fingerprint(profile) &&
            (p.TargetId==profile.Id || (p.TargetId is null && (TargetId is null || TargetId==profile.Id))))?.Result;
        // Pre-checkout-aware red/partial evidence can be a false negative. Keep its record,
        // but show Unknown until the user repeats the corrected, read-only host comparison.
        return result?.ComparedHead is null&&(result?.State is CommitPublicationState.NotPublished or CommitPublicationState.Partial)
            ?null:result;
    }
    // The verification service receives an effective project-scoped profile, not a raw connection.
    // Validate its exact destination; do not reconstruct a different path from a raw profile.
    public bool MatchesEffectiveTarget(ServerProfile profile) =>
        TargetId==profile.Id && TargetFingerprint==ServerTargetIdentity.Fingerprint(profile);

    public DesktopManualPublication? ManualPublicationFor(string commit,ServerProfile profile) =>
        ManualPublications?.FirstOrDefault(p=>string.Equals(p.CommitSha,commit,StringComparison.OrdinalIgnoreCase) &&
            p.TargetId==profile.Id && p.TargetFingerprint==ServerTargetIdentity.Fingerprint(profile));

    public string Name => DisplayName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(RepositoryPath));
    public static string? NormalizeDisplayName(string? value)
    {
        if(value is null) return null;
        if(value.Any(char.IsControl) || value.Contains('\u2028') || value.Contains('\u2029'))
            throw new ArgumentException("Project name must be a single line.");
        var trimmed=value.Trim();
        if(trimmed.Length>120) throw new ArgumentException("Project name must be 120 characters or fewer.");
        return trimmed.Length==0?null:trimmed;
    }
    public static string? NormalizeGroupName(string? value)
    {
        if(value is null) return null;
        if(value.Any(char.IsControl) || value.Contains('\u2028') || value.Contains('\u2029'))
            throw new ArgumentException("Group name must be a single line.");
        var trimmed=value.Trim();
        if(trimmed.Length>80) throw new ArgumentException("Group name must be 80 characters or fewer.");
        if(string.Equals(trimmed,"Ungrouped",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Ungrouped is reserved for projects without a group.");
        return trimmed.Length==0?null:trimmed;
    }
    public string Destination => TargetLabel ?? "No target bound";
    public string GitSummary => $"{BranchName??"Branch not read"} • {(Behind.HasValue?$"{Behind} incoming / {Ahead} ahead":"incoming unknown")}";
    public bool MatchesProjectSettings(DesktopProjectEntry original, ServerProfile? chosen, bool preview,
        IReadOnlyList<string> exclusions, string? iconFile, IReadOnlyList<ProjectTestRule> testRules, string? displayName=null)
    {
        var expectedId=chosen?.Id??original.TargetId;
        var expectedFingerprint=chosen is null?original.TargetFingerprint:ServerTargetIdentity.Fingerprint(chosen);
        return string.Equals(RepositoryPath,original.RepositoryPath,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)
            && DisplayName==(displayName is null ? original.DisplayName : NormalizeDisplayName(displayName))
            && TargetId==expectedId && TargetFingerprint==expectedFingerprint
            && (chosen is null
                ? ProjectRemoteRoot==original.ProjectRemoteRoot && (ProjectPathMappings??[]).SequenceEqual(original.ProjectPathMappings??[])
                : ProjectRemoteRoot==chosen.RemoteRoot && (ProjectPathMappings??[]).SequenceEqual(DeploymentPathMappings.Normalize(chosen.PathMappings,chosen.RemoteRoot)))
            && PreviewBeforeUpload==preview && IconFile==iconFile
            && ExclusionRules().SequenceEqual(ProjectPathExclusions.Normalize(exclusions),StringComparer.OrdinalIgnoreCase)
            && ValidatedTestRules().Select(r=>r.Fingerprint).SequenceEqual(testRules.Select(ProjectTestRule.Normalize).Select(r=>r.Fingerprint),StringComparer.Ordinal);
    }
    // A project holds only non-secret path data. Effective targets reuse the saved
    // connection ID, endpoint, credential reference and TLS trust.
    public static ServerProfile WithProjectDestination(ServerProfile connection, string remoteRoot, IReadOnlyList<DeploymentPathMapping>? mappings)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if(connection.UsesProjectDestination)throw new ArgumentException("Select a saved connection, not a derived destination.");
        return ServerProfilePolicy.Create(connection.Id, connection.DisplayName, connection.Host, connection.Port,
            connection.Username, remoteRoot, connection.KeyReference, connection.Transport, mappings,
            connection.FtpsCertificateSha256, connection.FtpsCertificateAutoPinned,
            authentication: connection.AuthenticationMode, sshHostKeySha256: connection.SshHostKeySha256) with { UsesProjectDestination = true };
    }

    public ServerProfile? ResolveTarget(IEnumerable<ServerProfile> connections)
    {
        if(TargetId is null || TargetFingerprint is null) return null;
        var connection=connections.SingleOrDefault(p=>p.Id==TargetId);
        if(connection is null || connection.UsesProjectDestination) return null;
        try
        {
            var target = ProjectRemoteRoot is null ? connection : WithProjectDestination(connection, ProjectRemoteRoot, ProjectPathMappings);
            return string.Equals(ServerTargetIdentity.Fingerprint(target),TargetFingerprint,StringComparison.Ordinal) ? target : null;
        }
        catch(ArgumentException) { return null; }
        catch(InvalidOperationException) { return null; }
    }
}

public sealed record DesktopCommitPublication(string CommitSha,CommitPublicationResult Result,string? TargetId=null);

/// <summary>Local operator declaration, not observed host evidence. Never used to advance a baseline.</summary>
public sealed record DesktopManualPublication(string CommitSha,string TargetId,string TargetFingerprint,DateTimeOffset DeclaredAt);

public sealed class JsonDesktopProjectCatalog(string storagePath)
{
    private readonly string _path=Path.GetFullPath(storagePath);
    private readonly SemaphoreSlim _gate=new(1,1);
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<DesktopProjectEntry>> LoadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{return await ReadAsync(ct).ConfigureAwait(false);}
        finally{_gate.Release();}
    }

    public Task RememberAsync(string path,CancellationToken ct)=>UpdateAsync(path,existing=>existing??new DesktopProjectEntry(Normalize(path)),ct);
    /// <summary>Assign or remove one local group for existing projects in a single atomic write. The repository paths and ordering stay unchanged.</summary>
    public async Task AssignGroupAsync(IEnumerable<string> repositoryPaths,string? groupName,CancellationToken ct)
    {
        var name=DesktopProjectEntry.NormalizeGroupName(groupName);
        var requested=repositoryPaths.Select(Normalize).ToHashSet(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        if(requested.Count==0) throw new ArgumentException("Select at least one saved project.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            var entries=await ReadAsync(ct).ConfigureAwait(false);
            if(entries.Count(e=>requested.Contains(e.RepositoryPath))!=requested.Count)
                throw new InvalidOperationException("A selected project is no longer saved. Refresh the list and try again.");
            if(name is not null)
                name=entries.Select(e=>e.GroupName).FirstOrDefault(existing=>string.Equals(existing,name,StringComparison.OrdinalIgnoreCase))??name;
            var updated=entries.Select(e=>requested.Contains(e.RepositoryPath)?e with{GroupName=name}:e).ToArray();
            await WriteAsync(updated,ct).ConfigureAwait(false);
        }finally{_gate.Release();}
    }

    // Legacy profiles may still carry path defaults. Copy only an exact matching
    // binding; an edited or missing legacy profile remains unbound until explicit save.
    public Task CaptureLegacyDestinationAsync(string path,IReadOnlyList<ServerProfile> connections,CancellationToken ct) =>
        UpdateAsync(path,existing=>
        {
            if(existing is null) throw new InvalidOperationException("Open the project first.");
            if(existing.ProjectRemoteRoot is not null || existing.ResolveTarget(connections) is not {} legacy) return existing;
            return existing with {ProjectRemoteRoot=legacy.RemoteRoot,ProjectPathMappings=DeploymentPathMappings.Normalize(legacy.PathMappings,legacy.RemoteRoot)};
        },ct);

    public Task BindAsync(string path,ServerProfile profile,bool preview,CancellationToken ct,IReadOnlyList<string>? exclusions=null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return UpdateAsync(path,existing=>{
            if(existing is null)throw new InvalidOperationException("Open the project before binding a server.");
            var rules=exclusions is null?existing.ExclusionRules():ProjectPathExclusions.Normalize(exclusions);
            var same=existing.ExclusionRules().SequenceEqual(rules,StringComparer.OrdinalIgnoreCase);
            return existing with{ExcludedPaths=rules,Publications=same?BindLegacyPublicationIds(existing):[],TargetId=profile.Id,TargetFingerprint=ServerTargetIdentity.Fingerprint(profile),
                TargetLabel=$"{profile.DisplayName} • {profile.Transport} {profile.Host}:{profile.Port}",ProjectRemoteRoot=profile.RemoteRoot,ProjectPathMappings=DeploymentPathMappings.Normalize(profile.PathMappings,profile.RemoteRoot),PreviewBeforeUpload=preview};
        },ct);
    }

    public Task SaveProjectSettingsAsync(string path, ServerProfile? profile, bool preview,
        IReadOnlyList<string> exclusions, string? iconFile, CancellationToken ct,IReadOnlyList<ProjectTestRule>? testRules=null,string? displayName=null)
    {
        if (iconFile is not null && !DesktopProjectIconStore.IsValidName(iconFile)) throw new ArgumentException("Invalid project icon.");
        var normalizedRules=testRules is null?null:NormalizeTestRules(testRules);
        var normalizedName=DesktopProjectEntry.NormalizeDisplayName(displayName);
        return UpdateAsync(path, existing =>
        {
            if (existing is null) throw new InvalidOperationException("Open the project first.");
            var rules = ProjectPathExclusions.Normalize(exclusions);
            var changed = existing with { DisplayName = displayName is null ? existing.DisplayName : normalizedName, IconFile = iconFile, PreviewBeforeUpload = preview, ExcludedPaths = rules, TestRules=normalizedRules??existing.TestRules,
                Publications = existing.ExclusionRules().SequenceEqual(rules, StringComparer.OrdinalIgnoreCase) ? BindLegacyPublicationIds(existing) : [] };
            return profile is null ? changed : changed with { TargetId = profile.Id, TargetFingerprint = ServerTargetIdentity.Fingerprint(profile),
                TargetLabel = $"{profile.DisplayName} • {profile.Transport} {profile.Host}:{profile.Port}", ProjectRemoteRoot=profile.RemoteRoot,ProjectPathMappings=DeploymentPathMappings.Normalize(profile.PathMappings,profile.RemoteRoot) };
        }, ct);
    }

    public Task SaveTestRulesAsync(string path,IReadOnlyList<ProjectTestRule> rules,CancellationToken ct)
    {
        var validated=NormalizeTestRules(rules);
        return UpdateAsync(path,existing=>(existing??throw new InvalidOperationException("Open the project first.")) with{TestRules=validated},ct);
    }

    private static ProjectTestRule[] NormalizeTestRules(IReadOnlyList<ProjectTestRule> rules)
    {
        if(rules.Count>10||rules.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=rules.Count)throw new InvalidOperationException("Use at most ten uniquely identified test rules.");
        return rules.Select(ProjectTestRule.Normalize).ToArray();
    }

    public Task RecordTestRunAsync(string path,ProjectTestRunRecord run,CancellationToken ct)=>UpdateAsync(path,existing=>
    {
        if(existing is null||!existing.ValidatedTestRules().Any(rule=>rule.Id==run.RuleId&&rule.Fingerprint==run.RuleFingerprint))throw new InvalidOperationException("The configured test rule changed. Result was not recorded for this project.");
        if(run.TestedHead.Length is not (40 or 64)||!run.TestedHead.All(Uri.IsHexDigit)||run.SelectedCommits.Count is 0 or >100||run.SelectedCommits.Any(sha=>sha.Length is not (40 or 64)||!sha.All(Uri.IsHexDigit))||run.TestPaths.Count>200||run.Commands.Count>200||!Enum.IsDefined(run.State)||run.FinishedAt<run.StartedAt)throw new InvalidOperationException("Invalid test execution evidence.");
        return existing with{TestRuns=new[]{run}.Concat(existing.TestRuns??[]).Take(40).ToArray()};
    },ct);

    public Task RecordBranchAsync(string path,string? branch,int? ahead,int? behind,CancellationToken ct) =>
        UpdateAsync(path,existing=>(existing??throw new InvalidOperationException("Open the project first.")) with
        {BranchName=branch,Ahead=ahead,Behind=behind},ct);

    // Older evidence had only a destination fingerprint. Associate it with the
    // currently bound ID before any rebind, but never guess an unrelated historical ID.
    private static IReadOnlyList<DesktopCommitPublication>? BindLegacyPublicationIds(DesktopProjectEntry existing) =>
        existing.Publications?.Select(p=>p.TargetId is null&&existing.TargetId is not null&&p.Result.TargetFingerprint==existing.TargetFingerprint
            ?p with{TargetId=existing.TargetId}:p).ToArray();

    public Task RecordPublicationAsync(string path,string commit,CommitPublicationResult result,CancellationToken ct) =>
        RecordPublicationsAsync(path,[new(commit,result)],ct);

    public Task RecordPublicationsAsync(string path,IReadOnlyList<DesktopCommitPublication> results,CancellationToken ct,IReadOnlyList<string>? expectedExclusions=null,string? expectedTargetId=null) =>
        UpdateAsync(path,existing=>{
            if(existing is null||existing.TargetId is null||(expectedTargetId is not null&&existing.TargetId!=expectedTargetId)||
                results.Any(p=>p.Result.TargetFingerprint!=existing.TargetFingerprint||(p.TargetId is not null&&p.TargetId!=existing.TargetId))||
                (expectedExclusions is not null&&!existing.ExclusionRules().SequenceEqual(expectedExclusions,StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The saved project destination changed during comparison.");
            if(results.Any(p=>p.CommitSha.Length is not (40 or 64)||!p.CommitSha.All(Uri.IsHexDigit)))
                throw new ArgumentException("Expected an exact commit SHA.");
            var previous=BindLegacyPublicationIds(existing)??[];
            var incoming=results.Select(p=>p with {TargetId=existing.TargetId}).ToArray();
            var keys=incoming.Select(p=>(p.CommitSha.ToUpperInvariant(),p.Result.TargetFingerprint,p.TargetId)).ToHashSet();
            // An inconclusive recheck cannot erase previously verified state.
            var merged=incoming.Select(p=>{
                if(p.Result.State!=CommitPublicationState.Unknown)return p;
                var old=previous.FirstOrDefault(e=>string.Equals(e.CommitSha,p.CommitSha,StringComparison.OrdinalIgnoreCase)
                    &&e.Result.TargetFingerprint==p.Result.TargetFingerprint&&e.TargetId==p.TargetId&&e.Result.State!=CommitPublicationState.Unknown);
                return old is null?p:old with{Result=old.Result with{InvalidatedAt=p.Result.CheckedAt}};
            });
            return existing with{Publications=merged
                .Concat(previous.Where(p=>!keys.Contains((p.CommitSha.ToUpperInvariant(),p.Result.TargetFingerprint,p.TargetId))))
                .ToArray()};
        },ct);

    public Task SetManualPublicationsAsync(string path,ServerProfile profile,IReadOnlyList<string> commits,bool published,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var selected=commits.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(selected.Length is 0 or >100 || selected.Any(sha=>sha.Length is not (40 or 64)||!sha.All(Uri.IsHexDigit)))
            throw new ArgumentException("Select one to 100 exact commit SHAs.");
        var fingerprint=ServerTargetIdentity.Fingerprint(profile);
        var keys=selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now=DateTimeOffset.UtcNow;
        return UpdateAsync(path,existing=>{
            if(existing is null||!existing.MatchesEffectiveTarget(profile))
                throw new InvalidOperationException("The saved project destination changed. No declaration was recorded.");
            var other=(existing.ManualPublications??[]).Where(p=>p.TargetId!=profile.Id||p.TargetFingerprint!=fingerprint||!keys.Contains(p.CommitSha));
            var declarations=published
                ?selected.Select(sha=>new DesktopManualPublication(sha,profile.Id,fingerprint,now)).Concat(other).ToArray()
                :other.ToArray();
            return existing with{ManualPublications=declarations};
        },ct);
    }

    // Mark affected evidence before a transfer: even a failed transfer may have
    // partially overwritten a file. Legacy records without path evidence are
    // conservatively marked stale, not erased.
    public Task MarkPublicationsStaleAsync(string path,string fingerprint,IReadOnlyList<string> destinations,CancellationToken ct)
    {
        if(destinations.Count==0)return Task.CompletedTask;
        var affected=destinations.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now=DateTimeOffset.UtcNow;
        return UpdateAsync(path,existing=>(existing??throw new InvalidOperationException("Open the project first.")) with
        {Publications=(existing.Publications??[]).Select(p=>p.Result.TargetFingerprint==fingerprint&&
            (p.Result.ComparedDestinations is null||p.Result.ComparedDestinations.Any(affected.Contains))
            ?p with{Result=p.Result with{InvalidatedAt=now}}:p).ToArray()},ct);
    }

    public Task InvalidatePublicationsAsync(string path,string fingerprint,CancellationToken ct) =>
        UpdateAsync(path,existing=>(existing??throw new InvalidOperationException("Open the project first.")) with
        {Publications=(existing.Publications??[]).Where(p=>p.Result.TargetFingerprint!=fingerprint).ToArray()},ct);

    private static string Normalize(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path))throw new ArgumentException("Expected an absolute local repository path.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    private static bool Same(string a,string b)=>string.Equals(a,b,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);

    private async Task UpdateAsync(string path,Func<DesktopProjectEntry?,DesktopProjectEntry> update,CancellationToken ct)
    {
        path=Normalize(path);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            var entries=(await ReadAsync(ct).ConfigureAwait(false)).ToList();
            var existing=entries.FindIndex(x=>Same(x.RepositoryPath,path));
            var changed=update(existing<0?null:entries[existing]);
            if(existing>=0)entries.RemoveAt(existing);
            entries.Insert(0,changed);
            if(entries.Count>500)throw new InvalidOperationException("Too many saved projects.");
            await WriteAsync(entries.ToArray(),ct).ConfigureAwait(false);
        }finally{_gate.Release();}
    }
    private async Task WriteAsync(DesktopProjectEntry[] entries,CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await JsonSerializer.SerializeAsync(stream,entries,Options,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();File.Move(temp,_path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    private async Task<DesktopProjectEntry[]> ReadAsync(CancellationToken ct)
    {
        if(!File.Exists(_path))return [];
        await using var stream=File.OpenRead(_path);
        var entries=await JsonSerializer.DeserializeAsync<DesktopProjectEntry[]>(stream,Options,ct).ConfigureAwait(false)??throw new InvalidDataException("Project catalog invalid.");
        if(entries.Length>500||entries.Any(e=>!Same(Normalize(e.RepositoryPath),e.RepositoryPath))||
            entries.Select(e=>e.RepositoryPath).Distinct(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal).Count()!=entries.Length)
            throw new InvalidDataException("Project catalog invalid.");
        foreach(var entry in entries) _=entry.ExclusionRules(); // fail closed on malformed persisted settings
        return entries;
    }
}
