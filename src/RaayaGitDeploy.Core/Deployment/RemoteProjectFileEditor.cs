using System.Security.Cryptography;
using System.Text;

namespace RaayaGitDeploy.Core.Deployment;

public enum RemoteEditorEntryKind { Directory, File }
public sealed record RemoteEditorEntry(string Name,RemoteEditorEntryKind Kind,long? Size=null);
public sealed record RemoteEditorMetadata(long Size,int UserId,int GroupId,int Mode,DateTime LastWriteUtc,bool RegularFile);
public enum RemoteEditorSaveState { Verified, Unchanged }

/// <summary>Separate editor boundary. No ordinary deployment upload/delete APIs are used.</summary>
public interface IRemoteProjectFileEditorTransport
{
    Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(ServerProfile profile,string directory,CancellationToken ct);
    Task<RemoteFilePreview> ReadEditorFileAsync(ServerProfile profile,string file,CancellationToken ct);
    Task<RemoteEditorSaveState> SaveEditorFileAsync(ServerProfile profile,string file,string expectedSha256,byte[] content,
        Func<CancellationToken,Task> revalidate,CancellationToken ct);
}

/// <summary>Host editor path and typed listing rules. The UI never exposes paths above its project root.</summary>
public static class RemoteEditorPaths
{
    public const string StagePrefix=".raaya-edit-";
    public static bool IsAllowedName(string? name)=>MappingFolderPaths.IsSafeChild(name)&&
        !name!.Equals(".git",StringComparison.OrdinalIgnoreCase)&&!name.Equals(".ssh",StringComparison.OrdinalIgnoreCase)&&
        !name.StartsWith(StagePrefix,StringComparison.OrdinalIgnoreCase);

    public static bool IsSensitive(string path)=>path.Split('/').Any(name=>
        name.Equals(".env",StringComparison.OrdinalIgnoreCase)||name.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)||
        name.Equals(".npmrc",StringComparison.OrdinalIgnoreCase)||name.Equals(".pypirc",StringComparison.OrdinalIgnoreCase)||
        name.Equals("credentials.json",StringComparison.OrdinalIgnoreCase)||name.Equals("auth.json",StringComparison.OrdinalIgnoreCase)||
        name.Equals("secrets.json",StringComparison.OrdinalIgnoreCase)||name.Equals(".git-credentials",StringComparison.OrdinalIgnoreCase)||
        name.Equals("id_rsa",StringComparison.OrdinalIgnoreCase)||name.Equals("id_ed25519",StringComparison.OrdinalIgnoreCase)||
        new[]{".pem",".key",".pfx",".p12",".ppk",".kdbx",".jks",".keystore",".db",".sqlite",".sqlite3",".sql"}.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase));

    public static string RequireDirectory(ServerProfile profile,string path)
    {
        if(!profile.UsesProjectDestination||profile.Transport is not (ServerTransportKind.Sftp or ServerTransportKind.Ftps))
            throw new InvalidOperationException("Select a saved project destination using SFTP or FTPS.");
        if(profile.Transport==ServerTransportKind.Ftps&&profile.FtpsCertificateSha256 is null)
            throw new InvalidOperationException("Test the saved FTPS connection and establish its certificate trust first.");
        if(path.Contains('\\'))throw new InvalidOperationException("Remote paths must use POSIX separators.");
        var normalized=DeploymentPathMappings.RemoteDirectory(path);
        if(!MappingFolderPaths.IsRemoteWithin(profile.RemoteRoot,normalized)||
            normalized.Split('/',StringSplitOptions.RemoveEmptyEntries).Any(n=>!IsAllowedName(n)))
            throw new InvalidOperationException("The selected path is outside the verified project destination or protected.");
        return normalized;
    }

    public static string RequireFile(ServerProfile profile,string path)
    {
        var normalized=RequireDirectory(profile,path);
        if(normalized==DeploymentPathMappings.RemoteDirectory(profile.RemoteRoot))
            throw new InvalidOperationException("Select a file inside the project destination.");
        return normalized;
    }

    public static IReadOnlyList<RemoteEditorEntry> SafeEntries(IEnumerable<RemoteEditorEntry> entries) =>
        entries.Where(e=>IsAllowedName(e.Name)).GroupBy(e=>e.Name,StringComparer.Ordinal)
            .Where(g=>g.Count()==1).Select(g=>g.Single()).OrderBy(e=>e.Kind).ThenBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).ToArray();

    // Walk from the authenticated account's visible root, not merely the last parent.
    // The delegate must use one authenticated provider connection throughout.
    public static async Task<IReadOnlyList<RemoteEditorEntry>> VerifyFolderAsync(string directory,
        Func<string,CancellationToken,Task<IReadOnlyList<RemoteEditorEntry>>> list,CancellationToken ct)
    {
        var normalized=DeploymentPathMappings.RemoteDirectory(directory);
        var current="/";
        var entries=await list(current,ct).ConfigureAwait(false);
        foreach(var part in normalized.Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            var matches=entries.Where(e=>e.Name==part).ToArray();
            if(!IsAllowedName(part)||matches.Length!=1||matches[0].Kind!=RemoteEditorEntryKind.Directory)
                throw new InvalidOperationException("An ancestor is not a verified real remote folder.");
            current=MappingFolderPaths.RemoteChild(current,part);
            entries=await list(current,ct).ConfigureAwait(false);
        }
        return entries;
    }

    public static async Task RequireRegularEntryAsync(string path,Func<string,CancellationToken,Task<IReadOnlyList<RemoteEditorEntry>>> list,CancellationToken ct)
    {
        var parent=MappingFolderPaths.RemoteParent(path);
        var name=path[(path.LastIndexOf('/')+1)..];
        var entries=await VerifyFolderAsync(parent,list,ct).ConfigureAwait(false);
        var matches=entries.Where(e=>e.Name==name).ToArray();
        if(matches.Length!=1||matches[0].Kind!=RemoteEditorEntryKind.File)
            throw new InvalidOperationException("The selected item is not an exact regular remote file.");
    }
}

