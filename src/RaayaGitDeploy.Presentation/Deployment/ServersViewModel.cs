using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Deployment;

public sealed class ServersViewModel
{
    private readonly IServerProfileStore _store;
    private readonly IRemoteTransport _transport;
    private bool _hasLoaded;
    private Func<IReadOnlyList<ServerProfile>, ServerProfile?>? _projectDestination;
    private ServerProfile? _selectedConnection;

    public ServersViewModel(IServerProfileStore store, IRemoteTransport transport)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    // Profiles are effective deployable targets in desktop project scope.
    // Connections are the raw persisted records used by the connection editor.
    public IReadOnlyList<ServerProfile> Profiles { get; private set; } = [];
    public IReadOnlyList<ServerProfile> Connections { get; private set; } = [];
    public ServerProfile? SelectedProfile { get; set; }
    public ServerProfile? SelectedConnection
    {
        get => _projectDestination is null ? SelectedProfile : _selectedConnection;
        set { if (_projectDestination is null) SelectedProfile = value; else _selectedConnection = value; }
    }

    public void ConfigureProjectDestination(Func<IReadOnlyList<ServerProfile>, ServerProfile?> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _projectDestination = resolver;
        RebuildProjectDestination();
    }

    private static bool SameProfile(ServerProfile left,ServerProfile right) =>
        System.Text.Json.JsonSerializer.Serialize(left)==System.Text.Json.JsonSerializer.Serialize(right);

    private void RebuildProjectDestination()
    {
        if (_projectDestination is null) return;
        var effective = _projectDestination(Connections);
        var previous = SelectedProfile;
        if(effective is not null && previous is not null && SameProfile(effective,previous)) effective=previous;
        Profiles=effective is null?[]:[effective];
        SelectedProfile=effective;
        if (_selectedConnection is not null)
            _selectedConnection=Connections.FirstOrDefault(x=>x.Id==_selectedConnection.Id);
    }
    public bool IsBusy { get; private set; }
    public string? StatusMessage { get; private set; }
    public bool HasError { get; private set; }
    internal ServersViewModel ForReview(ServerProfile profile)
    {
        var resolver=_projectDestination;
        return new(_store, _transport)
        {
            Profiles = Profiles,
            Connections = Connections,
            SelectedProfile = profile,
            _projectDestination = resolver is null ? null : connections =>
            {
                var current=resolver(connections);
                return current is not null && current.Id==profile.Id &&
                    ServerTargetIdentity.Fingerprint(current)==ServerTargetIdentity.Fingerprint(profile)
                    ? current : null;
            }
        };
    }

    public bool CanTestConnection => !IsBusy && SelectedConnection is not null;

    public Task LoadAsync(CancellationToken cancellationToken) =>
        RunAsync("Loading server profiles...", async () =>
        {
            var previous = SelectedProfile;
            var previousConnection = SelectedConnection;
            var loaded = await _store.LoadAsync(cancellationToken);
            Connections=loaded.Select(profile=>previousConnection is not null&&profile.Id==previousConnection.Id&&SameProfile(profile,previousConnection)?previousConnection:profile).ToArray();
            if(_projectDestination is not null)
            {
                _selectedConnection=previousConnection is null ? null : Connections.FirstOrDefault(p=>p.Id==previousConnection.Id);
                RebuildProjectDestination();
                _hasLoaded=true;
                StatusMessage=$"Loaded {Connections.Count} connection(s).";
                return;
            }
            // Preserve object identity for unchanged reviewed profiles. A deleted target must
            // never silently turn into the first (possibly unrelated) server.
            Profiles = loaded.Select(profile => previous is not null && profile.Id == previous.Id &&
                System.Text.Json.JsonSerializer.Serialize(profile) == System.Text.Json.JsonSerializer.Serialize(previous)
                    ? previous : profile).ToArray();
            SelectedProfile = previous is null ? (_hasLoaded ? null : Profiles.FirstOrDefault()) :
                Profiles.FirstOrDefault(profile => profile.Id == previous.Id);
            _hasLoaded = true;
            StatusMessage = Profiles.Count == 0
                ? "No server profiles yet. Add a profile before creating a deployment queue."
                : $"Loaded {Profiles.Count} server profile(s).";
        });

