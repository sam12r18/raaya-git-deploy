using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public enum CommitPublicationState { Unknown, Published, Partial, NotPublished, Excluded }

public sealed record PublicationPathProgress(string? Path,int Completed,int Total,int Skipped,int Uncertain,int CommitIndex=1,int CommitCount=1);

public sealed record CommitPublicationResult(CommitPublicationState State,int Matched,int Different,int Skipped,int Uncertain,
    string TargetFingerprint,DateTimeOffset CheckedAt,string? Detail=null,int Superseded=0,int CheckoutMatches=0,string? ComparedHead=null,int PolicyExcluded=0,IReadOnlyList<string>? ComparedDestinations=null,DateTimeOffset? InvalidatedAt=null);

/// <summary>Read-only comparison of committed paths with historical blobs and reachable, clean checked-out deployment versions.</summary>
public sealed class DesktopCommitPublicationService(IGitRepositoryService git,IRemoteBlobReader remote)
{
    private const long MaxBatchBytes=100*1024*1024;
    public async Task<CommitPublicationResult> CompareAsync(string repository,string commit,ServerProfile profile,
        CancellationToken ct,IProgress<(int Completed,int Total)>? progress=null,IReadOnlyList<string>? exclusions=null,IProgress<PublicationPathProgress>? pathProgress=null)
    {
        var excluded=ProjectPathExclusions.Normalize(exclusions);
        if(commit.Length is not (40 or 64)||!commit.All(Uri.IsHexDigit))throw new ArgumentException("An exact commit SHA is required.");
        var context=await git.GetContextAsync(repository,ct).ConfigureAwait(false);
        var fingerprint=ServerTargetIdentity.Fingerprint(profile);
        var rules=DeploymentPathMappings.Normalize(profile.PathMappings,profile.RemoteRoot);
        if(rules.Count==0)rules=DeploymentPathMappings.Normalize([new(".",profile.RemoteRoot)],profile.RemoteRoot);
        var changes=await git.GetCommitChangesAsync(repository,commit,ct).ConfigureAwait(false);
        if(changes.Count>1000)throw new InvalidOperationException("Too many paths to compare at once.");
        var candidates=new Dictionary<string,string>(StringComparer.Ordinal);
        int skipped=0, matched=0,different=0,uncertain=0,limit=0,unavailable=0,superseded=0,checkoutMatches=0,policyExcluded=0;
        foreach(var change in changes)
        {
            var path=change.Path;
            if(ProjectPathExclusions.Match(excluded,path) is not null){skipped++;policyExcluded++;continue;}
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
        // Direct history uploads deploy the current checked-out HEAD, not the historical tree.
        // Include that committed version only for an ancestor of HEAD. A clean checkout may
        // have different physical bytes from the Git blob (e.g. LF -> CRLF on Windows).
        var reachable=await git.IsAncestorAsync(repository,commit,context.HeadSha,ct).ConfigureAwait(false);
        var headBlobs=reachable
            ?(await git.GetCommitBlobEntriesAsync(repository,context.HeadSha,candidates.Keys.ToArray(),ct).ConfigureAwait(false))
                .ToDictionary(b=>b.Path,StringComparer.Ordinal)
            :new Dictionary<string,GitCommitBlobEntry>(StringComparer.Ordinal);
        var comparable=candidates.Where(pair=>blobs.ContainsKey(pair.Key)).ToArray();
        skipped+=candidates.Count-comparable.Length;
        long total=0;
        int completed=0;
        pathProgress?.Report(new(null,0,comparable.Length,skipped,uncertain));
        foreach(var (path,destination) in comparable)
        {
            ct.ThrowIfCancellationRequested();
            var historical=blobs[path];
            // File-level progress uses actual comparable paths; excluded paths never become active.
            pathProgress?.Report(new(path,completed,comparable.Length,skipped,uncertain));
            var variants=new List<ExpectedVersion>();
            if(ValidBlob(historical)) variants.Add(new(historical.Size,historical,null,false));
            if(headBlobs.TryGetValue(path,out var head)&&ValidBlob(head))
            {
                var newer=!string.Equals(head.ObjectSha,historical.ObjectSha,StringComparison.OrdinalIgnoreCase);
                if(newer)variants.Add(new(head.Size,head,null,true));
                if(await CleanCheckoutVersionAsync(context,path,newer,ct).ConfigureAwait(false) is {} checkout)
                    variants.Add(checkout);
            }
            if(variants.Count==0){uncertain++;limit++;completed++;pathProgress?.Report(new(null,completed,comparable.Length,skipped,uncertain));continue;}
            // Probe each distinct possible byte length at most once; matching current checkout
            // bytes is preferred by transfer behavior, but exact historical bytes remain valid.
            var sizes=variants.Select(v=>v.Size).Distinct().OrderByDescending(size=>variants.Any(v=>v.Size==size&&v.CheckoutHash is not null)).ToArray();
            bool unknown=false,matchedPath=false,limited=false;
            foreach(var size in sizes)
            {
                if(total+size>MaxBatchBytes){unknown=true;limited=true;continue;}
                total+=size;
                try
                {
                    var result=await remote.ReadBlobAsync(profile,destination,size,ct).ConfigureAwait(false);
                    if(result.Kind==RemoteBlobReadKind.Content&&result.Bytes is {} content)
                    {
                        var match=variants.FirstOrDefault(v=>v.Size==size&&v.Matches(content));
                        if(match is not null)
                        {
                            matched++;matchedPath=true;
                            if(match.Superseded)superseded++;
                            if(match.CheckoutHash is not null)checkoutMatches++;
                            break;
                        }
                    }
                    else if(result.Kind==RemoteBlobReadKind.Missing)break;
                    else if(result.Kind!=RemoteBlobReadKind.DifferentSize)unknown=true;
                }
                catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
                catch{unknown=true;}
            }
            if(!matchedPath)
            {
                if(unknown){uncertain++;if(limited)limit++;else unavailable++;}
                else different++;
            }
            completed++;
            progress?.Report((completed,comparable.Length));
            pathProgress?.Report(new(null,completed,comparable.Length,skipped,uncertain));
        }
        if(await git.GetContextAsync(repository,ct).ConfigureAwait(false)!=context)
            throw new InvalidOperationException("The checked-out HEAD changed during publication verification.");
        var state=uncertain==0&&matched+different==0&&policyExcluded>0?CommitPublicationState.Excluded
            :uncertain>0||matched+different==0?CommitPublicationState.Unknown
            :different==0?CommitPublicationState.Published
            :matched==0?CommitPublicationState.NotPublished:CommitPublicationState.Partial;
        var detail=new List<string>();
        if(limit>0)detail.Add($"{limit} path(s) exceeded the bounded verification limit.");
        if(unavailable>0)detail.Add($"{unavailable} path(s) could not be read reliably from the configured host; check connectivity, credentials, mappings and file access, then recheck.");
        if(matched+different==0&&uncertain==0)detail.Add("No comparable mapped regular files in this commit.");
        if(superseded>0)detail.Add($"{superseded} path(s) match a newer version from the checked-out HEAD, not the historical commit bytes.");
        if(checkoutMatches>0)detail.Add($"{checkoutMatches} path(s) match verified clean checkout bytes (including Git line-ending conversion).");
        if(policyExcluded>0)detail.Add($"{policyExcluded} path(s) intentionally excluded by project rules; never compared with the host.");
        if(skipped>0)detail.Add($"{skipped} path(s) excluded (unmapped, protected, deletion, or not a regular file).");
        return new(state,matched,different,skipped,uncertain,fingerprint,DateTimeOffset.UtcNow,string.Join(" ",detail),superseded,checkoutMatches,context.HeadSha,policyExcluded,comparable.Select(pair=>pair.Value).ToArray());
    }

    private static bool ValidBlob(GitCommitBlobEntry blob)=>
        blob.ObjectSha.Length is (40 or 64)&&blob.ObjectSha.All(Uri.IsHexDigit)&&blob.Size>=0&&blob.Size<=BoundedRemoteBlob.MaxBytes;

    private sealed record ExpectedVersion(long Size,GitCommitBlobEntry? Blob,string? CheckoutHash,bool Superseded)
    {
        public bool Matches(byte[] content)=>content.LongLength==Size&&
            (Blob is not null?DesktopCommitPublicationService.Matches(Blob,content):
                string.Equals(Convert.ToHexString(SHA256.HashData(content)),CheckoutHash,StringComparison.Ordinal));
    }

    private async Task<ExpectedVersion?> CleanCheckoutVersionAsync(GitRepositoryContext context,string path,bool newer,CancellationToken ct)
    {
        try
        {
            // IsSelectedHeadFileCleanAsync uses Git's clean filters and verifies both HEAD and index.
            // Never use arbitrary working-tree content to mark a commit published.
            var local=Path.GetFullPath(Path.Combine(context.RootPath,path.Replace('/',Path.DirectorySeparatorChar)));
            var relative=Path.GetRelativePath(context.RootPath,local);
            if(Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                return null;
            var attributes=File.GetAttributes(local);
            if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)return null;
            for(var parent=Path.GetDirectoryName(local);parent is not null&&!string.Equals(parent,context.RootPath,
                    OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);parent=Path.GetDirectoryName(parent))
                if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)return null;
            await using var stream=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read);
            var length=stream.Length;
            if(length<0||length>BoundedRemoteBlob.MaxBytes||
                !await git.IsSelectedHeadFileCleanAsync(context.RootPath,context.HeadSha,path,ct).ConfigureAwait(false))return null;
            var read=await BoundedRemoteBlob.ReadAsync(stream,length,ct).ConfigureAwait(false);
            if(read.Kind!=RemoteBlobReadKind.Content||read.Bytes is null||stream.Length!=length||
                !await git.IsSelectedHeadFileCleanAsync(context.RootPath,context.HeadSha,path,ct).ConfigureAwait(false))return null;
            return new(length,null,Convert.ToHexString(SHA256.HashData(read.Bytes)),newer);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
        catch(InvalidOperationException){return null;}
    }