/// <summary>In-memory decoded text; no disk staging, record serialization, logging or automatic local copy.</summary>
public sealed class RemoteEditorDocument
{
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    public string Path {get;}
    [System.Text.Json.Serialization.JsonIgnore] public string Text {get;}
    public string Sha256 {get;}
    public bool HasBom {get;}
    public bool Sensitive=>RemoteEditorPaths.IsSensitive(Path);
    internal Guid SessionId {get;}
    internal RemoteEditorDocument(Guid sessionId,string path,byte[] bytes)
    {
        if(bytes.Length>BoundedFilePreview.Limit||bytes.Contains((byte)0))
            throw new InvalidOperationException("Only bounded UTF-8 text files can be opened.");
        SessionId=sessionId;Path=path;Sha256=Convert.ToHexString(SHA256.HashData(bytes));
        HasBom=bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf});
        try{Text=StrictUtf8.GetString(bytes,HasBom?3:0,bytes.Length-(HasBom?3:0));}
        catch(DecoderFallbackException){throw new InvalidOperationException("This file is not valid UTF-8 text.");}
    }
    public byte[] Encode(string edited)
    {
        // Native text controls may normalize line endings; preserve a uniform original style.
        static string Normal(string text)=>text.Replace("\r\n","\n").Replace("\r","\n");
        if(Normal(edited)==Normal(Text))edited=Text;
        else
        {
            var crlf=Text.Contains("\r\n");
            var withoutPairs=Text.Replace("\r\n","");
            var lf=withoutPairs.Contains('\n');var cr=withoutPairs.Contains('\r');
            if((crlf?1:0)+(lf?1:0)+(cr?1:0)>1)
                throw new InvalidOperationException("Mixed line endings cannot be safely preserved by this editor.");
            edited=Normal(edited);
            if(crlf)edited=edited.Replace("\n","\r\n");
            else if(cr)edited=edited.Replace("\n","\r");
        }
        if(edited.Contains('\0'))throw new InvalidOperationException("Binary data is not supported.");
        byte[] bytes;
        try{bytes=StrictUtf8.GetBytes(edited);}
        catch(EncoderFallbackException){throw new InvalidOperationException("Invalid UTF-8 text.");}
        if(HasBom)bytes=new byte[]{0xef,0xbb,0xbf}.Concat(bytes).ToArray();
        if(bytes.Length>BoundedFilePreview.Limit)throw new InvalidOperationException("The edited file exceeds the 256 KiB limit.");
        return bytes;
    }
    public override string ToString()=>"[in-memory remote text document]";
}

