using System.Text.Json;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.GitCli;

/// <summary>Local path and explicit destination binding only; never credentials.</summary>
public sealed record DesktopProjectEntry(string RepositoryPath,string? TargetId=null,string? TargetFingerprint=null,bool PreviewBeforeUpload=false,string? TargetLabel=null,string? BranchName=null,int? Ahead=null,int? Behind=null,IReadOnlyList<DesktopCommitPublication>? Publications=null,IReadOnlyList<string>? ExcludedPaths=null,string? IconFile=null)
{
    public IReadOnlyList<string> ExclusionRules()=>ProjectPathExclusions.Normalize(ExcludedPaths);
    public CommitPublicationResult? PublicationFor(string commit,ServerProfile profile)
    {
        var result=Publications?.FirstOrDefault(p=>p.CommitSha==commit&&p.Result.TargetFingerprint==ServerTargetIdentity.Fingerprint(profile))?.Result;
        // Pre-checkout-aware red/partial evidence can be a false negative. Keep its record,
        // but show Unknown until the user repeats the corrected, read-only host comparison.
        return result?.ComparedHead is null&&(result?.State is CommitPublicationState.NotPublished or CommitPublicationState.Partial)
            ?null:result;
    }
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(RepositoryPath));
    public string Destination => TargetLabel ?? "No target bound";
    public string GitSummary => $"{BranchName??"Branch not read"} • {(Behind.HasValue?$"{Behind} incoming / {Ahead} ahead":"incoming unknown")}";
    public ServerProfile? ResolveTarget(IEnumerable<ServerProfile> profiles) =>
        TargetId is null || TargetFingerprint is null ? null : profiles.SingleOrDefault(p=>p.Id==TargetId&&
            string.Equals(ServerTargetIdentity.Fingerprint(p),TargetFingerprint,StringComparison.Ordinal));
}

public sealed record DesktopCommitPublication(string CommitSha,CommitPublicationResult Result);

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
    public Task BindAsync(string path,ServerProfile profile,bool preview,CancellationToken ct,IReadOnlyList<string>? exclusions=null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return UpdateAsync(path,existing=>{
            if(existing is null)throw new InvalidOperationException("Open the project before binding a server.");
            var rules=exclusions is null?existing.ExclusionRules():ProjectPathExclusions.Normalize(exclusions);
            var same=existing.ExclusionRules().SequenceEqual(rules,StringComparer.OrdinalIgnoreCase);
            return existing with{ExcludedPaths=rules,Publications=same?existing.Publications:[],TargetId=profile.Id,TargetFingerprint=ServerTargetIdentity.Fingerprint(profile),
                TargetLabel=$"{profile.DisplayName} • {profile.Transport} {profile.Host}:{profile.Port}",PreviewBeforeUpload=preview};
        },ct);
    }

    public Task SaveProjectSettingsAsync(string path, ServerProfile? profile, bool preview,
        IReadOnlyList<string> exclusions, string? iconFile, CancellationToken ct)
    {
        if (iconFile is not null && !DesktopProjectIconStore.IsValidName(iconFile)) throw new ArgumentException("Invalid project icon.");
        return UpdateAsync(path, existing =>
        {
            if (existing is null) throw new InvalidOperationException("Open the project first.");
            var rules = ProjectPathExclusions.Normalize(exclusions);
            var changed = existing with { IconFile = iconFile, PreviewBeforeUpload = preview, ExcludedPaths = rules,
                Publications = existing.ExclusionRules().SequenceEqual(rules, StringComparer.OrdinalIgnoreCase) ? existing.Publications : [] };
            return profile is null ? changed : changed with { TargetId = profile.Id, TargetFingerprint = ServerTargetIdentity.Fingerprint(profile),
                TargetLabel = $"{profile.DisplayName} • {profile.Transport} {profile.Host}:{profile.Port}" };
        }, ct);
    }

    public Task RecordBranchAsync(string path,string? branch,int? ahead,int? behind,CancellationToken ct) =>
        UpdateAsync(path,existing=>(existing??throw new InvalidOperationException("Open the project first.")) with
        {BranchName=branch,Ahead=ahead,Behind=behind},ct);

    public Task RecordPublicationAsync(string path,string commit,CommitPublicationResult result,CancellationToken ct) =>
        RecordPublicationsAsync(path,[new(commit,result)],ct);

    public Task RecordPublicationsAsync(string path,IReadOnlyList<DesktopCommitPublication> results,CancellationToken ct,IReadOnlyList<string>? expectedExclusions=null) =>
        UpdateAsync(path,existing=>{
            if(existing is null||results.Any(p=>p.Result.TargetFingerprint!=existing.TargetFingerprint)||
                (expectedExclusions is not null&&!existing.ExclusionRules().SequenceEqual(expectedExclusions,StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The saved project destination changed during comparison.");
            if(results.Any(p=>p.CommitSha.Length is not (40 or 64)||!p.CommitSha.All(Uri.IsHexDigit)))
                throw new ArgumentException("Expected an exact commit SHA.");
            var keys=results.Select(p=>(p.CommitSha,p.Result.TargetFingerprint)).ToHashSet();
            return existing with{Publications=results
                .Concat((existing.Publications??[]).Where(p=>!keys.Contains((p.CommitSha,p.Result.TargetFingerprint))))
                .Take(100).ToArray()};
        },ct);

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
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await JsonSerializer.SerializeAsync(stream,entries.ToArray(),Options,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();File.Move(temp,_path,true);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }finally{_gate.Release();}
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
