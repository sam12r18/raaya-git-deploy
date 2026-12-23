using global::Android.App;
using global::Android.Content;
using global::Android.OS;
using global::Android.Views;
using global::Android.Widget;
using RaayaGitDeploy.Android.Core.Api;
using RaayaGitDeploy.Android.Core.Deployment;
using RaayaGitDeploy.Android.Core.Security;
using RaayaGitDeploy.Android.Core.Shell;
using RaayaGitDeploy.Android.Security;
using RaayaGitDeploy.Core.Companion;

namespace RaayaGitDeploy.Android;

[Activity(Label = "Raaya Git Deploy Companion", MainLauncher = false, Exported = false)]
public sealed class MainActivity : Activity
{
    private readonly CancellationTokenSource _lifetime = new();
    private CompanionSessionLifecycle _session = null!;
    private IAccessTokenStore _tokenStore = null!;
    private HttpClient? _http;
    private CompanionDeploymentWorkflow? _workflow;
    private TextView _status = null!;
    private LinearLayout _repositoryRows = null!;
    private LinearLayout _profileRows = null!;
    private TextView _history = null!;
    private EditText _agentEndpoint = null!;
    private EditText _accessToken = null!;
    private Button _signIn = null!;
    private Button _signOut = null!;
    private Button _loadHistory = null!;
    private DeploymentScreenView _deploymentView = null!;
    private bool _authenticated;
    private bool _busy;
    private const string SettingsName = "raaya_companion_config";
    private const string EndpointKey = "validated_agent_endpoint";

    private ISharedPreferences Settings => GetSharedPreferences(SettingsName, FileCreationMode.Private)
        ?? throw new InvalidOperationException("Agent configuration storage is unavailable.");

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var scroll = new ScrollView(this);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding(24, 24, 24, 24);
        scroll.AddView(root);
        _status = new TextView(this);
        root.AddView(_status);
        _agentEndpoint = new EditText(this) { Hint = "https://agent.example.com/", InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationUri };
        root.AddView(_agentEndpoint);
        _accessToken = new EditText(this) { Hint = "Companion API access token", InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationPassword };
        root.AddView(_accessToken);
        _signIn = new Button(this) { Text = "Sign in" };
        _signIn.Click += async (_, _) => await RunAsync(SignInAsync);
        root.AddView(_signIn);
        _signOut = new Button(this) { Text = "Sign out" };
        _signOut.Click += async (_, _) => await RunAsync(SignOutAsync);
        root.AddView(_signOut);
        root.AddView(new TextView(this) { Text = "Authorized repositories", TextSize = 18 });
        _repositoryRows = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.AddView(_repositoryRows);
        root.AddView(new TextView(this) { Text = "Deployment profiles", TextSize = 18 });
        _profileRows = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.AddView(_profileRows);
        _loadHistory = new Button(this) { Text = "Load deployment history" };
        _loadHistory.Click += async (_, _) => await RunAsync(LoadHistoryAsync);
        root.AddView(_loadHistory);
        _history = new TextView(this);
        root.AddView(_history);
        _deploymentView = new DeploymentScreenView(this);
        root.AddView(_deploymentView);
        SetContentView(scroll);

        _tokenStore = AndroidAccessTokenStoreFactory.Create(this);
        _session = new CompanionSessionLifecycle(_tokenStore);
        Render();
        _ = RunAsync(RestoreAsync);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true;
        RenderControls();
        try { await action(_lifetime.Token); }
        catch (global::System.OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (CompanionAuthenticationRequiredException)
        {
            try { await ClearSessionAsync(); }
            catch { _status.Text = "Local session cleanup failed. Restart the app before signing in again."; return; }
            _status.Text = "Authorization expired. Sign in again.";
        }
        catch (Exception ex)
        {
            if (!_lifetime.IsCancellationRequested)
                _status.Text = ex is CompanionRateLimitedException ? "Agent rate limited. Try again later." : "Agent operation failed. Check HTTPS connectivity, credentials and authorization.";
        }
        finally
        {
            _busy = false;
            if (!_lifetime.IsCancellationRequested) Render();
        }
    }

