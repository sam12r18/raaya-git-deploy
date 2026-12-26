using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using System.Security.Cryptography;

namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Separate reviewed copy of a non-sensitive remote file into one clean tracked working file.
/// No staging, commit, automatic sync or new local directory creation.</summary>
public sealed class RemoteToLocalCopy(RemoteProjectFileWorkspace host,IGitRepositoryService git,string repository,Func<bool> scopeCurrent,IReadOnlyList<string>? exclusions=null)
{
    private readonly Guid _sessionId=Guid.NewGuid();
    public sealed class Review
    {
        internal Review(Guid sessionId,string remote,string relative,string localSha,string remoteSha,GitRepositoryContext context,string localText,string remoteText)
        {SessionId=sessionId;RemotePath=remote;RelativePath=relative;LocalSha=localSha;RemoteSha=remoteSha;Context=context;LocalText=localText;RemoteText=remoteText;}
        public string RemotePath {get;}
        public string RelativePath {get;}
        [System.Text.Json.Serialization.JsonIgnore] public string LocalText {get;}
        [System.Text.Json.Serialization.JsonIgnore] public string RemoteText {get;}
        internal Guid SessionId {get;}
        internal string LocalSha {get;}
        internal string RemoteSha {get;}
        internal GitRepositoryContext Context {get;}
        internal bool Consumed {get;set;}
        public override string ToString()=>"[reviewed remote to local copy]";
    }
    public static string ReverseMap(ServerProfile profile,string remote)
    {
        remote=RemoteEditorPaths.RequireFile(profile,remote);
        if(RemoteEditorPaths.IsSensitive(remote))throw new InvalidOperationException("Sensitive host files are never copied to a local repository.");
        var mappings=DeploymentPathMappings.Normalize(profile.PathMappings,profile.RemoteRoot);
        if(mappings.Count==0)mappings=DeploymentPathMappings.Normalize([new(".",profile.RemoteRoot)],profile.RemoteRoot);
        var candidates=new HashSet<string>(StringComparer.Ordinal);
        foreach(var mapping in mappings)
        {
            var directory=mapping.RemoteDirectory.TrimEnd('/');
            var prefix=directory+"/";
            if(!remote.StartsWith(prefix,StringComparison.Ordinal))continue;
            var suffix=remote[prefix.Length..];
            if(suffix.Length==0)continue;
            var relative=mapping.LocalPrefix=="."?suffix:mapping.LocalPrefix+"/"+suffix;
            if(DeploymentPathMappings.TryResolve(mappings,relative)==remote)candidates.Add(relative);
        }
        if(candidates.Count!=1)throw new InvalidOperationException("This host path has no unique reverse mapping to a local file.");
        var chosen=candidates.Single();
        if(RemoteEditorPaths.IsSensitive(chosen)||ProjectFileBrowser.IsSensitivePath(chosen))
            throw new InvalidOperationException("Sensitive host files are never copied to a local repository.");
        return chosen;
    }
    private static async Task<(string Hash,string Text)> ReadLocalAsync(string root,string relative,CancellationToken ct)
    {
        var path=ProjectFileBrowser.ValidateFile(root,relative);
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var preview=await BoundedFilePreview.ReadAsync(stream,ct).ConfigureAwait(false);
        if(preview.Kind!=RemoteFilePreviewKind.Content||preview.Bytes is null)
            throw new InvalidOperationException("The local file is not bounded text.");
        try{
            if(preview.Bytes.Contains((byte)0))throw new InvalidOperationException("The local file is not text.");
            var hash=Convert.ToHexString(SHA256.HashData(preview.Bytes));
            var text=new System.Text.UTF8Encoding(false,true).GetString(preview.Bytes);
            return (hash,text);
        }finally{CryptographicOperations.ZeroMemory(preview.Bytes);}
    }
    private void RequireScope(){if(!scopeCurrent())throw new InvalidOperationException("The selected project changed. Review the copy again.");}
    public async Task<Review> PrepareAsync(string remote,CancellationToken ct)
    {
        RequireScope();
        var profile=await host.RevalidateAsync(ct).ConfigureAwait(false);
        var relative=ReverseMap(profile,remote);
        if(ProjectPathExclusions.Match(ProjectPathExclusions.Normalize(exclusions),relative) is not null)
            throw new InvalidOperationException("This local path is excluded by the current project rules.");
        var context=await git.GetContextAsync(repository,ct).ConfigureAwait(false);
        if(!await git.IsSelectedHeadFileCleanAsync(repository,context.HeadSha,relative,ct).ConfigureAwait(false))
            throw new InvalidOperationException("The mapped local file is not tracked and clean. Commit or resolve local changes first.");
        var local=await ReadLocalAsync(repository,relative,ct).ConfigureAwait(false);
        var document=await host.OpenAsync(remote,ct).ConfigureAwait(false);
        RequireScope();
        return new(_sessionId,remote,relative,local.Hash,document.Sha256,context,local.Text,document.Text);
    }
    public async Task ApplyAsync(Review review,bool confirmed,CancellationToken ct)
    {
        if(!confirmed||review.Consumed||review.SessionId!=_sessionId)throw new InvalidOperationException("Explicit review of this copy is required.");
        review.Consumed=true;
        RequireScope();
        var profile=await host.RevalidateAsync(ct).ConfigureAwait(false);
        if(ReverseMap(profile,review.RemotePath)!=review.RelativePath)throw new InvalidOperationException("The project mapping changed.");
        var remote=await host.OpenAsync(review.RemotePath,ct).ConfigureAwait(false);
        if(remote.Sha256!=review.RemoteSha)throw new InvalidOperationException("The remote file changed after review. Compare again.");
        var bytes=remote.Encode(remote.Text);
        var path=ProjectFileBrowser.ValidateFile(repository,review.RelativePath);
        var stage=Path.Combine(Path.GetDirectoryName(path)!,".raaya-copy-"+Guid.NewGuid().ToString("N")+".tmp");
        async Task CheckLocal()
        {
            RequireScope();
            if(await git.GetContextAsync(repository,ct).ConfigureAwait(false)!=review.Context||
                !await git.IsSelectedHeadFileCleanAsync(repository,review.Context.HeadSha,review.RelativePath,ct).ConfigureAwait(false)||
                ProjectFileBrowser.ValidateFile(repository,review.RelativePath)!=path||
                (await ReadLocalAsync(repository,review.RelativePath,ct).ConfigureAwait(false)).Hash!=review.LocalSha)
                throw new InvalidOperationException("The local file or Git revision changed after review. Nothing was copied.");
        }
        try{
            await CheckLocal().ConfigureAwait(false);
            if(review.LocalSha==review.RemoteSha)return;
            await using(var temp=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {await temp.WriteAsync(bytes,ct).ConfigureAwait(false);temp.Flush(true);}
            var latest=await host.OpenAsync(review.RemotePath,ct).ConfigureAwait(false);
            if(latest.Sha256!=review.RemoteSha)throw new InvalidOperationException("The remote file changed after review. Nothing was copied.");
            await CheckLocal().ConfigureAwait(false);
            await host.RevalidateAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Replace(stage,path,null);
            if((await ReadLocalAsync(repository,review.RelativePath,ct).ConfigureAwait(false)).Hash!=review.RemoteSha)
                throw new InvalidOperationException("Local replacement could not be verified. Inspect the file before retrying.");
        }
        finally{CryptographicOperations.ZeroMemory(bytes);if(File.Exists(stage))File.Delete(stage);}
    }
}