/// <summary>A bounded exact replacement block. Sensitive values are hidden until explicit in-memory reveal.</summary>
public sealed class RemoteEditorSaveReview
{
    internal RemoteEditorDocument Original {get;}
    internal string ReplacementSha {get;}
    internal bool FirstConfirmed {get;set;}
    internal bool Consumed {get;set;}
    private readonly string _masked;
    private readonly string _revealed;
    [System.Text.Json.Serialization.JsonIgnore] public string MaskedSummary=>_masked;
    public string RevealInLocalUi()=>_revealed;
    public bool Sensitive=>Original.Sensitive;
    internal RemoteEditorSaveReview(RemoteEditorDocument original,string edited)
    {
        Original=original;
        var bytes=original.Encode(edited);
        try{
            ReplacementSha=Convert.ToHexString(SHA256.HashData(bytes));
            var text=Encoding.UTF8.GetString(bytes,original.HasBom?3:0,bytes.Length-(original.HasBom?3:0));
            static string[] Lines(string s)=>s.Replace("\r\n","\n").Replace("\r","\n").Split('\n');
            var a=Lines(original.Text);var b=Lines(text);
            var first=0;while(first<Math.Min(a.Length,b.Length)&&a[first]==b[first])first++;
            var ai=a.Length;var bi=b.Length;
            while(ai>first&&bi>first&&a[ai-1]==b[bi-1]){ai--;bi--;}
            if((ai-first)+(bi-first)>200)
                throw new InvalidOperationException("The changed block is too large to review safely. Edit a smaller block.");
            var old=a.Skip(first).Take(ai-first).Select((line,index)=>(Prefix:$"- {first+index+1}: ",Line:line));
            var next=b.Skip(first).Take(bi-first).Select((line,index)=>(Prefix:$"+ {first+index+1}: ",Line:line));
            var rows=old.Concat(next).ToArray();
            if(rows.Sum(r=>r.Line.Length)>32*1024)throw new InvalidOperationException("The changed text is too large for a safe review.");
            _revealed=rows.Length==0?"No text changes.":string.Join("\n",rows.Select(r=>r.Prefix+r.Line));
            static string Mask(string line)
            {
                var equals=line.IndexOf('=');
                var key=equals>0?line[..equals].Trim():"";
                return key.Length is >0 and <=100 && key.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')
                    ?key+"=••••": "[hidden]";
            }
            _masked=original.Sensitive&&rows.Length>0?string.Join("\n",rows.Select(r=>r.Prefix+Mask(r.Line))):_revealed;
        }finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    public override string ToString()=>"[in-memory remote edit review]";
}

/// <summary>One selected project destination. Each read/save re-resolves the current saved binding.</summary>
public sealed class RemoteProjectFileWorkspace
{
    private readonly Guid _sessionId=Guid.NewGuid();
    private readonly ServerProfile _expected;
    private readonly IRemoteProjectFileEditorTransport _transport;
    private readonly Func<CancellationToken,Task<ServerProfile>> _resolve;
    public RemoteProjectFileWorkspace(ServerProfile target,IRemoteProjectFileEditorTransport transport,
        Func<CancellationToken,Task<ServerProfile>> resolveCurrent)
    {
        _=RemoteEditorPaths.RequireDirectory(target,target.RemoteRoot);
        _expected=target;_transport=transport;_resolve=resolveCurrent;
    }
    // Provider exceptions can contain server-controlled text. Never forward arbitrary messages
    // into the native editor notice/history. Only exact safe local policy diagnostics are reused.
    private static async Task<T> SafeProviderAsync<T>(Func<Task<T>> operation,CancellationToken ct)
    {
        try{return await operation().ConfigureAwait(false);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(InvalidOperationException ex) when(ex.Message is
            "An ancestor is not a verified real remote folder." or
            "The selected item is not an exact regular remote file." or
            "The remote regular file is unavailable or too large." or
            "The current remote bytes could not be verified." or
            "The remote file changed while being read. Reopen it." or
            "The host file has changed since it was opened. Reopen and compare; nothing was saved." or
            "Safe owner, group and permissions could not be preserved. Sensitive files require private mode 0600." or
            "A private staging file with identical ownership could not be established." or
            "The staged content could not be verified." or
            "The staged bytes did not match." or
            "The staged ownership or permissions did not match." or
            "The host file changed during editing. Nothing was replaced." or
            "Direct FTPS overwrite or readback could not be confirmed. The destination may be incomplete or damaged. Reopen and inspect the remote file before retrying; no automatic retry was attempted." or
            "Atomic replacement or readback could not be confirmed. Reopen the remote file before any further edit; no non-atomic fallback was attempted." or
            "Private staging cleanup could not be verified. Inspect the host before retrying; the app did not delete the destination." or
            "Test the saved SSH connection and establish verified host-key trust before using the editor." or
            "The selected project destination or trust settings changed. Reopen the host explorer.")
        {throw new InvalidOperationException(ex.Message);}
        catch{throw new InvalidOperationException("The host editor operation could not be completed safely. Review the saved connection and folder access; reopen before retrying.");}
    }
    public string Root=>DeploymentPathMappings.RemoteDirectory(_expected.RemoteRoot);
    public bool CanAttemptAtomicSave=>_expected.Transport==ServerTransportKind.Sftp;
    public bool CanAttemptSave=>_expected.Transport is ServerTransportKind.Sftp or ServerTransportKind.Ftps;
    public async Task<ServerProfile> RevalidateAsync(CancellationToken ct)
    {
        var current=await SafeProviderAsync(()=>_resolve(ct),ct).ConfigureAwait(false);
        if(!current.UsesProjectDestination||current.Id!=_expected.Id||
            ServerTargetIdentity.Fingerprint(current)!=ServerTargetIdentity.Fingerprint(_expected)||
            current.AuthenticationMode!=_expected.AuthenticationMode||current.KeyReference!=_expected.KeyReference||
            !string.Equals(current.FtpsCertificateSha256,_expected.FtpsCertificateSha256,StringComparison.OrdinalIgnoreCase)||
            current.FtpsCertificateAutoPinned!=_expected.FtpsCertificateAutoPinned||
            !string.Equals(current.SshHostKeySha256,_expected.SshHostKeySha256,StringComparison.Ordinal))
            throw new InvalidOperationException("The selected project destination or trust settings changed. Reopen the host explorer.");
        return current;
    }
    public async Task<IReadOnlyList<RemoteEditorEntry>> ListAsync(string directory,CancellationToken ct)
    {
        var path=RemoteEditorPaths.RequireDirectory(_expected,directory);
        var profile=await RevalidateAsync(ct).ConfigureAwait(false);
        var entries=await SafeProviderAsync(()=>_transport.ListEditorEntriesAsync(profile,path,ct),ct).ConfigureAwait(false);
        await RevalidateAsync(ct).ConfigureAwait(false);
        return RemoteEditorPaths.SafeEntries(entries);
    }
    public async Task<RemoteEditorDocument> OpenAsync(string file,CancellationToken ct)
    {
        var path=RemoteEditorPaths.RequireFile(_expected,file);
        var profile=await RevalidateAsync(ct).ConfigureAwait(false);
        var result=await SafeProviderAsync(()=>_transport.ReadEditorFileAsync(profile,path,ct),ct).ConfigureAwait(false);
        try{
            await RevalidateAsync(ct).ConfigureAwait(false);
            if(result.Kind!=RemoteFilePreviewKind.Content||result.Bytes is null)
                throw new InvalidOperationException("The remote file could not be opened safely ("+result.Kind+").");
            return new(_sessionId,path,result.Bytes);
        }
        finally{if(result.Bytes is not null)CryptographicOperations.ZeroMemory(result.Bytes);}
    }
    public RemoteEditorSaveReview PrepareReview(RemoteEditorDocument original,string edited)
    {
        if(original.SessionId!=_sessionId)throw new InvalidOperationException("This file belongs to another host editor session.");
        return new(original,edited);
    }
    public void ConfirmFirstReview(RemoteEditorSaveReview review)
    {
        if(review.Original.SessionId!=_sessionId||review.Consumed)throw new InvalidOperationException("The edit review is no longer available.");
        review.FirstConfirmed=true;
    }
    public async Task<RemoteEditorSaveState> SaveReviewedAsync(RemoteEditorSaveReview review,string edited,bool finalConfirmed,CancellationToken ct)
    {
        var original=review.Original;
        if(original.SessionId!=_sessionId||review.Consumed||!review.FirstConfirmed||!finalConfirmed)
            throw new InvalidOperationException("Review and explicitly confirm the exact edited content before saving.");
        review.Consumed=true;
        if(!CanAttemptSave)throw new NotSupportedException("This transport cannot save reviewed files.");
        var path=RemoteEditorPaths.RequireFile(_expected,original.Path);
        var profile=await RevalidateAsync(ct).ConfigureAwait(false);
        var content=original.Encode(edited);
        try{
            if(Convert.ToHexString(SHA256.HashData(content))!=review.ReplacementSha)
                throw new InvalidOperationException("The edited content changed after review. Review it again.");
            var result=await SafeProviderAsync(()=>_transport.SaveEditorFileAsync(profile,path,original.Sha256,content,
                async token=>{_=await RevalidateAsync(token).ConfigureAwait(false);},ct),ct).ConfigureAwait(false);
            return result;
        }
        finally{CryptographicOperations.ZeroMemory(content);}
    }
}

/// <summary>One authenticated SFTP connection. Provider must create-only an empty stage, chmod it
/// private before writing, and implement POSIX atomic rename or throw (no delete fallback).</summary>
public interface IRemoteAtomicEditConnection
{
    Task<IReadOnlyList<RemoteEditorEntry>> ListAsync(string directory,CancellationToken ct);
    Task<RemoteEditorMetadata> StatAsync(string file,CancellationToken ct);
    Task<RemoteFilePreview> ReadAsync(string file,CancellationToken ct);
    Task CreateEmptyExclusiveAsync(string file,CancellationToken ct);
    Task SetModeAsync(string file,int mode,CancellationToken ct);
    Task WriteExistingAsync(string file,byte[] bytes,CancellationToken ct);
    Task AtomicReplaceAsync(string stage,string target,CancellationToken ct);
    Task DeleteStageAsync(string stage,CancellationToken ct);
}

public static class RemoteAtomicEditor
{
    private const int PrivateMode=384; // octal 0600
    private static async Task<(RemoteEditorMetadata Metadata,string Sha)> SnapshotAsync(IRemoteAtomicEditConnection connection,string path,CancellationToken ct)
    {
        await RemoteEditorPaths.RequireRegularEntryAsync(path,connection.ListAsync,ct).ConfigureAwait(false);
        var before=await connection.StatAsync(path,ct).ConfigureAwait(false);
        if(!before.RegularFile||before.Size<0||before.Size>BoundedFilePreview.Limit)
            throw new InvalidOperationException("The remote regular file is unavailable or too large.");
        var preview=await connection.ReadAsync(path,ct).ConfigureAwait(false);
        if(preview.Kind!=RemoteFilePreviewKind.Content||preview.Bytes is null)
            throw new InvalidOperationException("The current remote bytes could not be verified.");
        try{
            var after=await connection.StatAsync(path,ct).ConfigureAwait(false);
            await RemoteEditorPaths.RequireRegularEntryAsync(path,connection.ListAsync,ct).ConfigureAwait(false);
            if(before!=after||preview.Bytes.LongLength!=before.Size)
                throw new InvalidOperationException("The remote file changed while being read. Reopen it.");
            return (before,Convert.ToHexString(SHA256.HashData(preview.Bytes)));
        }finally{CryptographicOperations.ZeroMemory(preview.Bytes);}
    }

