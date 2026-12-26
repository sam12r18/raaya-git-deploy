using Renci.SshNet;
using Renci.SshNet.Common;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

public sealed class SshNetSftpClientAdapter : ISftpClientAdapter
{
    private readonly SftpClient _client;

    private readonly ServerProfile _profile;
    private readonly PrivateKeyFile? _key;

    public SshNetSftpClientAdapter(ServerProfile profile,string? password=null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _profile=profile;
        if(profile.Transport!=ServerTransportKind.Sftp)throw new InvalidOperationException("SFTP profile required.");
        ServerProfilePolicy.ValidateAuthentication(profile.Transport,profile.AuthenticationMode,profile.KeyReference,profile.SshHostKeySha256);
        AuthenticationMethod authentication;
        if(profile.AuthenticationMode==ServerAuthenticationMode.SshPassword)
        {
            if(string.IsNullOrEmpty(password))throw new InvalidOperationException("Protected SSH password unavailable.");
            authentication=new PasswordAuthenticationMethod(profile.Username,password);
        }
        else
        {
            if(string.IsNullOrWhiteSpace(profile.KeyReference))throw new InvalidOperationException("An SSH private-key path is required.");
            if(!File.Exists(profile.KeyReference))throw new FileNotFoundException("The configured SSH private key was not found.",profile.KeyReference);
            _key=new PrivateKeyFile(profile.KeyReference);
            authentication=new PrivateKeyAuthenticationMethod(profile.Username,_key);
        }
        var connection=new ConnectionInfo(profile.Host,profile.Port,profile.Username,authentication);
        _client=new SftpClient(connection);
    }

    public async Task ConnectAsync(Func<string, bool> verifyHostKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verifyHostKey);
        var accepted = false;
        _client.HostKeyReceived += (_, args) =>
        {
            var fingerprint = Convert.ToHexString(args.FingerPrint);
            // The password must never be sent to a first-use/unverified host key.
            // Short-circuit before the legacy known-hosts verifier can record an untrusted key.
            accepted = (_profile.AuthenticationMode!=ServerAuthenticationMode.SshPassword||
                ServerProfilePolicy.SshPasswordHostKeyMatches(_profile,args.FingerPrintSHA256)) && verifyHostKey(fingerprint);
            args.CanTrust = accepted;
        };

