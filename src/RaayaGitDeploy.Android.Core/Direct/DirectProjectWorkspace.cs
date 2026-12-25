using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>Non-secret project metadata; per-project access credentials live in platform keystore stores.</summary>
public sealed record DirectProject(string Id, string Name, string Repository, string Branch, string ProfileId,
    string GitHubUser, string? FetchedHead = null, string? PulledHead = null, bool PreviewBeforeUpload = false, int? FetchedAheadCount = null, IReadOnlyList<DirectPublicationEvidence>? Publications = null, IReadOnlyList<string>? ExcludedPaths = null, long? GitHubAccountId = null, DirectProjectDestination? Destination = null)
{
    public static DirectProject Create(string name, string repository, string branch, string profileId, string githubUser) =>
        new DirectProject(Guid.NewGuid().ToString("N"),name.Trim(),repository.Trim(),branch.Trim(),profileId.Trim(),githubUser.Trim()).Validate();

    public bool IsLinkedTo(DirectGitHubAccount? account)=>account is not null && GitHubAccountId==account.Id;
    public DirectProject LinkGitHub(DirectGitHubAccount account,string repository,string branch)
    {
        account.Validate();
        var canonical=DirectGitHubRepositoryIdentity.Normalize(repository);
        var targetBranch=branch.Trim();
        var changed=!IsLinkedTo(account)||!string.Equals(Repository,canonical,StringComparison.OrdinalIgnoreCase)||Branch!=targetBranch;
        var next=this with {GitHubAccountId=account.Id,GitHubUser=account.Login,Repository=canonical,Branch=targetBranch};
        return (changed?next with{FetchedHead=null,PulledHead=null,FetchedAheadCount=null,Publications=null}:next).Validate();
    }

    public DirectProject WithFetched(string sha,int? aheadCount=null) => (this with { FetchedHead = ValidateSha(sha),FetchedAheadCount=aheadCount }).Validate();
    public DirectProject WithPulled() => FetchedHead is null
        ? throw new InvalidOperationException("Fetch the remote branch first.")
        : this with { PulledHead = FetchedHead,FetchedAheadCount=0 };
    public DirectProject SwitchBranch(string branch) => branch == Branch ? this
        : (this with { Branch = branch.Trim(), FetchedHead = null, PulledHead = null,FetchedAheadCount=null,Publications=null }).Validate();
    public DirectProject WithExcludedPaths(IEnumerable<string>? paths)
    {
        var normalized=ProjectPathExclusions.Normalize(paths);
        var previous=ProjectPathExclusions.Normalize(ExcludedPaths);
        return (this with {ExcludedPaths=normalized,Publications=previous.SequenceEqual(normalized,StringComparer.OrdinalIgnoreCase)?Publications:null}).Validate();
    }
    public DirectProject WithDestination(ServerProfile host,string root,IEnumerable<DeploymentPathMapping>? mappings)
    {
        var destination=DirectProjectDestination.Create(host,root,mappings);
        var matching=Publications?.Where(p=>p.Result.TargetFingerprint==destination.TargetFingerprint).ToArray();
        return (this with{ProfileId=host.Id,Destination=destination,Publications=matching}).Validate();
    }

    public ServerProfile? ResolveTarget(IEnumerable<ServerProfile> hosts)=>
        Destination?.Resolve(hosts.SingleOrDefault(h=>h.Id==ProfileId));

    public DirectProject WithPublication(string commit,DirectPublicationResult result)
    {
        ValidateSha(commit);
        var evidence=(Publications??[]).Where(x=>x.CommitSha!=commit||x.Result.TargetFingerprint!=result.TargetFingerprint)
            .Append(new DirectPublicationEvidence(commit,result)).OrderByDescending(x=>x.Result.CheckedAt).Take(300).ToArray();
        return this with { Publications=evidence };
    }

    public DirectPublicationResult? PublicationFor(string commit,string targetFingerprint) =>
        Publications?.FirstOrDefault(x=>x.CommitSha==commit&&x.Result.TargetFingerprint==targetFingerprint)?.Result;

    public DirectProject Validate()
    {
        if (!Guid.TryParseExact(Id,"N",out _) || !ValidText(ProfileId,160))
            throw new ArgumentException("Invalid project metadata.");
        if (!ValidText(Name,120)) throw new ArgumentException("Invalid project name.","name");
        if (!Regex.IsMatch(Repository ?? "", @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z") ||
            Repository!.Split('/')[1] is "." or "..")
            throw new ArgumentException("Invalid repository; use owner/repo.","repository");
        if (!ValidText(Branch,256)) throw new ArgumentException("Invalid branch.","branch");
        if (!Regex.IsMatch(GitHubUser ?? "", @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}\z"))
            throw new ArgumentException("Invalid GitHub username.","githubUser");
        if (GitHubAccountId is <=0) throw new ArgumentException("Invalid GitHub account id.");
        if (FetchedHead is not null) ValidateSha(FetchedHead);
        if (PulledHead is not null) ValidateSha(PulledHead);
        _ = ProjectPathExclusions.Normalize(ExcludedPaths);
        Destination?.Validate();
        return this;
    }
    private static bool ValidText(string? value,int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
    private static string ValidateSha(string value) => Regex.IsMatch(value ?? "", @"\A[0-9a-fA-F]{40}\z")
        ? value!.ToLowerInvariant() : throw new ArgumentException("Invalid Git object identifier.");
}

public sealed record DirectPublicationEvidence(string CommitSha,DirectPublicationResult Result);

[JsonSerializable(typeof(DirectProject[]))]
internal partial class DirectProjectJsonContext : JsonSerializerContext { }

public sealed class DirectProjectWorkspace(string filePath)
{
    private readonly SemaphoreSlim _gate = new(1,1);
    public async Task<IReadOnlyList<DirectProject>> LoadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(DirectProject project,CancellationToken ct)
    {
        project.Validate();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try {
            var entries = (await ReadAsync(ct).ConfigureAwait(false)).ToList();
            var index = entries.FindIndex(item => item.Id == project.Id);
            if (index < 0) entries.Add(project); else entries[index] = project;
            if (entries.Count > 500) throw new InvalidOperationException("Too many projects.");
            var folder = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
            Directory.CreateDirectory(folder);
            var temp = Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try {
                await using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await JsonSerializer.SerializeAsync(stream,entries.ToArray(),DirectProjectJsonContext.Default.DirectProjectArray,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                File.Move(temp,filePath,true);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        } finally { _gate.Release(); }
    }
    private async Task<DirectProject[]> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(filePath)) return [];
        await using var stream = File.OpenRead(filePath);
        var entries = await JsonSerializer.DeserializeAsync(stream,DirectProjectJsonContext.Default.DirectProjectArray,ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("Invalid project file.");
        if (entries.Length > 500 || entries.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=entries.Length)
            throw new InvalidDataException("Invalid project IDs.");
        foreach (var project in entries) project.Validate();
        return entries;
    }
}

