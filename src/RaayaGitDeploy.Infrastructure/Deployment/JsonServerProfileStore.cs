using System.Text.Json;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Infrastructure.Deployment;

public sealed class JsonServerProfileStore : IServerProfileStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonServerProfileStore(string storagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storagePath);
        StoragePath = Path.GetFullPath(storagePath);
    }

    public string StoragePath { get; }

    public async Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await LoadCoreAsync(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task UpsertAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Validate(profile);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var profiles = (await LoadCoreAsync(cancellationToken).ConfigureAwait(false)).ToList();
            // Enforce the same host/port trust boundary even if a stale editor
            // raced with another saved connection. Never replace a recorded SSH key silently.
            if(profile.Transport==ServerTransportKind.Sftp&&profile.SshHostKeySha256 is not null)
            {
                var endpoint=SshProbeEndpoint.Create(profile.Host,profile.Port,profile.Username);
                _=SshFirstUseTrust.KnownPin(endpoint,profiles,profile.SshHostKeySha256);
            }
            var index = profiles.FindIndex(candidate => string.Equals(candidate.Id, profile.Id, StringComparison.Ordinal));
            if (index >= 0) profiles[index] = profile; else profiles.Add(profile);
            await SaveCoreAsync(profiles, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var profiles = (await LoadCoreAsync(cancellationToken).ConfigureAwait(false))
                .Where(profile => !string.Equals(profile.Id, id, StringComparison.Ordinal)).ToList();
            await SaveCoreAsync(profiles, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<ServerProfile>> LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(StoragePath)) return Array.Empty<ServerProfile>();
        await using var stream = File.OpenRead(StoragePath);
        var profiles = await JsonSerializer.DeserializeAsync<List<ServerProfile>>(stream, SerializerOptions, cancellationToken).ConfigureAwait(false);
        if (profiles is null) return Array.Empty<ServerProfile>();
        foreach (var profile in profiles) Validate(profile);
        return profiles;
    }

    private async Task SaveCoreAsync(IReadOnlyCollection<ServerProfile> profiles, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(StoragePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = StoragePath + ".tmp";
        await using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            await JsonSerializer.SerializeAsync(stream, profiles, SerializerOptions, cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, StoragePath, overwrite: true);
    }

    private static void Validate(ServerProfile profile)
    {
        if(profile.UsesProjectDestination) throw new InvalidDataException("A derived project destination cannot be saved as a connection.");
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.DisplayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Host);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Username);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.RemoteRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.KeyReference);
        if (profile.Port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(profile), "Server port must be between 1 and 65535.");

        _ = DeploymentPathMappings.Normalize(profile.PathMappings, profile.RemoteRoot);
        if (ServerProfilePolicy.NormalizeFtpsCertificateSha256(profile.FtpsCertificateSha256) is not null && profile.Transport != ServerTransportKind.Ftps)
            throw new InvalidDataException("A verified TLS certificate fingerprint is only valid for explicit FTPS.");
        if (profile.FtpsCertificateAutoPinned && ServerProfilePolicy.NormalizeFtpsCertificateSha256(profile.FtpsCertificateSha256) is null)
            throw new InvalidDataException("An automatic FTPS trust decision requires a certificate fingerprint.");
        try { ServerProfilePolicy.ValidateAuthentication(profile.Transport,profile.AuthenticationMode,profile.KeyReference,profile.SshHostKeySha256); }
        catch(ArgumentException ex) { throw new InvalidDataException("Invalid server authentication metadata.",ex); }
    }
}
