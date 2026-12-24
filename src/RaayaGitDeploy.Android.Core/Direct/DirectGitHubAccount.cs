using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RaayaGitDeploy.Android.Core.Security;

namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>Verified GitHub identity; no secret is kept in project or account metadata.</summary>
public sealed record DirectGitHubAccount(long Id, string Login)
{
    public DirectGitHubAccount Validate()
    {
        if(Id<=0 || !Regex.IsMatch(Login??"", @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}\z"))
            throw new InvalidOperationException("GitHub account identity is invalid.");
        return this;
    }
}

public static class DirectGitHubRepositoryIdentity
{
    public static string Normalize(string input)
    {
        var value=(input??"").Trim();
        if(value.StartsWith("https://",StringComparison.OrdinalIgnoreCase))
        {
            // Accept only literal HTTPS github.com owner/repo paths; no credentials, query, redirects,
            // encoded or normalized traversal, fragment, custom port, or other host.
            const string prefix="https://github.com/";
            if(!value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a GitHub owner/repository identifier.","repository");
            value=value[prefix.Length..];
        }
        value=value.TrimEnd('/');
        if(value.EndsWith(".git",StringComparison.OrdinalIgnoreCase))value=value[..^4];
        if(!Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z")||
            value.Split('/')[1] is "." or "..")
            throw new ArgumentException("Expected a GitHub owner/repository identifier.","repository");
        return value;
    }
}

[JsonSerializable(typeof(DirectGitHubAccount))]
internal partial class DirectGitHubAccountJsonContext:JsonSerializerContext {}

/// <summary>Single active identity pointer; protected token storage is keyed by numeric GitHub ID.</summary>
public sealed class DirectGitHubAccountStore(string path)
{
    public async Task<DirectGitHubAccount?> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!File.Exists(path))return null;
        await using var stream=File.OpenRead(path);
        var account=await JsonSerializer.DeserializeAsync(stream,DirectGitHubAccountJsonContext.Default.DirectGitHubAccount,ct).ConfigureAwait(false);
        return (account??throw new InvalidDataException("Invalid GitHub account file.")).Validate();
    }

    public async Task SaveAsync(DirectGitHubAccount account,CancellationToken ct)
    {
        account.Validate();
        var directory=Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
        try{
            await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await JsonSerializer.SerializeAsync(stream,account,DirectGitHubAccountJsonContext.Default.DirectGitHubAccount,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();File.Move(temp,path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    public void Clear(){if(File.Exists(path))File.Delete(path);}
}

/// <summary>Verify a proposed token in memory before replacing a stored account credential.</summary>
public sealed class DirectGitHubAccountManager(HttpClient http,DirectGitHubAccountStore store,Func<long,IAccessTokenStore> tokens)
{
    private readonly SemaphoreSlim _gate=new(1,1);
    public Task<DirectGitHubAccount?> LoadAsync(CancellationToken ct)=>store.LoadAsync(ct);
    public async Task<bool> HasTokenAsync(DirectGitHubAccount account,CancellationToken ct)=>await tokens(account.Validate().Id).GetAccessTokenAsync(ct).ConfigureAwait(false) is not null;
    public DirectGitHubClient Client(DirectGitHubAccount account)=>new(http,tokens(account.Validate().Id));

    public async Task<DirectGitHubAccount> ConnectAsync(string token,CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            // Candidate token cannot clear/overwrite the existing secure store on HTTP 401.
            var candidate=new CandidateToken(token.Trim());
            var account=await new DirectGitHubClient(http,candidate).GetAuthenticatedUserAsync(ct).ConfigureAwait(false);
            var prior=await store.LoadAsync(ct).ConfigureAwait(false);
            if(prior is not null && prior.Id!=account.Id)
                throw new InvalidOperationException("ابتدا اتصال حساب قبلی را قطع کنید؛ حساب دیگری جایگزین نشده است.");
            var secure=tokens(account.Id);
            await secure.SaveAccessTokenAsync(token.Trim(),ct).ConfigureAwait(false);
            try{await store.SaveAsync(account,ct).ConfigureAwait(false);}
            catch{
                if(prior is null)await secure.ClearAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            return account;
        }finally{_gate.Release();}
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            var prior=await store.LoadAsync(ct).ConfigureAwait(false);
            if(prior is not null)await tokens(prior.Id).ClearAsync(ct).ConfigureAwait(false);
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
