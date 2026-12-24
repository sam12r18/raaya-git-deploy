using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public enum CommitPublicationState { Unknown, Published, Partial, NotPublished }

public sealed record CommitPublicationResult(CommitPublicationState State,int Matched,int Different,int Skipped,int Uncertain,
    string TargetFingerprint,DateTimeOffset CheckedAt,string? Detail=null);

/// <summary>Read-only comparison of exact committed content with an explicitly bound destination.</summary>
public sealed class DesktopCommitPublicationService(IGitRepositoryService git,IRemoteBlobReader remote)
{
    private const long MaxBatchBytes=100*1024*1024;
    public async Task<CommitPublicationResult> CompareAsync(string repository,string commit,ServerProfile profile,
        CancellationToken ct,IProgress<(int Completed,int Total)>? progress=null)
    {
        if(commit.Length is not (40 or 64)||!commit.All(Uri.IsHexDigit))throw new ArgumentException("An exact commit SHA is required.");
        var fingerprint=ServerTargetIdentity.Fingerprint(profile);
        var rules=DeploymentPathMappings.Normalize(profile.PathMappings,profile.RemoteRoot);
        if(rules.Count==0)rules=DeploymentPathMappings.Normalize([new(".",profile.RemoteRoot)],profile.RemoteRoot);
        var changes=await git.GetCommitChangesAsync(repository,commit,ct).ConfigureAwait(false);
        if(changes.Count>1000)throw new InvalidOperationException("Too many paths to compare at once.");
        var candidates=new Dictionary<string,string>(StringComparer.Ordinal);
        int skipped=0, matched=0,different=0,uncertain=0,limit=0,unavailable=0;
        foreach(var change in changes)
        {
            var path=change.Path;
            if(change.Kind is not (GitChangeKind.Added or GitChangeKind.Modified or GitChangeKind.Renamed)
                || IsProtected(path) || path.Contains('\\')) {skipped++;continue;}
            string? destination;
            try {destination=DeploymentPathMappings.TryResolve(rules,path);}
            catch(InvalidOperationException){skipped++;continue;}
            if(destination is null || IsProtected(destination)){skipped++;continue;}
            candidates.Add(path,destination);
        }
        if(candidates.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=candidates.Count)
            throw new InvalidOperationException("Multiple committed paths map to the same remote destination.");
        var blobs=(await git.GetCommitBlobEntriesAsync(repository,commit,candidates.Keys.ToArray(),ct).ConfigureAwait(false))
            .ToDictionary(b=>b.Path,StringComparer.Ordinal);
        var eligible=new List<(GitCommitBlobEntry Blob,string Destination)>();
        long total=0;
        foreach(var (path,destination) in candidates)
        {
            if(!blobs.TryGetValue(path,out var blob)) {skipped++;continue;} // e.g. symlink or submodule
            if(blob.ObjectSha.Length is not (40 or 64)||!blob.ObjectSha.All(Uri.IsHexDigit)
                ||blob.Size<0||blob.Size>BoundedRemoteBlob.MaxBytes||total+blob.Size>MaxBatchBytes)
            {uncertain++;limit++;continue;}
            total+=blob.Size;
            eligible.Add((blob,destination));
        }
        int completed=0;
        foreach(var (blob,destination) in eligible)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result=await remote.ReadBlobAsync(profile,destination,blob.Size,ct).ConfigureAwait(false);
                switch(result.Kind)
                {
                    case RemoteBlobReadKind.Content when result.Bytes is not null:
                        if(Matches(blob,result.Bytes))matched++;else different++;
                        break;
                    case RemoteBlobReadKind.Missing or RemoteBlobReadKind.DifferentSize:different++;break;
                    default:uncertain++;unavailable++;break;
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch{uncertain++;unavailable++;}
            progress?.Report((++completed,eligible.Count));
        }
        var state=uncertain>0||matched+different==0?CommitPublicationState.Unknown
            :different==0?CommitPublicationState.Published
            :matched==0?CommitPublicationState.NotPublished:CommitPublicationState.Partial;
        var detail=new List<string>();
        if(limit>0)detail.Add($"{limit} path(s) exceeded the bounded verification limit.");
        if(unavailable>0)detail.Add($"{unavailable} path(s) could not be read reliably from the configured host; check connectivity, credentials, mappings and file access, then recheck.");
        if(matched+different==0&&uncertain==0)detail.Add("No comparable mapped regular files in this commit.");
        return new(state,matched,different,skipped,uncertain,fingerprint,DateTimeOffset.UtcNow,string.Join(" ",detail));
    }