    /// <summary>Recheck selected commits after an actual upload. Persist evidence for the same bound host only.</summary>
    public async Task<IReadOnlyList<DesktopCommitPublication>> VerifyAfterUploadAsync(string repository,
        IReadOnlyList<string> commits,ServerProfile profile,DeploymentResult transfer,JsonDesktopProjectCatalog catalog,
        CancellationToken ct,IProgress<(int Completed,int Total)>? progress=null,string? uploadedHead=null,IProgress<PublicationPathProgress>? pathProgress=null)
    {
        if(transfer.Stopped||commits.Count==0)return [];
        var excludedOnly=transfer.UploadedCount==0&&transfer.Items.Count>0&&transfer.Items.Any(i=>i.Operation.ProjectExcluded)&&transfer.Items.All(i=>i.Status==DeploymentItemStatus.Skipped);
        if(transfer.UploadedCount==0&&!excludedOnly)return [];
        if(uploadedHead is not null&&(await git.GetContextAsync(repository,ct).ConfigureAwait(false)).HeadSha!=uploadedHead)
            throw new InvalidOperationException("The checked-out HEAD changed after upload. Recheck the intended version explicitly.");
        return await VerifySelectedAsync(repository,commits,profile,catalog,ct,progress,allowRemoteRead:!excludedOnly,pathProgress:pathProgress).ConfigureAwait(false);
    }

