using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>Local connection identity plus verified GitHub user. Multiple scoped PATs may share one user.</summary>
public sealed record DirectGitHubAccount(long Id, string Login, long? GitHubUserId=null, string? Label=null)
{
    [JsonIgnore] public long ActualUserId=>GitHubUserId??Id;
    [JsonIgnore] public string DisplayName=>string.IsNullOrWhiteSpace(Label)?Login:Label;
    public DirectGitHubAccount Validate()
    {
        if(Id<=0 || ActualUserId<=0 || (Label is not null&&(string.IsNullOrWhiteSpace(Label)||Label.Length>80||Label.Any(char.IsControl))) || !Regex.IsMatch(Login??"", @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}\z"))
            throw new InvalidOperationException("GitHub account identity is invalid.");
        return this;
    }
}

public static class DirectGitHubRepositoryIdentity
{
    public static string Normalize(string input)
    {
        var value=(input??"").Trim();
        // Treat these as repository identifiers only; API requests always use the client's fixed HTTPS origin.
        // Never follow an arbitrary pasted URL or accept credentials, custom ports, query, fragments or traversal.
        string[] prefixes=["https://github.com/","http://github.com/","github.com/","git@github.com:"];
        foreach(var prefix in prefixes)
            if(value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){value=value[prefix.Length..];break;}
        value=value.TrimEnd('/');
        if(value.EndsWith(".git",StringComparison.OrdinalIgnoreCase))value=value[..^4];
        if(!Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z")||
            value.Split('/')[1] is "." or "..")
            throw new ArgumentException("Expected a GitHub owner/repository identifier.","repository");
        return value;
    }
}

[JsonSerializable(typeof(DirectGitHubAccount))]
[JsonSerializable(typeof(DirectGitHubAccount[]))]
internal partial class DirectGitHubAccountJsonContext:JsonSerializerContext {}

/// <summary>Atomic non-secret connection catalog. Accepts the original single-object file without migration writes.</summary>
public sealed class DirectGitHubAccountStore(string path)
{
    public async Task<IReadOnlyList<DirectGitHubAccount>> LoadAllAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!File.Exists(path))return [];
        await using var stream=File.OpenRead(path);
        using var json=await JsonDocument.ParseAsync(stream,cancellationToken:ct).ConfigureAwait(false);
        var root=json.RootElement;
        DirectGitHubAccount[] accounts=root.ValueKind switch{
            JsonValueKind.Object=>[root.Deserialize(DirectGitHubAccountJsonContext.Default.DirectGitHubAccount)??throw new InvalidDataException("Invalid GitHub account file.")],
            JsonValueKind.Array=>root.Deserialize(DirectGitHubAccountJsonContext.Default.DirectGitHubAccountArray)??throw new InvalidDataException("Invalid GitHub connections file."),
            _=>throw new InvalidDataException("Invalid GitHub connections file.")
        };
        Validate(accounts);
        return accounts;
    }
    public async Task<DirectGitHubAccount?> LoadAsync(CancellationToken ct)=>(await LoadAllAsync(ct).ConfigureAwait(false)).FirstOrDefault();

    private static void Validate(IReadOnlyList<DirectGitHubAccount> accounts)
    {
        if(accounts.Count>50||accounts.Any(a=>a is null)||accounts.Select(a=>a.Id).Distinct().Count()!=accounts.Count)
            throw new InvalidDataException("Invalid GitHub connections.");
        foreach(var account in accounts)account.Validate();
    }

    public async Task SaveAllAsync(IReadOnlyList<DirectGitHubAccount> accounts,CancellationToken ct)
    {
        Validate(accounts);
        var directory=Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
        try{
            await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await JsonSerializer.SerializeAsync(stream,accounts.ToArray(),DirectGitHubAccountJsonContext.Default.DirectGitHubAccountArray,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();File.Move(temp,path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    public Task SaveAsync(DirectGitHubAccount account,CancellationToken ct)=>SaveAllAsync([account],ct);
    public void Clear(){if(File.Exists(path))File.Delete(path);}
}

/// <summary>Tokens are isolated by local connection ID; authentication verifies the GitHub identity before storing.</summary>
public sealed class DirectGitHubAccountManager(HttpClient http,DirectGitHubAccountStore store,Func<long,IAccessTokenStore> tokens)
{
    private readonly SemaphoreSlim _gate=new(1,1);
    public Task<IReadOnlyList<DirectGitHubAccount>> LoadAllAsync(CancellationToken ct)=>store.LoadAllAsync(ct);
    public Task<DirectGitHubAccount?> LoadAsync(CancellationToken ct)=>store.LoadAsync(ct);
    public async Task<bool> HasTokenAsync(DirectGitHubAccount account,CancellationToken ct)=>await tokens(account.Validate().Id).GetAccessTokenAsync(ct).ConfigureAwait(false) is not null;
    public DirectGitHubClient Client(DirectGitHubAccount account)=>new(http,tokens(account.Validate().Id));

    public Task<DirectGitHubAccount> AddAsync(string label,string token,CancellationToken ct)=>ConnectInternalAsync(null,label,token,false,ct);
    public Task<DirectGitHubAccount> ReplaceAsync(long connectionId,string label,string token,CancellationToken ct)=>ConnectInternalAsync(connectionId,label,token,false,ct);
    // Compatibility entrypoint for the original one-account client; the new UI uses explicit Add/Replace.
    public Task<DirectGitHubAccount> ConnectAsync(string token,CancellationToken ct)=>ConnectInternalAsync(null,null,token,true,ct);

    private async Task<DirectGitHubAccount> ConnectInternalAsync(long? connectionId,string? label,string token,bool legacy,CancellationToken ct)
    {
        token=token.Trim();label=label?.Trim();
        if(!ValidatedAccessTokenStore.IsValid(token))throw new ArgumentException("توکن GitHub معتبر نیست.");
        if(!legacy&&(string.IsNullOrWhiteSpace(label)||label.Length>80||label.Any(char.IsControl)))
            throw new ArgumentException("عنوان اتصال را وارد کنید (حداکثر ۸۰ نویسه).");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            var entries=(await store.LoadAllAsync(ct).ConfigureAwait(false)).ToList();
            var prior=legacy?entries.FirstOrDefault():connectionId is long id?entries.FirstOrDefault(a=>a.Id==id):null;
            if(connectionId.HasValue&&prior is null)throw new InvalidOperationException("اتصال انتخاب‌شده وجود ندارد.");
            if(legacy&&entries.Count>1)throw new InvalidOperationException("اتصال موردنظر را مشخص کنید.");
            if(prior is null&&entries.Count>=50)throw new InvalidOperationException("حداکثر ۵۰ اتصال قابل ذخیره است.");
            if(!legacy&&entries.Any(a=>a.Id!=prior?.Id&&string.Equals(a.DisplayName,label,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("برای هر اتصال عنوان متفاوتی انتخاب کنید.");
            // Candidate token cannot clear/overwrite an existing credential on HTTP 401.
            var identity=await new DirectGitHubClient(http,new CandidateToken(token)).GetAuthenticatedUserAsync(ct).ConfigureAwait(false);
            if(prior is not null&&prior.ActualUserId!=identity.ActualUserId)
                throw new InvalidOperationException("این توکن متعلق به کاربر GitHub دیگری است؛ اتصال جدید ایجاد کنید.");
            long nextId;
            if(prior is not null)nextId=prior.Id;
            else if(legacy)nextId=identity.Id;
            else {do{nextId=BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8))&0x000F_FFFF_FFFF_FFFFL;}
                while(nextId==0||nextId==identity.Id||entries.Any(a=>a.Id==nextId));}
            var account=legacy&&prior?.GitHubUserId is null?new DirectGitHubAccount(nextId,identity.Login):
                new DirectGitHubAccount(nextId,identity.Login,identity.ActualUserId,label);
            account.Validate();
            var secure=tokens(account.Id);var previousToken=await secure.GetAccessTokenAsync(ct).ConfigureAwait(false);
            await secure.SaveAccessTokenAsync(token,ct).ConfigureAwait(false);
            try{
                if(prior is null)entries.Add(account);
                else entries[entries.FindIndex(a=>a.Id==prior.Id)]=account;
                await store.SaveAllAsync(entries,ct).ConfigureAwait(false);
            }catch{
                if(previousToken is null)await secure.ClearAsync(CancellationToken.None).ConfigureAwait(false);
                else await secure.SaveAccessTokenAsync(previousToken,CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            return account;
        }finally{_gate.Release();}
    }

    // Keep connection metadata so existing projects can reconnect to the same ID.
    public async Task DisconnectConnectionAsync(long connectionId,CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            if((await store.LoadAllAsync(ct).ConfigureAwait(false)).Any(a=>a.Id==connectionId))
                await tokens(connectionId).ClearAsync(ct).ConfigureAwait(false);
        }finally{_gate.Release();}
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            var entries=await store.LoadAllAsync(ct).ConfigureAwait(false);
            if(entries.Count>1)throw new InvalidOperationException("اتصال موردنظر را مشخص کنید.");
            if(entries.FirstOrDefault() is DirectGitHubAccount prior)await tokens(prior.Id).ClearAsync(ct).ConfigureAwait(false);
            store.Clear();
        }finally{_gate.Release();}
    }

    private sealed class CandidateToken(string token):IAccessTokenStore
    {
        private string? _token=token;
        public Task<string?> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult(_token);
        public Task SaveAccessTokenAsync(string value,CancellationToken ct)=>throw new NotSupportedException();
        public Task ClearAsync(CancellationToken ct){_token=null;return Task.CompletedTask;}
    }
}
