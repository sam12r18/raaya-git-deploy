using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectServerDraft(string? Id, string DisplayName, string Host, int? Port, string Username,
    string RemoteRoot, string Mappings, ServerTransportKind Transport);

public interface IDirectFtpSecretStore
{
    Task<string?> ReadAsync(string reference, CancellationToken ct);
    Task SaveAsync(string reference, string password, CancellationToken ct);
    Task ClearAsync(string reference, CancellationToken ct);
}

/// <summary>Android-managed FTP metadata and password references; no remote mutation methods are exposed here.</summary>
public sealed class DirectServerProfiles(IServerProfileStore profiles, IDirectFtpSecretStore secrets, IRemoteTransport transport)
{
    public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken ct) => profiles.LoadAsync(ct);

    /// <summary>Connection editor: never change the legacy path snapshot, which is needed for project migration.</summary>
    public async Task<ServerProfile> SaveConnectionAsync(DirectServerDraft draft,string? password,bool allowPlaintext,CancellationToken ct)
    {
        var existing=draft.Id is null?null:(await profiles.LoadAsync(ct).ConfigureAwait(false)).SingleOrDefault(p=>p.Id==draft.Id)
            ?? throw new InvalidOperationException("The selected saved connection is missing.");
        var mappings=string.Join("\n",(existing?.PathMappings??[]).Select(m=>$"{m.LocalPrefix} => {m.RemoteDirectory}"));
        return await SaveInternalAsync(draft with{RemoteRoot=existing?.RemoteRoot??"/",Mappings=mappings},password,allowPlaintext,true,ct).ConfigureAwait(false);
    }

    public Task<ServerProfile> SaveAsync(DirectServerDraft draft,string? password,bool allowPlaintext,CancellationToken ct)
        =>SaveInternalAsync(draft,password,allowPlaintext,false,ct);

    private async Task<ServerProfile> SaveInternalAsync(DirectServerDraft draft, string? password, bool allowPlaintext,bool preserveLegacyPaths,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Transport is not (ServerTransportKind.Ftp or ServerTransportKind.Ftps))
            throw new ArgumentException("Only FTP and explicit FTPS are supported for Android.", nameof(draft));
        if (draft.Transport == ServerTransportKind.Ftp && !allowPlaintext)
            throw new ArgumentException("Plain FTP sends credentials and files without encryption. Confirm this choice.", nameof(allowPlaintext));

        var all = await profiles.LoadAsync(ct).ConfigureAwait(false);
        var existing = draft.Id is null ? null : all.FirstOrDefault(profile => profile.Id == draft.Id)
            ?? throw new ArgumentException("The selected saved profile is missing.", nameof(draft));
        var port = draft.Port ?? ServerProfilePolicy.DefaultPort(draft.Transport);
        var sameConnection = existing is not null && ServerProfilePolicy.HasSameConnection(
            existing, draft.Host, port, draft.Username, draft.Transport);
        var useNewPassword = !string.IsNullOrEmpty(password);
        if (useNewPassword && (string.IsNullOrWhiteSpace(password) || password!.Length > 8192 || password.Any(char.IsControl)))
            throw new ArgumentException("The server password is invalid.", nameof(password));
        if (!useNewPassword && (!sameConnection || string.IsNullOrEmpty(await secrets.ReadAsync(existing!.KeyReference, ct).ConfigureAwait(false))))
            throw new ArgumentException("A fresh password is required for this server/account.", nameof(password));

        var reference = useNewPassword ? "android-ftp:" + Guid.NewGuid().ToString("N") : existing!.KeyReference;
        var root = DeploymentPathMappings.RemoteDirectory(draft.RemoteRoot);
        var mappings = DeploymentPathMappings.Parse(draft.Mappings ?? "", root);
        var profile = ServerProfilePolicy.Create(existing?.Id ?? Guid.NewGuid().ToString("N"), draft.DisplayName,
            draft.Host, port, draft.Username, root, reference, draft.Transport, mappings,
            sameConnection ? existing?.FtpsCertificateSha256 : null, sameConnection && existing!.FtpsCertificateAutoPinned);
        if(preserveLegacyPaths&&existing is not null)
            profile=profile with{RemoteRoot=existing.RemoteRoot,PathMappings=existing.PathMappings};

        if (useNewPassword) await secrets.SaveAsync(reference, password!, ct).ConfigureAwait(false);
        try { await profiles.UpsertAsync(profile, ct).ConfigureAwait(false); }
        catch {
            if (useNewPassword) await secrets.ClearAsync(reference, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (existing is not null && existing.KeyReference != reference)
            await secrets.ClearAsync(existing.KeyReference, CancellationToken.None).ConfigureAwait(false);

        return profile;
    }

    public async Task<int> TestAsync(string profileId, CancellationToken ct)
    {
        var profile = (await profiles.LoadAsync(ct).ConfigureAwait(false)).FirstOrDefault(candidate => candidate.Id == profileId)
            ?? throw new ArgumentException("Select a saved server profile.", nameof(profileId));
        // A host-only test checks the account root, not an old project's legacy path.
        // The derived probe still uses the saved connection and its exact FTPS trust policy.
        var probe=profile with{RemoteRoot="/",PathMappings=null,UsesProjectDestination=true};
        var entries = await transport.ListAsync(probe, "/", ct).ConfigureAwait(false);
        return entries.Count;
    }
}