        await Task.Run(_client.Connect, cancellationToken).ConfigureAwait(false);
        if (!accepted)
            throw new InvalidOperationException("The SSH host key was not accepted.");
    }

    public async Task<IReadOnlyList<string>> ListAsync(string remotePath, CancellationToken cancellationToken)
    {
        var entries = await Task.Run(
            () => _client.ListDirectory(remotePath).Select(item => item.FullName).ToArray(),
            cancellationToken).ConfigureAwait(false);
        return entries;
    }

    public async Task<IReadOnlyList<string>> ListDirectoriesAsync(string remotePath,CancellationToken cancellationToken) =>
        await Task.Run(()=>_client.ListDirectory(remotePath)
            .Where(item=>item.IsDirectory&&!item.IsSymbolicLink&&MappingFolderPaths.IsSafeChild(item.Name))
            .Select(item=>item.Name).ToArray(),cancellationToken).ConfigureAwait(false);

    public async Task UploadAsync(string localPath, string remotePath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(localPath);
        await Task.Run(() => _client.UploadFile(stream, remotePath, true), cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteAsync(string remotePath, CancellationToken cancellationToken) =>
        Task.Run(() => _client.DeleteFile(remotePath), cancellationToken);

    public async Task<IReadOnlyList<RemoteEditorEntry>> ListEditorEntriesAsync(string path,CancellationToken ct)
    {
        var connection=new SftpProjectFileEditorConnection(_client);
        return await RemoteEditorPaths.VerifyFolderAsync(path,connection.ListAsync,ct).ConfigureAwait(false);
    }
    public Task<RemoteFilePreview> ReadEditorFileAsync(string path,CancellationToken ct)=>
        new SftpProjectFileEditorConnection(_client).ReadAsync(path,ct);
    public Task<RemoteEditorSaveState> SaveEditorFileAsync(string path,string expectedSha,byte[] bytes,Func<CancellationToken,Task> revalidate,CancellationToken ct)=>
        RemoteAtomicEditor.SaveAsync(new SftpProjectFileEditorConnection(_client),path,expectedSha,bytes,revalidate,ct);

    public async Task<RemoteFilePreview> ReadFilePreviewAsync(string path,CancellationToken ct)
    {
        try
        {
            var parent=path[..Math.Max(1,path.LastIndexOf('/'))];
            var name=path[(path.LastIndexOf('/')+1)..];
            var entries=await Task.Run(()=>_client.ListDirectory(parent).Where(item=>item.Name==name).Take(2).ToArray(),ct).ConfigureAwait(false);
            if(entries.Length==0)return new(RemoteFilePreviewKind.Missing);
            if(entries.Length!=1||!entries[0].IsRegularFile||entries[0].IsSymbolicLink)return new(RemoteFilePreviewKind.Unsupported);
            var attrs=await _client.GetAttributesAsync(path,ct).ConfigureAwait(false);
            if(!attrs.IsRegularFile||attrs.IsSymbolicLink)return new(RemoteFilePreviewKind.Unsupported);
            if(attrs.Size>BoundedFilePreview.Limit)return new(RemoteFilePreviewKind.TooLarge);
            await using var stream=await _client.OpenAsync(path,FileMode.Open,FileAccess.Read,ct).ConfigureAwait(false);
            return await BoundedFilePreview.ReadAsync(stream,ct).ConfigureAwait(false);
        }
        catch(SftpPathNotFoundException){return new(RemoteFilePreviewKind.Missing);}
        catch(SftpPermissionDeniedException){return new(RemoteFilePreviewKind.AccessDenied);}
    }

    public async Task<RemoteBlobRead> ReadBlobAsync(string path,long expectedSize,CancellationToken ct)
    {
        if(expectedSize<0||expectedSize>BoundedRemoteBlob.MaxBytes)return new(RemoteBlobReadKind.Unknown,null);
        try
        {
            var attrs=await _client.GetAttributesAsync(path,ct).ConfigureAwait(false);
            if(!attrs.IsRegularFile||attrs.IsSymbolicLink)return new(RemoteBlobReadKind.Unknown,null);
            if(attrs.Size!=expectedSize)return new(RemoteBlobReadKind.DifferentSize,null);
            await using var stream=await _client.OpenAsync(path,FileMode.Open,FileAccess.Read,ct).ConfigureAwait(false);
            return await BoundedRemoteBlob.ReadAsync(stream,expectedSize,ct).ConfigureAwait(false);
        }
        catch(SftpPathNotFoundException){return new(RemoteBlobReadKind.Missing,null);}
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        _key?.Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed class TofuHostKeyVerifier : IHostKeyVerifier
{
    private readonly string _storePath;
    private readonly object _gate = new();

    public TofuHostKeyVerifier(string storePath)
    {
        _storePath = string.IsNullOrWhiteSpace(storePath)
            ? throw new ArgumentException("A host-key store path is required.", nameof(storePath))
            : storePath;
    }

    public bool Verify(ServerProfile profile, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(fingerprint)) return false;

        lock (_gate)
        {
            var entries = Load();
            var key = $"{profile.Host.Trim().ToLowerInvariant()}:{profile.Port}";
            if (entries.TryGetValue(key, out var pinned))
                return string.Equals(pinned, fingerprint, StringComparison.OrdinalIgnoreCase);

            entries[key] = fingerprint;
            var directory = Path.GetDirectoryName(_storePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllLines(_storePath, entries.OrderBy(item => item.Key).Select(item => $"{item.Key} {item.Value}"));
            return true;
        }
    }

    public bool HasPreviouslyVerifiedKey(ServerProfile profile)
    {
        lock(_gate)return Load().ContainsKey($"{profile.Host.Trim().ToLowerInvariant()}:{profile.Port}");
    }

    public bool VerifyPreviouslyKnown(ServerProfile profile,string fingerprint)
    {
        lock(_gate)
            return Load().TryGetValue($"{profile.Host.Trim().ToLowerInvariant()}:{profile.Port}",out var existing)&&
                string.Equals(existing,fingerprint,StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Read-only comparison against an already recorded legacy MD5 host key. Never enrolls a discovered key.</summary>
    public bool IsCompatibleWithKnownKey(string host,int port,string fingerprint)
    {
        if(fingerprint.Length!=32||fingerprint.Any(c=>!Uri.IsHexDigit(c)))return false;
        lock(_gate)
        {
            var entries=Load();
            var key=$"{host.Trim().ToLowerInvariant()}:{port}";
            return !entries.TryGetValue(key,out var pinned)||string.Equals(pinned,fingerprint,StringComparison.OrdinalIgnoreCase);
        }
    }

    private Dictionary<string, string> Load()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_storePath)) return result;

        foreach (var line in File.ReadLines(_storePath))
        {
            var split = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (split.Length == 2) result[split[0]] = split[1];
        }
        return result;
    }
}