    private static Uri ParseEndpoint(string? value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri))
            throw new InvalidOperationException("Enter a valid HTTPS agent endpoint.");
        uri = CompanionEndpointPolicy.RequireSecureBaseAddress(uri);
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    private async Task ConnectAsync(Uri endpoint, CancellationToken token)
    {
        _http?.Dispose();
        // Redirects are disabled: bearer credentials must only go to the explicitly selected HTTPS agent.
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(30) };
        var client = new CompanionDeploymentHttpClient(_http, _tokenStore);
        var workflow = new CompanionDeploymentWorkflow(client);
        await workflow.LoadRepositoriesAsync(token);
        _workflow = workflow;
        _authenticated = true;
        _status.Text = $"Signed in. {workflow.Repositories.Count} authorized repositories.";
    }

    private async Task SignInAsync(CancellationToken token)
    {
        var endpoint = ParseEndpoint(_agentEndpoint.Text);
        var accessToken = _accessToken.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(accessToken)) throw new InvalidOperationException("Enter an access token.");
        await ClearSessionAsync();
        try
        {
            await _session.SignInAsync(accessToken, token);
            await ConnectAsync(endpoint, token);
            using var editor = Settings.Edit() ?? throw new IOException("Unable to edit agent settings.");
            editor.PutString(EndpointKey, endpoint.AbsoluteUri);
            if (!editor.Commit()) throw new IOException("Unable to store agent settings.");
            _accessToken.Text = string.Empty;
        }
        catch
        {
            await ClearSessionAsync();
            throw;
        }
    }

    private async Task RestoreAsync(CancellationToken token)
    {
        var savedEndpoint = Settings.GetString(EndpointKey, null);
        try
        {
            if (!await _session.RestoreAsync(token) || string.IsNullOrWhiteSpace(savedEndpoint))
            {
                await ClearSessionAsync();
                _status.Text = "Sign in to the HTTPS companion agent.";
                return;
            }
            var endpoint = ParseEndpoint(savedEndpoint);
            _agentEndpoint.Text = endpoint.AbsoluteUri;
            await ConnectAsync(endpoint, token);
        }
        catch (global::System.OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch
        {
            await ClearSessionAsync();
            _status.Text = "Unable to restore the validated session. Sign in again.";
        }
    }

    private async Task ClearSessionAsync()
    {
        _authenticated = false;
        _workflow = null;
        _http?.Dispose();
        _http = null;
        _history.Text = string.Empty;
        // Clear both values even if one of the persistence operations fails.
        try { await _session.SignOutAsync(CancellationToken.None); }
        finally
        {
            using var editor = Settings.Edit() ?? throw new IOException("Unable to edit agent settings.");
            editor.Remove(EndpointKey);
            if (!editor.Commit()) throw new IOException("Unable to clear agent settings.");
        }
    }

    private async Task SignOutAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await ClearSessionAsync();
        _accessToken.Text = string.Empty;
        _status.Text = "Signed out. Protected session and repository data cleared.";
    }

    private async Task SelectRepositoryAsync(string id, CancellationToken token)
    {
        var workflow = _workflow ?? throw new InvalidOperationException("Sign in first.");
        _history.Text = string.Empty;
        _profileRows.RemoveAllViews();
        _status.Text = "Loading authorized profiles...";
        await workflow.SelectRepositoryAsync(id, token);
        _status.Text = $"{workflow.SelectedRepository?.DisplayName}: {workflow.Profiles.Count} authorized profiles.";
    }

    private async Task LoadHistoryAsync(CancellationToken token)
    {
        var workflow = _workflow ?? throw new InvalidOperationException("Sign in first.");
        var history = await workflow.LoadHistoryAsync(token);
        _history.Text = history.Count == 0 ? "No deployment history." : string.Join("\n", history.Select(run => $"{run.State} • {run.StartedAt.ToLocalTime():g}"));
    }

    private void Render()
    {
        _repositoryRows.RemoveAllViews();
        _profileRows.RemoveAllViews();
        if (_authenticated && _workflow is { } workflow)
        {
            foreach (var repository in workflow.Repositories)
            {
                var sha = repository.HeadSha[..Math.Min(8, repository.HeadSha.Length)];
                var row = new Button(this) { Text = $"{(workflow.SelectedRepository?.Id == repository.Id ? "✓ " : "")}{repository.DisplayName}\n{repository.Branch} • {sha}{(repository.HasChanges ? " • changes" : "")}" };
                row.Click += async (_, _) => await RunAsync(token => SelectRepositoryAsync(repository.Id, token));
                _repositoryRows.AddView(row);
            }
            foreach (var profile in workflow.Profiles)
            {
                var row = new Button(this) { Text = $"{(workflow.SelectedProfile?.Id == profile.Id ? "✓ " : "")}{profile.DisplayName} • {profile.Environment}" };
                row.Click += (_, _) =>
                {
                    if (_busy) return;
                    workflow.SelectProfile(profile.Id);
                    Render();
                };
                _profileRows.AddView(row);
            }
        }
        var detail = !_authenticated ? "Sign in to the authorized companion agent."
            : _workflow?.SelectedProfile is null ? "Choose an authorized repository and profile."
            : "Profile selected. Deployment is not enabled until an agent-provided file selection and reviewed Dry Run are available.";
        _deploymentView.Render(new CompanionDeploymentScreenState(
            new CompanionDeploymentCard("Deployment", _authenticated ? "Connected" : "Authentication required", detail,
                CompanionDeploymentCardTone.Neutral, false, false, false, null),
            CompanionDeploymentScreenAction.None, null, false, CompanionDeploymentScreenAction.None, null, false),
            _ => Task.CompletedTask);
        RenderControls();
    }

    private void RenderControls()
    {
        _agentEndpoint.Visibility = _authenticated ? ViewStates.Gone : ViewStates.Visible;
        _accessToken.Visibility = _authenticated ? ViewStates.Gone : ViewStates.Visible;
        _signIn.Visibility = _authenticated ? ViewStates.Gone : ViewStates.Visible;
        _signOut.Visibility = _authenticated ? ViewStates.Visible : ViewStates.Gone;
        _signIn.Enabled = _signOut.Enabled = _agentEndpoint.Enabled = _accessToken.Enabled = !_busy;
        _loadHistory.Enabled = !_busy && _authenticated && _workflow?.SelectedRepository is not null;
        foreach (var rows in new[] { _repositoryRows, _profileRows })
            for (var i = 0; i < rows.ChildCount; i++)
                if (rows.GetChildAt(i) is View row) row.Enabled = !_busy;
    }

    protected override void OnDestroy()
    {
        _lifetime.Cancel();
        _http?.Dispose();
        base.OnDestroy();
    }
}