    /// <summary>
    /// Creates and persists a profile through the transport-aware profile policy. UI surfaces
    /// should use this entry point rather than constructing SFTP-shaped profiles directly.
    /// </summary>
    public Task SaveDraftAsync(
        string? id,
        string displayName,
        string host,
        int? port,
        string username,
        string remoteRoot,
        string credentialReference,
        ServerTransportKind transport,
        CancellationToken cancellationToken)
    {
        var profile = ServerProfilePolicy.Create(
            string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
            displayName,
            host,
            port,
            username,
            remoteRoot,
            credentialReference,
            transport);

        return SaveAsync(profile, cancellationToken);
    }

    public Task SaveAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if(profile.UsesProjectDestination) throw new InvalidOperationException("Save project paths in Project settings, not the connection store.");
        return RunAsync("Saving server profile...", async () =>
        {
            await _store.UpsertAsync(profile, cancellationToken);
            _hasLoaded = true;
            Connections = await _store.LoadAsync(cancellationToken);
            if(_projectDestination is not null)
            {
                _selectedConnection=Connections.FirstOrDefault(item=>item.Id==profile.Id);
                RebuildProjectDestination();
            }
            else { Profiles=Connections; SelectedProfile=Profiles.FirstOrDefault(item=>item.Id==profile.Id); }
            StatusMessage = $"Saved server profile '{profile.DisplayName}'.";
        });
    }

    public Task DeleteSelectedAsync(CancellationToken cancellationToken)
    {
        var selected = SelectedConnection
            ?? throw new InvalidOperationException("Select a server profile before deleting it.");

        return RunAsync("Deleting server profile...", async () =>
        {
            await _store.DeleteAsync(selected.Id, cancellationToken);
            _hasLoaded = true;
            Connections = await _store.LoadAsync(cancellationToken);
            if(_projectDestination is not null) { _selectedConnection=null; RebuildProjectDestination(); }
            else { Profiles=Connections; SelectedProfile=null; }
            StatusMessage = Connections.Count == 0
                ? "No server profiles yet."
                : $"Deleted '{selected.DisplayName}'.";
        });
    }

    public Task TestSelectedConnectionAsync(CancellationToken cancellationToken)
    {
        var selected = SelectedConnection
            ?? throw new InvalidOperationException("Select a server profile before testing the connection.");

        return TestDraftConnectionAsync(selected, cancellationToken);
    }

    /// <summary>Test an explicit draft without saving it or changing deployment selection.</summary>
    public Task TestDraftConnectionAsync(ServerProfile selected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var protocol = selected.Transport switch
        {
            ServerTransportKind.Sftp => "SFTP/SSH",
            ServerTransportKind.Ftp => "FTP",
            ServerTransportKind.Ftps => "FTPS",
            _ => selected.Transport.ToString()
        };

        return RunAsync(
            $"Testing {protocol} connection to {selected.DisplayName}...",
            async () =>
            {
                await _transport.TestConnectionAsync(selected, cancellationToken);
                StatusMessage = $"{protocol} connection to '{selected.DisplayName}' succeeded.";
            },
            ex => BuildConnectionError(selected, protocol, ex));
    }

    private static string BuildConnectionError(ServerProfile profile, string protocol, Exception exception)
    {
        var endpoint = $"{profile.Host}:{profile.Port}";
        var guidance = profile.Transport switch
        {
            ServerTransportKind.Sftp => "Check the SSH host, port, username, key/credential reference, and host-key trust configuration.",
            ServerTransportKind.Ftp => "Check the cPanel FTP host, port, username, credential reference, and whether plain FTP is enabled by the hosting provider.",
            ServerTransportKind.Ftps => "Check the cPanel FTPS host, port, credential reference, TLS mode, and server certificate validity.",
            _ => "Check the server profile and transport configuration."
        };

        return $"{protocol} connection to {endpoint} failed: {exception.Message} {guidance}";
    }

    private async Task RunAsync(
        string pendingMessage,
        Func<Task> operation,
        Func<Exception, string>? errorMessageFactory = null)
    {
        if (IsBusy)
            throw new InvalidOperationException("Wait for the current server operation to finish.");

        IsBusy = true;
        HasError = false;
        StatusMessage = pendingMessage;
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Server operation cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            HasError = true;
            StatusMessage = errorMessageFactory?.Invoke(ex) ?? ex.Message;
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