    /// <summary>Recheck selected commits after an actual upload. Persist evidence for the same bound host only.</summary>
    public async Task<IReadOnlyList<DesktopCommitPublication>> VerifyAfterUploadAsync(string repository,
        IReadOnlyList<string> commits,ServerProfile profile,DeploymentResult transfer,JsonDesktopProjectCatalog catalog,
        CancellationToken ct,IProgress<(int Completed,int Total)>? progress=null)
    {
        if(transfer.Stopped||transfer.UploadedCount==0||commits.Count==0)return [];
        return await VerifySelectedAsync(repository,commits,profile,catalog,ct,progress).ConfigureAwait(false);
    }

    /// <summary>Explicit read-only manual comparison; external uploads can be detected without any local upload history.</summary>
    public async Task<IReadOnlyList<DesktopCommitPublication>> VerifySelectedAsync(string repository,
        IReadOnlyList<string> commits,ServerProfile profile,JsonDesktopProjectCatalog catalog,
        CancellationToken ct,IProgress<(int Completed,int Total)>? progress=null)
    {
        var selected=commits.Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
        if(selected.Any(sha=>sha.Length is not (40 or 64)||!sha.All(Uri.IsHexDigit)))
            throw new ArgumentException("Expected exact commit SHAs.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository));
        var project=(await catalog.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal));
        var fingerprint=ServerTargetIdentity.Fingerprint(profile);
        if(project?.ResolveTarget([profile]) is null)
            throw new InvalidOperationException("The saved project destination changed before verification.");
        var verifier=new DesktopCommitPublicationService(git,new BatchReader(remote));
        var results=new List<DesktopCommitPublication>(selected.Length);
        foreach(var sha in selected)
        {
            ct.ThrowIfCancellationRequested();
            CommitPublicationResult result;
            try {result=await verifier.CompareAsync(root,sha,profile,ct).ConfigureAwait(false);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch {result=new(CommitPublicationState.Unknown,0,0,0,1,fingerprint,DateTimeOffset.UtcNow,"Commit metadata or mapped host verification could not complete.");}
            results.Add(new(sha,result));
            progress?.Report((results.Count,selected.Length));
        }
        var current=(await catalog.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal));
        if(current?.ResolveTarget([profile]) is null)
            throw new InvalidOperationException("The saved project destination changed during verification.");
        await catalog.RecordPublicationsAsync(root,results,ct).ConfigureAwait(false);
        return results;
    }

    // One bounded, request-local snapshot for overlapping paths across the selected commits.
    private sealed class BatchReader(IRemoteBlobReader source):IRemoteBlobReader
    {
        private readonly Dictionary<(string Path,long Size),RemoteBlobRead> _reads=new();
        private long _reserved;
        public async Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)
        {
            if(_reads.TryGetValue((path,expectedSize),out var cached))return cached;
            if(_reads.Count>=1000||expectedSize<0||expectedSize>BoundedRemoteBlob.MaxBytes||_reserved+expectedSize+1>MaxBatchBytes)
                return new(RemoteBlobReadKind.Unknown,null);
            _reserved+=expectedSize+1;
            RemoteBlobRead result;
            try{result=await source.ReadBlobAsync(profile,path,expectedSize,ct).ConfigureAwait(false);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch{result=new(RemoteBlobReadKind.Unknown,null);}
            if(result.Bytes is {} bytes && bytes.LongLength>expectedSize)
                result=new(RemoteBlobReadKind.DifferentSize,null);
            _reads.Add((path,expectedSize),result);
            return result;
        }
    }

    private static bool Matches(GitCommitBlobEntry blob,byte[] content)
    {
        if(content.LongLength!=blob.Size)return false;
        using var hash=IncrementalHash.CreateHash(blob.ObjectSha.Length==40?HashAlgorithmName.SHA1:HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes("blob "+blob.Size.ToString(CultureInfo.InvariantCulture)+"\0"));
        hash.AppendData(content);
        return Convert.ToHexString(hash.GetHashAndReset()).Equals(blob.ObjectSha,StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProtected(string path)=>path.Split('/').Any(name=>
        name.Equals(".git",StringComparison.OrdinalIgnoreCase)||
        name.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)||
        ProtectedNames.Contains(name)||ProtectedExtensions.Contains(Path.GetExtension(name)));
    private static readonly HashSet<string> ProtectedNames=new(StringComparer.OrdinalIgnoreCase)
        {".env",".npmrc",".pypirc",".git-credentials","auth.json","credentials.json","secrets.json","id_rsa","id_ed25519"};
    private static readonly HashSet<string> ProtectedExtensions=new(StringComparer.OrdinalIgnoreCase)
        {".pem",".key",".pfx",".p12",".kdbx",".keystore",".jks",".ppk",".sqlite",".sqlite3",".db",".sql"};
}