    /// <summary>Explicit read-only manual comparison; external uploads can be detected without any local upload history.</summary>
    public async Task<IReadOnlyList<DesktopCommitPublication>> VerifySelectedAsync(string repository,
        IReadOnlyList<string> commits,ServerProfile profile,JsonDesktopProjectCatalog catalog,
        CancellationToken ct,IProgress<(int Completed,int Total)>? progress=null,bool allowRemoteRead=true,IProgress<PublicationPathProgress>? pathProgress=null)
    {
        var selected=commits.Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
        if(selected.Any(sha=>sha.Length is not (40 or 64)||!sha.All(Uri.IsHexDigit)))
            throw new ArgumentException("Expected exact commit SHAs.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository));
        var project=(await catalog.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal));
        var fingerprint=ServerTargetIdentity.Fingerprint(profile);
        if(project is null||!project.MatchesEffectiveTarget(profile))
            throw new InvalidOperationException("The saved project destination changed before verification.");
        var exclusions=project!.ExclusionRules();
        var checkedContext=await git.GetContextAsync(root,ct).ConfigureAwait(false);
        var verifier=new DesktopCommitPublicationService(git,new BatchReader(allowRemoteRead?remote:new NoRemoteRead()));
        var results=new List<DesktopCommitPublication>(selected.Length);
        foreach(var sha in selected)
        {
            ct.ThrowIfCancellationRequested();
            CommitPublicationResult result;
            var commitIndex=results.Count+1;
            var detailProgress=pathProgress is null?null:new InlinePathProgress(p=>pathProgress.Report(p with{CommitIndex=commitIndex,CommitCount=selected.Length}));
            try {result=await verifier.CompareAsync(root,sha,profile,ct,exclusions:exclusions,pathProgress:detailProgress).ConfigureAwait(false);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch {result=new(CommitPublicationState.Unknown,0,0,0,1,fingerprint,DateTimeOffset.UtcNow,"Commit metadata or mapped host verification could not complete.");}
            results.Add(new(sha,result));
            progress?.Report((results.Count,selected.Length));
        }
        var current=(await catalog.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal));
        if(current is null||!current.MatchesEffectiveTarget(profile)||!current.ExclusionRules().SequenceEqual(exclusions,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("The saved project destination changed during verification.");
        if(await git.GetContextAsync(root,ct).ConfigureAwait(false)!=checkedContext||
            results.Any(r=>r.Result.ComparedHead is not null&&r.Result.ComparedHead!=checkedContext.HeadSha))
            throw new InvalidOperationException("The checked-out HEAD changed during publication verification.");
        await catalog.RecordPublicationsAsync(root,results,ct,expectedExclusions:exclusions,expectedTargetId:profile.Id).ConfigureAwait(false);
        return results;
    }

    private sealed class InlinePathProgress(Action<PublicationPathProgress> callback):IProgress<PublicationPathProgress>
    {
        public void Report(PublicationPathProgress value)=>callback(value);
    }

    private sealed class NoRemoteRead:IRemoteBlobReader
    {
        public Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)=>
            Task.FromResult(new RemoteBlobRead(RemoteBlobReadKind.Unknown,null));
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