    public static async Task<RemoteEditorSaveState> SaveAsync(IRemoteAtomicEditConnection connection,string path,string expectedSha,byte[] content,
        Func<CancellationToken,Task> revalidate,CancellationToken ct)
    {
        if(path!=DeploymentPathMappings.RemoteDirectory(path)||path.Split('/',StringSplitOptions.RemoveEmptyEntries).Any(n=>!RemoteEditorPaths.IsAllowedName(n)))
            throw new InvalidOperationException("Invalid remote editor destination.");
        if(expectedSha.Length!=64||!expectedSha.All(Uri.IsHexDigit)||content.Length>BoundedFilePreview.Limit||content.Contains((byte)0))
            throw new ArgumentException("A verified bounded editor snapshot is required.");
        await revalidate(ct).ConfigureAwait(false);
        var before=await SnapshotAsync(connection,path,ct).ConfigureAwait(false);
        if(!string.Equals(before.Sha,expectedSha,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The host file has changed since it was opened. Reopen and compare; nothing was saved.");
        var wanted=Convert.ToHexString(SHA256.HashData(content));
        if(wanted==before.Sha)return RemoteEditorSaveState.Unchanged;
        var metadata=before.Metadata;
        if(metadata.UserId<0||metadata.GroupId<0||(metadata.Mode&128)==0||(metadata.Mode&~511)!=0||
            (RemoteEditorPaths.IsSensitive(path)&&metadata.Mode!=PrivateMode))
            throw new InvalidOperationException("Safe owner, group and permissions could not be preserved. Sensitive files require private mode 0600.");
        var parent=MappingFolderPaths.RemoteParent(path);
        var stage=MappingFolderPaths.RemoteChild(parent,RemoteEditorPaths.StagePrefix+Guid.NewGuid().ToString("N")+".tmp");
        bool created=false,renameStarted=false;
        try{
            await RemoteEditorPaths.VerifyFolderAsync(parent,connection.ListAsync,ct).ConfigureAwait(false);
            await connection.CreateEmptyExclusiveAsync(stage,ct).ConfigureAwait(false);created=true;
            await RemoteEditorPaths.RequireRegularEntryAsync(stage,connection.ListAsync,ct).ConfigureAwait(false);
            await connection.SetModeAsync(stage,PrivateMode,ct).ConfigureAwait(false);
            var staged=await connection.StatAsync(stage,ct).ConfigureAwait(false);
            if(!staged.RegularFile||staged.Size!=0||staged.Mode!=PrivateMode||staged.UserId!=metadata.UserId||staged.GroupId!=metadata.GroupId)
                throw new InvalidOperationException("A private staging file with identical ownership could not be established.");
            await RemoteEditorPaths.RequireRegularEntryAsync(stage,connection.ListAsync,ct).ConfigureAwait(false);
            await connection.WriteExistingAsync(stage,content,ct).ConfigureAwait(false);
            await RemoteEditorPaths.RequireRegularEntryAsync(stage,connection.ListAsync,ct).ConfigureAwait(false);
            var preview=await connection.ReadAsync(stage,ct).ConfigureAwait(false);
            if(preview.Kind!=RemoteFilePreviewKind.Content||preview.Bytes is null)
                throw new InvalidOperationException("The staged content could not be verified.");
            try{if(Convert.ToHexString(SHA256.HashData(preview.Bytes))!=wanted)throw new InvalidOperationException("The staged bytes did not match.");}
            finally{CryptographicOperations.ZeroMemory(preview.Bytes);}
            await RemoteEditorPaths.RequireRegularEntryAsync(stage,connection.ListAsync,ct).ConfigureAwait(false);
            await connection.SetModeAsync(stage,metadata.Mode,ct).ConfigureAwait(false);
            staged=await connection.StatAsync(stage,ct).ConfigureAwait(false);
            if(!staged.RegularFile||staged.Size!=content.Length||staged.Mode!=metadata.Mode||staged.UserId!=metadata.UserId||staged.GroupId!=metadata.GroupId)
                throw new InvalidOperationException("The staged ownership or permissions did not match.");
            await revalidate(ct).ConfigureAwait(false);
            var latest=await SnapshotAsync(connection,path,ct).ConfigureAwait(false);
            if(latest!=before)throw new InvalidOperationException("The host file changed during editing. Nothing was replaced.");
            ct.ThrowIfCancellationRequested();
            renameStarted=true;
            await connection.AtomicReplaceAsync(stage,path,ct).ConfigureAwait(false);created=false;
            var saved=await SnapshotAsync(connection,path,ct).ConfigureAwait(false);
            if(saved.Sha!=wanted||saved.Metadata.UserId!=metadata.UserId||saved.Metadata.GroupId!=metadata.GroupId||saved.Metadata.Mode!=metadata.Mode)
                throw new InvalidOperationException("Remote replacement could not be verified. Reopen the host file; do not retry blindly.");
            await revalidate(ct).ConfigureAwait(false);
            return RemoteEditorSaveState.Verified;
        }
        catch(Exception) when(renameStarted)
        {
            throw new InvalidOperationException("Atomic replacement or readback could not be confirmed. Reopen the remote file before any further edit; no non-atomic fallback was attempted.");
        }
        finally{
            if(created)
            {
                try{
                    await RemoteEditorPaths.VerifyFolderAsync(parent,connection.ListAsync,CancellationToken.None).ConfigureAwait(false);
                    await RemoteEditorPaths.RequireRegularEntryAsync(stage,connection.ListAsync,CancellationToken.None).ConfigureAwait(false);
                    var staged=await connection.StatAsync(stage,CancellationToken.None).ConfigureAwait(false);
                    if(!staged.RegularFile||staged.UserId!=metadata.UserId||staged.GroupId!=metadata.GroupId)
                        throw new InvalidOperationException("The private staging path changed.");
                    await connection.DeleteStageAsync(stage,CancellationToken.None).ConfigureAwait(false);
                }catch{throw new InvalidOperationException("Private staging cleanup could not be verified. Inspect the host before retrying; the app did not delete the destination.");}
            }
        }
    }
}
