using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.App.Services;
using RaayaGitDeploy.Core.Commands;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Core.Review;
using RaayaGitDeploy.Infrastructure.Deployment;
using RaayaGitDeploy.Presentation.Commands;
using RaayaGitDeploy.Presentation.Deployment;
using RaayaGitDeploy.Presentation.Terminal;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage : Page
{
    private readonly RepositoryOpenCoordinator _openCoordinator;
    private readonly TerminalViewModel _terminal;
    private readonly CommandsViewModel _commands;
    private readonly DeploymentWorkspaceViewModel _deployment;
    private readonly DispatcherTimer _terminalRefreshTimer;
    private readonly DesktopFtpCredentialStore _ftpCredentials;
    private bool _refreshingServerList;
    private bool _serverFormBusy;
    private bool _populatingServerEditor;
    private ServerProfile? _automaticallyVerifiedFtpsDraft;
    private SshHostKeyCandidate? _approvedSshTrust;
    private CancellationTokenSource? _stopDeployment;
    private bool _deployClickInProgress;
    private bool _startupInitialized;

    public RepositoryWorkspacePage(RepositoryWorkspaceViewModel viewModel, TerminalViewModel terminalViewModel, CommandsViewModel commandsViewModel, DeploymentWorkspaceViewModel deploymentViewModel, RepositoryOpenCoordinator openCoordinator, DesktopFtpCredentialStore ftpCredentials)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _terminal = terminalViewModel ?? throw new ArgumentNullException(nameof(terminalViewModel));
        _commands = commandsViewModel ?? throw new ArgumentNullException(nameof(commandsViewModel));
        _deployment = deploymentViewModel ?? throw new ArgumentNullException(nameof(deploymentViewModel));
        _deployment.Servers.ConfigureProjectDestination(_ => null);
        _openCoordinator = openCoordinator ?? throw new ArgumentNullException(nameof(openCoordinator));
        _ftpCredentials = ftpCredentials ?? throw new ArgumentNullException(nameof(ftpCredentials));
        InitializeComponent();
        InitializeApplicationSettings();
        InitializeResponsiveLayout();
        UpdateChangesModeSurface();
        InitializeHistoryWheelScrolling();
        UpdateHistoryRefActions();
        ViewModel.Changes.CollectionChanged += (_, _) => ScheduleChangedPathTreeRefresh(false);
        ViewModel.CommitChanges.CollectionChanged += (_, _) => { ScheduleChangedPathTreeRefresh(true); UpdateHistoryCounts(); };
        ViewModel.Commits.CollectionChanged += (_, _) => UpdateHistoryCounts();
        ViewModel.HistoryRefs.CollectionChanged += (_, _) => QueueHistoryBranchRefresh();
        QueueHistoryBranchRefresh();
        RefreshChangedPathTree(ChangesList);
        RefreshChangedPathTree(CommitFilesList);
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        _terminalRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _terminalRefreshTimer.Tick += (_, _) => RefreshTerminalSurface();
        _terminalRefreshTimer.Start();
        Unloaded += async (_, _) => { _testRunCancellation?.Cancel(); _testOutputTimer?.Stop(); _quickNoticeTimer?.Stop(); _transferMonitorTimer?.Stop(); await DisposeTerminalWorkspaceAsync(); };
        Loaded += Workspace_Loaded;
        UpdateSectionSurface();
    }

    private async void Workspace_Loaded(object sender, RoutedEventArgs args)
    {
        if (_startupInitialized) return;
        _startupInitialized = true;
        ApplyApplicationPreferences(_applicationPreferences);
        NavigateToSection(WorkspaceSection.Projects);
        try {
            await _openCoordinator.RestoreLastRepositoryAsync(CancellationToken.None);
            if(ViewModel.RepositoryPath is not null && ViewModel.ErrorMessage is null)
            {
                await RememberCurrentProjectAsync(openWorkspace:false);
                await ResumeDesktopSessionAsync();
            }
            else await RefreshProjectsAsync();
        }
        catch (Exception exception) { ShowError(exception.Message); }
    }

    public RepositoryWorkspaceViewModel ViewModel { get; }

    private async void OpenRepository_Click(object sender, RoutedEventArgs e)
    {
        if(!CanOpenProject())return;
        try{
            var version=_openCoordinator.OpenedVersion;
            await _openCoordinator.OpenRepositoryAsync(CancellationToken.None,showDeploymentOverview:true);
            if(_openCoordinator.OpenedVersion!=version)await RememberCurrentProjectAsync(openWorkspace:true);
        }catch(Exception ex){ShowError(ex.Message);}
    }
    private async void WorkingTree_Click(object sender, RoutedEventArgs e) { if (!_projectSettingsOpen && !_gitMutationInProgress && !ViewModel.IsBusy && !_deployment.IsExecuting && _deployment.Queue.Items.Count == 0 && !string.IsNullOrWhiteSpace(ViewModel.RepositoryPath)) { var local = ViewModel.ReviewMode == GitReviewMode.Local; await ViewModel.OpenRepositoryAsync(ViewModel.RepositoryPath, CancellationToken.None); if (!local && ViewModel.ErrorMessage is null) ViewModel.ShowDeploymentOverview(); } }

    private async void WorkbenchNavigation_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_startupInitialized || _projectSettingsOpen || WorkbenchNavigation.SelectedItem is not ListViewItem item ||
            item.Tag is not string tag || !Enum.TryParse<WorkspaceSection>(tag, out var section)) return;
        ViewModel.SelectedSection = section; UpdateSectionSurface();
        if (section == WorkspaceSection.Terminal) await OpenTerminalSectionAsync();
        if (section == WorkspaceSection.Commands) await LoadCommandsAsync();
        if (section is WorkspaceSection.Servers or WorkspaceSection.DeployQueue) await LoadDeploymentAsync();
        if (section == WorkspaceSection.History) await LoadHistoryAsync();
        if (section == WorkspaceSection.ProjectFiles) LoadProjectFiles();
        if(section==WorkspaceSection.Projects)await RefreshProjectsAsync();
        if(section==WorkspaceSection.Commits)RefreshQuickProjectSurface();
    }

    private void UpdateSectionSurface()
    {
        if ((ViewModel.SelectedSection is WorkspaceSection.Changes or WorkspaceSection.DeployQueue) && WorkbenchNavigation.SelectedItem is not null)
            WorkbenchNavigation.SelectedItem = null;
        ApplicationSettingsWorkspace.Visibility = ProjectSettingsWorkspace.Visibility = ProjectsWorkspace.Visibility = ProjectFilesWorkspace.Visibility = ChangesWorkspace.Visibility = CommitsWorkspace.Visibility = TerminalWorkspace.Visibility = CommandsWorkspace.Visibility = DeployQueueWorkspace.Visibility = ServersWorkspace.Visibility = HistoryWorkspace.Visibility = Visibility.Collapsed;
        switch (ViewModel.SelectedSection)
        {
            case WorkspaceSection.Projects: ProjectsWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.ProjectSettings: ProjectSettingsWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.ApplicationSettings: ApplicationSettingsWorkspace.Visibility = Visibility.Visible; PopulateApplicationSettings(_applicationPreferences); break;
            case WorkspaceSection.ProjectFiles: ProjectFilesWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.Changes: ChangesWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.Commits: CommitsWorkspace.Visibility = Visibility.Visible; RefreshQuickProjectSurface(); break;
            case WorkspaceSection.Terminal: TerminalWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.Commands: CommandsWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.DeployQueue: DeployQueueWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.Servers: ServersWorkspace.Visibility = Visibility.Visible; break;
            case WorkspaceSection.History: HistoryWorkspace.Visibility = Visibility.Visible; break;
            default: throw new ArgumentOutOfRangeException();
        }
    }

    private async Task LoadDeploymentAsync() { try { if (_projectInitializing || _serverFormBusy || _deployment.IsExecuting || _gitMutationInProgress) return; await _deployment.LoadServersAsync(CancellationToken.None); RefreshDeploymentSurface(); PopulateServerEditor(_deployment.Servers.SelectedConnection); } catch (Exception ex) { ShowError(ex.Message); } }
    private Task LoadHistoryAsync() => LoadProjectHistoryAsync();
    private void RefreshDeploymentSurface()
    {
        DeployQueueList.ItemsSource = null;
        DeployQueueList.ItemsSource = _deployment.Queue.Items;
        DeployQueueCount.Text = _deployment.Queue.Items.Count == 0 ? "No files queued. Select changes or add a path." : $"{_deployment.Queue.Items.Count} queued operation(s)";
        if (_deployment.Queue.HistoryContext is { } historyQueue)
            DeployQueueCount.Text += $" • History @ {historyQueue.Range.ToHead[..Math.Min(8, historyQueue.Range.ToHead.Length)]} • pinned destination";
        // Changing ItemsSource raises SelectionChanged synchronously. Do not lose the
        // saved selection or overwrite an unsaved draft while refreshing the list.
        _refreshingServerList = true;
        try
        {
            if (!ReferenceEquals(ServersList.ItemsSource, _deployment.Servers.Connections))
                ServersList.ItemsSource = _deployment.Servers.Connections;
            ServersList.SelectedItem = _deployment.Servers.SelectedConnection;
        }
        finally { _refreshingServerList = false; }
        var review = _deployment.PreviewReview;
        DryRunList.ItemsSource = review?.Operations;
        DryRunSummaryText.Text = review is null
            ? "Run Dry Run to review the exact remote operations."
            : $"{review.ServerProfileName} • {review.RemoteRoot} • {review.UploadCount} upload(s), {review.DeleteCount} delete(s), {review.SkipCount} skipped, {review.DeferredDeletePaths.Count} deferred deletes";
        DestructiveDryRunInfo.IsOpen = review?.RequiresExplicitConfirmation == true;
        SkippedDryRunInfo.IsOpen = review?.SkipCount > 0;
        SkippedDryRunInfo.Message = review is { SkipCount: > 0 } ? $"{review.SkipCount} path(s) will not be transferred. Reasons are listed below. {review.DeferredDeletePaths.Count} mapped delete(s) deferred. The deployed baseline will not advance." : "";
        DeployButton.Content = review is { UploadCount: 0, DeleteCount: 0, SkipCount: > 0 } ? "Record skipped files" : "Deploy reviewed files";
        UpdateDeploymentProjectHeader();
        DeployTargetText.Text = _deployment.Servers.SelectedProfile is { } target
            ? $"{(ReferenceEquals(target, QuickTarget()) ? "Project destination" : "Explicit advanced destination")}: {target.DisplayName} • {target.Transport} • {target.Host}:{target.Port} • {target.RemoteRoot}"
            : "No destination for this project. Open Project settings to bind one.";
        if (_deployment.Queue.HistoryContext is { } history && (_deployment.Servers.SelectedProfile is not { } activeTarget ||
            !string.Equals(ServerTargetIdentity.Fingerprint(activeTarget), history.TargetFingerprint, StringComparison.Ordinal)))
            DeployTargetText.Text += " • History queue target changed — select the original target or clear the queue.";
        DeployButton.IsEnabled = !_projectInitializing && ViewModel.RepositoryPath is not null && _deployment.CanDeploy && !_serverFormBusy && !ViewModel.IsBusy && !_gitMutationInProgress;
        DeployReadinessText.Text = _deployment.ReviewStatusMessage;
        RefreshQuickProjectSurface();
        RefreshHistoryDetail();
    }
    private void DeployAddSelectedChange_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_deployment.IsExecuting || _serverFormBusy || ViewModel.IsBusy || _gitMutationInProgress) throw new InvalidOperationException("Wait for the current Git/deployment/server operation.");
            if (string.IsNullOrWhiteSpace(ViewModel.RepositoryPath)) throw new InvalidOperationException("Open a repository first.");
            if (!ViewModel.CanQueueReviewedChanges) throw new InvalidOperationException("Pull or compare committed changes before queuing. Local and incoming previews cannot be queued.");
            var selected = SelectedChanges();
            if (selected.Count == 0) throw new InvalidOperationException("Select one or more changed files first.");
            _deployment.Queue.AddGitChanges(ViewModel.RepositoryPath, selected.Select(change => new GitChange(change.Path, change.Kind, change.OriginalPath)));
            GitMutationStatus.Text = $"Deployment queue contains {_deployment.Queue.Items.Count} operation(s).";
            RefreshDeploymentSurface();
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }
    private void DeployAddGenerated_Click(object sender, RoutedEventArgs e) => AddExplicitDeploymentPath(generated: true);
    private void DeployAddManual_Click(object sender, RoutedEventArgs e) => AddExplicitDeploymentPath(generated: false);
    private void AddExplicitDeploymentPath(bool generated)
    {
        try
        {
            if (_deployment.IsExecuting || _serverFormBusy || _gitMutationInProgress || ViewModel.IsBusy) return;
            var root = ViewModel.RepositoryPath ?? throw new InvalidOperationException("Open a repository first.");
            var count = _deployment.Queue.AddRepositoryPath(root, DeployInputPath.Text, generated);
            DeployResultText.Text = $"{count} new file(s) added. Review the entire queue and run Dry Run.";
            RefreshDeploymentSurface();
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void DeployRemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_deployment.IsExecuting || _serverFormBusy || _gitMutationInProgress || ViewModel.IsBusy) return;
        foreach (var item in DeployQueueList.SelectedItems.OfType<DeploymentQueueItem>().ToArray()) _deployment.Queue.Remove(item);
        RefreshDeploymentSurface();
    }

    private void DeployClear_Click(object sender, RoutedEventArgs e) { if (_deployment.IsExecuting || _serverFormBusy || _gitMutationInProgress) return; _deployment.Queue.Clear(); RefreshDeploymentSurface(); }
    private async void DryRun_Click(object sender, RoutedEventArgs e)
    {
        TransferActionsFlyout.Hide();
        if (!TryBeginGitMutation("Reviewing deployment plan...")) return;
        try
        {
            var root = ViewModel.RepositoryPath ?? throw new InvalidOperationException("Open a repository first.");
            await LoadProjectExclusionsAsync(root);
            if (_deployment.Queue.HistoryContext is { } history)
                await _deployment.RefreshPendingDryRunAsync(root, history.Range, history.TargetFingerprint, CancellationToken.None);
            else if (_deployment.Queue.Items.All(item => item.Source == DeploymentQueueSource.ProjectBrowser))
                _deployment.RefreshDryRunPreview(root);
            else if (ViewModel.PendingRange is { } range)
            {
                if (_pendingTargetFingerprint is null && !range.CanAdvanceBaseline) _pendingTargetFingerprint = ServerTargetIdentity.Fingerprint(RequiredDeploymentTarget());
                if (_pendingTargetFingerprint is null)
                    throw new InvalidOperationException("The target changed. Compare the deployed SHA for the selected destination first.");
                await _deployment.RefreshPendingDryRunAsync(root, range, _pendingTargetFingerprint, CancellationToken.None);
            }
            else _deployment.RefreshDryRunPreview(root);
            DeployResultText.Text = _deployment.MissingUploadCount > 0
                ? "Dry Run contains missing upload files. Restore or remove them before deploying."
                : _deployment.PreviewReview is { SkipCount: > 0 } reviewed
                    ? $"Dry Run: {reviewed.UploadCount} mapped uploads, {reviewed.SkipCount} skipped. Only mapped uploads proceed; any deletes are deferred. Review the report before confirming."
                : _deployment.PreviewPlan?.Context is { } git && git.CoversAllGitChanges
                    ? "Dry Run ready. All pending Git paths are present; the baseline advances only after complete success."
                    : "Dry Run ready. This is a partial/manual selection; the deployed baseline will not advance automatically.";
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); RefreshDeploymentSurface(); }
    }
    private async void Deploy_Click(object sender, RoutedEventArgs e)
    {
        TransferActionsFlyout.Hide();
        if (_deployClickInProgress) return;
        _deployClickInProgress = true;
        try
        {
            if (_projectInitializing || ViewModel.IsBusy || _gitMutationInProgress || _serverFormBusy || _deployment.IsExecuting || _stopDeployment is not null) throw new InvalidOperationException("Wait for the active Git/server/deployment operation.");
            if (string.IsNullOrWhiteSpace(ViewModel.RepositoryPath)) throw new InvalidOperationException("Open a repository first.");
            await LoadProjectExclusionsAsync(RequiredRepository());
            if (_deployment.PreviewPlan is null) throw new InvalidOperationException("Run Dry Run before deployment.");
            var review = _deployment.PreviewReview ?? throw new InvalidOperationException("Dry Run review is missing or stale. Run Dry Run again before deployment.");
            var sensitive = review.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Upload)
                .Select(operation => System.IO.Path.GetRelativePath(RequiredRepository(), operation.LocalPath))
                .Where(ProjectFileBrowser.IsSensitivePath).ToArray();
            var dialog = DeploymentConfirmationDialogFactory.Create(XamlRoot, review, _deployment.Servers.SelectedProfile?.Transport == ServerTransportKind.Ftp, sensitive);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await ExecuteReviewedUploadAsync(sensitiveConfirmed: sensitive.Length > 0);
        }
        catch (Exception ex) { DeployResultText.Text = "Deployment failed before completion. Correct the error and run Dry Run again before retrying."; ShowError(ex.Message); }
        finally { _stopDeployment = null; _deployClickInProgress = false; StopDeploymentButton.IsEnabled = false; RefreshDeploymentSurface(); }
    }
    private async Task<DeploymentResult> ExecuteReviewedUploadAsync(Func<CancellationToken, IProgress<DeploymentTransferProgress>, Task<DeploymentResult>>? execute = null, bool sensitiveConfirmed = false, DeploymentReviewSnapshot? review = null, ServerProfile? target = null)
    {
            using var stop = new CancellationTokenSource();
            _stopDeployment = stop;
            DeployButton.IsEnabled = false;
            StopDeploymentButton.IsEnabled = true;
            DeployResultText.Text = "Deployment in progress...";
            var snapshot=review ?? _deployment.PreviewReview ?? throw new InvalidOperationException("Review is missing.");
            var savedTarget=target ?? _deployment.Servers.SelectedProfile ?? throw new InvalidOperationException("Select the intended server.");
            var root=RequiredRepository();
            if(_currentProject is not null&&string.Equals(_currentProject.RepositoryPath,root,StringComparison.OrdinalIgnoreCase))
            {
                var changed=snapshot.Operations.Where(op=>op.Kind is DeploymentOperationKind.Upload or DeploymentOperationKind.Delete)
                    .Select(op=>op.RemotePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                await _projects.MarkPublicationsStaleAsync(root,ServerTargetIdentity.Fingerprint(savedTarget),changed,CancellationToken.None);
                _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(p=>string.Equals(p.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
                RefreshPublicationBadges();
            }
            var progress = BeginTransferMonitor(snapshot,savedTarget);
            DeploymentResult result;
            try
            {
                await Task.Yield();
                result = execute is null ? await _deployment.ExecuteAsync(RequiredRepository(), CancellationToken.None, stop.Token, sensitiveConfirmed, progress) : await execute(stop.Token, progress);
                FinishTransferMonitor(result);
            }
            catch (Exception ex) { FinishTransferMonitor(null, ex.Message); throw; }
            var failed = result.Items.Count(item => item.Status == DeploymentItemStatus.Failed);
            var blocked = result.Items.Count(item => item.Status == DeploymentItemStatus.Blocked);
            var deleted = result.Items.Count(item => item.Operation.Kind == DeploymentOperationKind.Delete && item.Status == DeploymentItemStatus.Succeeded);
            var outcome = result.Succeeded ? "Deployment succeeded" : result.Stopped ? "Deployment stopped" :
                result.UploadedCount == 0 && deleted == 0 && result.SkippedCount > 0 && failed == 0 ? "No files transferred" : "Deployment incomplete";
            var report = $"{outcome}: {result.UploadedCount} uploaded, {deleted} deleted, {result.SkippedCount} skipped, {failed} failed, {blocked} blocked. " +
                (_deployment.LastBaselineAdvanced ? "All pending Git paths were transferred; deployed SHA recorded." : "The deployed baseline was not changed.");
            var notTransferred = result.Items.Where(item => item.Status != DeploymentItemStatus.Succeeded).ToArray();
            if (notTransferred.Length > 0)
            {
                report += "\n" + string.Join("\n", notTransferred.Take(3).Select(item =>
                    $"{System.IO.Path.GetRelativePath(RequiredRepository(), item.Operation.LocalPath)} — {item.Error}"));
                report += notTransferred.Length > 3 ? $"\n+ {notTransferred.Length - 3} more. Open View report for every path." : "\nOpen View report for the saved result.";
            }
            DeployResultText.Text = report;
            await LoadHistoryAsync();
            return result;
    }
    private void StopDeployment_Click(object sender, RoutedEventArgs e)
    {
        TransferActionsFlyout.Hide();
        if (_stopDeployment is null) return;
        _stopDeployment.Cancel();
        StopDeploymentButton.IsEnabled = false;
        if(QuickStopButton is not null)QuickStopButton.IsEnabled=false;
        DeployResultText.Text = "Stopping after the current operation. Completed results will be saved; no further operation will start.";
    }
    private void DeployReport_Click(object sender, RoutedEventArgs e)
    {
        TransferActionsFlyout.Hide();
        NavigateToSection(WorkspaceSection.History);
    }
    private async void HistoryRefresh_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync();
    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshHistoryDetail();
    private void ServersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingServerList || _serverFormBusy || _gitMutationInProgress || ViewModel.IsBusy || _deployment.IsExecuting) return;
        _deployment.Servers.SelectedConnection = ServersList.SelectedItem as ServerProfile;
        PopulateServerEditor(_deployment.Servers.SelectedConnection);
        RefreshDeploymentSurface();
    }

    private ServerTransportKind SelectedServerTransport => ServerTransport.SelectedIndex switch
    {
        1 => ServerTransportKind.Ftp, 2 => ServerTransportKind.Ftps, _ => ServerTransportKind.Sftp
    };

    private void PopulateServerEditor(ServerProfile? profile)
    {
        _automaticallyVerifiedFtpsDraft = null;
        _approvedSshTrust=null;
        _populatingServerEditor = true;
        try
        {
            ServerName.Text = profile?.DisplayName ?? string.Empty;
            ServerHost.Text = profile?.Host ?? string.Empty;
            ServerUsername.Text = profile?.Username ?? string.Empty;
            ServerKeyReference.Text = profile is {Transport:ServerTransportKind.Sftp,AuthenticationMode:ServerAuthenticationMode.SshKey} ? profile.KeyReference : string.Empty;
            ServerSshAuthentication.SelectedIndex=profile?.AuthenticationMode==ServerAuthenticationMode.SshPassword?1:0;
            SshHostKeyPin.Text=profile?.SshHostKeySha256 is { } sshPin?"SHA256:"+sshPin:string.Empty;
            // Do not repopulate the PasswordBox with a stored secret.
            ServerPassword.Password = string.Empty;
            var transport = profile?.Transport ?? ServerTransportKind.Ftps;
            ServerTransport.SelectedIndex = transport switch { ServerTransportKind.Sftp => 0, ServerTransportKind.Ftp => 1, _ => 2 };
            ServerPort.Text = (profile?.Port ?? ServerProfilePolicy.DefaultPort(transport)).ToString();
            FtpsCertificatePin.Text = profile?.FtpsCertificateSha256 ?? string.Empty;
        }
        finally { _populatingServerEditor = false; }
        UpdateServerTransportFields(SelectedServerTransport, resetDefaultPort: false);
    }

    private void ServerTransport_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingServerEditor) return;
        _automaticallyVerifiedFtpsDraft = null;
        _approvedSshTrust=null;
        if (FtpsCertificatePin is not null) FtpsCertificatePin.Text = string.Empty;
        if(SshHostKeyPin is not null)SshHostKeyPin.Text=string.Empty;
        if(ServerPassword is not null)ServerPassword.Password=string.Empty;
        UpdateServerTransportFields(SelectedServerTransport, resetDefaultPort: true);
    }

    private void ServerEndpoint_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_populatingServerEditor) return;
        // A pin entered for a previous host, port or account must never carry over.
        _automaticallyVerifiedFtpsDraft = null;
        _approvedSshTrust=null;
        if (FtpsCertificatePin is not null) FtpsCertificatePin.Text = string.Empty;
        if(SshHostKeyPin is not null)SshHostKeyPin.Text=string.Empty;
        if(ServerPassword is not null&&UsesSshPassword)ServerPassword.Password=string.Empty;
        UpdateSavedPasswordHint();
    }

    private bool MatchesSavedConnection(ServerProfile profile)
    {
        var port = ServerProfilePolicy.DefaultPort(SelectedServerTransport);
        if (!string.IsNullOrWhiteSpace(ServerPort.Text) && !int.TryParse(ServerPort.Text, out port))
            return false;
        return ServerProfilePolicy.HasSameConnection(profile, ServerHost.Text, port, ServerUsername.Text, SelectedServerTransport);
    }

    private bool UsesSshPassword=>ServerTransport?.SelectedIndex==0&&ServerSshAuthentication?.SelectedIndex==1;
    private bool UsesProtectedPassword=>SelectedServerTransport!=ServerTransportKind.Sftp||UsesSshPassword;
    private static bool UsesProtectedPasswordFor(ServerProfile profile)=>
        profile.Transport!=ServerTransportKind.Sftp||profile.AuthenticationMode==ServerAuthenticationMode.SshPassword;

    private bool CanReuseSavedPassword() =>
        _deployment.Servers.SelectedConnection is { } saved &&
        MatchesSavedConnection(saved) &&
        saved.AuthenticationMode==(UsesSshPassword?ServerAuthenticationMode.SshPassword:ServerAuthenticationMode.ExternalCredentialReference)&&
        _ftpCredentials.HasSavedPassword(saved);

    private void ServerSshAuthentication_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_populatingServerEditor||ServerTransport is null)return;
        _approvedSshTrust=null;
        if(ServerPassword is not null)ServerPassword.Password=string.Empty;
        UpdateServerTransportFields(SelectedServerTransport,resetDefaultPort:false);
    }

    private void UpdateSavedPasswordHint()
    {
        if (ServerTransport is null || ServerPassword is null || ServerCredentialHint is null ||
            ServerHost is null || ServerPort is null || ServerUsername is null) return;
        if(!UsesProtectedPassword)
        {
            ServerCredentialHint.Text="Enter the path to the SSH private key on this Windows computer.";
            return;
        }
        var saved=CanReuseSavedPassword();
        var account=UsesSshPassword?"SSH":"FTP";
        ServerPassword.PlaceholderText=saved?"Saved password — leave blank to keep":$"Enter {account} account password";
        ServerCredentialHint.Text=saved
            ?"Password saved securely for this Windows user and connection. Leave the field blank to retain it."
            :$"No saved password is available for this host, port, account and authentication method. Enter the {account} password.";
    }

    private void UpdateServerTransportFields(ServerTransportKind transport, bool resetDefaultPort)
    {
        if (ServerKeyReference is null || ServerPassword is null || ServerPort is null || ServerCredentialHint is null ||
            PlainFtpWarning is null || FtpsCertificateFields is null||ServerSshAuthentication is null||SshPasswordHostKeyFields is null) return;
        var sftp=transport==ServerTransportKind.Sftp;
        ServerSshAuthentication.Visibility=sftp?Visibility.Visible:Visibility.Collapsed;
        ServerKeyReference.Visibility=sftp&&!UsesSshPassword?Visibility.Visible:Visibility.Collapsed;
        ServerPassword.Visibility=UsesProtectedPassword?Visibility.Visible:Visibility.Collapsed;
        SshPasswordHostKeyFields.Visibility=UsesSshPassword?Visibility.Visible:Visibility.Collapsed;
        if(!UsesProtectedPassword)ServerPassword.Password=string.Empty;
        ServerPassword.Header=UsesSshPassword?"SSH account password":"FTP / FTPS password";
        FtpsCertificateFields.Visibility=transport==ServerTransportKind.Ftps?Visibility.Visible:Visibility.Collapsed;
        PlainFtpWarning.IsOpen=transport==ServerTransportKind.Ftp;
        if(resetDefaultPort)ServerPort.Text=ServerProfilePolicy.DefaultPort(transport).ToString();
        UpdateSavedPasswordHint();
        UpdateFtpsCertificateHint();
    }

    private SshProbeEndpoint ReadSshEndpoint()
    {
        var port=22;
        if(!string.IsNullOrWhiteSpace(ServerPort.Text)&&!int.TryParse(ServerPort.Text,out port))throw new InvalidOperationException("Port must be a number.");
        return SshProbeEndpoint.Create(ServerHost.Text,port,ServerUsername.Text);
    }

    private async Task<bool> EnsureSshHostKeyAsync()
    {
        if(!UsesSshPassword)return true;
        if(string.IsNullOrEmpty(ServerPassword.Password)&&!CanReuseSavedPassword())
            throw new InvalidOperationException("Enter the SSH account password.");
        var endpoint=ReadSshEndpoint();
        var selectedSnapshot=_deployment.Servers.SelectedConnection;
        var selectedId=selectedSnapshot?.Id;
        var manual=ServerProfilePolicy.NormalizeSshHostKeySha256(SshHostKeyPin.Text);
        void EnsureEndpointUnchanged()
        {
            if(!UsesSshPassword||ReadSshEndpoint()!=endpoint||_deployment.Servers.SelectedConnection?.Id!=selectedId||
                ServerProfilePolicy.NormalizeSshHostKeySha256(SshHostKeyPin.Text)!=manual)
                throw new InvalidOperationException("The SSH connection changed during host-key verification. Try again.");
        }

        var services=((App)Application.Current).Services;
        var store=services.GetRequiredService<IServerProfileStore>();
        var knownHosts=services.GetRequiredService<IHostKeyVerifier>() as TofuHostKeyVerifier
            ??throw new InvalidOperationException("Saved SSH host-key verification is unavailable.");
        async Task<IReadOnlyList<ServerProfile>> ReadUnchangedProfilesAsync()
        {
            var loaded=await store.LoadAsync(CancellationToken.None);
            EnsureEndpointUnchanged();
            if(selectedSnapshot is not null)
            {
                var current=loaded.SingleOrDefault(p=>p.Id==selectedId);
                if(current is null||System.Text.Json.JsonSerializer.Serialize(current)!=System.Text.Json.JsonSerializer.Serialize(selectedSnapshot))
                    throw new InvalidOperationException("The saved connection changed during host-key verification. Reselect it and try again.");
            }
            return loaded;
        }

        var profiles=await ReadUnchangedProfilesAsync();
        var known=SshFirstUseTrust.KnownPin(endpoint,profiles,manual);
        if(known is not null)
        {
            SshHostKeyPin.Text="SHA256:"+known;
            return true;
        }

        // A prior explicit trust decision in this editor is reusable for this endpoint only.
        if(_approvedSshTrust is { } approved&&approved.Endpoint==endpoint&&manual==approved.Sha256)
        {
            if(!knownHosts.IsCompatibleWithKnownKey(endpoint.Host,endpoint.Port,approved.LegacyMd5))
                throw new InvalidOperationException("The SSH host key differs from the previously recorded host key. Connection blocked.");
            return true;
        }

        ServerConnectionStatus.Text=$"Discovering SSH host key for {endpoint.Host}:{endpoint.Port} (no password sent)…";
        var observed=await services.GetRequiredService<ISshHostKeyProbe>().DiscoverAsync(endpoint,CancellationToken.None);
        EnsureEndpointUnchanged();
        var candidate=SshFirstUseTrust.ValidateCandidate(endpoint,observed,manual);
        if(!knownHosts.IsCompatibleWithKnownKey(endpoint.Host,endpoint.Port,candidate.LegacyMd5))
            throw new InvalidOperationException("The SSH host key differs from the previously recorded host key. Connection blocked; verify the change with your administrator.");
        // Re-read pins in case another connection saved one while the network probe was pending.
        var latestKnown=SshFirstUseTrust.KnownPin(endpoint,await ReadUnchangedProfilesAsync(),candidate.Sha256);
        EnsureEndpointUnchanged();
        if(latestKnown is not null){SshHostKeyPin.Text="SHA256:"+latestKnown;return true;}
        var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="Trust this host key?",
            Content=new TextBlock{Text=$"Host: {endpoint.Host}:{endpoint.Port}\nAccount: {endpoint.Username}\nAlgorithm: {candidate.Algorithm}\nSHA256:{candidate.Sha256}\n\nThis is the key presented by the server before sign-in. No password has been sent. If this is the server you intended to connect to, compare the fingerprint with your server administrator where possible. Trust records this exact key when you save; a different key will block future connections.",TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true},
            PrimaryButtonText="Trust this host key",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
        if(await confirm.ShowAsync()!=ContentDialogResult.Primary)
        {
            ServerConnectionStatus.Text="SSH host-key trust cancelled. No password was sent.";
            return false;
        }
        EnsureEndpointUnchanged();
        _=SshFirstUseTrust.KnownPin(endpoint,await ReadUnchangedProfilesAsync(),candidate.Sha256);
        EnsureEndpointUnchanged();
        if(!knownHosts.IsCompatibleWithKnownKey(endpoint.Host,endpoint.Port,candidate.LegacyMd5))
            throw new InvalidOperationException("The saved host key changed during confirmation. Connection blocked.");
        _approvedSshTrust=candidate;
        SshHostKeyPin.Text="SHA256:"+candidate.Sha256;
        return true;
    }

    private void FtpsCertificatePin_TextChanged(object sender, TextChangedEventArgs e) => UpdateFtpsCertificateHint();

    private void UpdateFtpsCertificateHint()
    {
        if (FtpsCertificateHint is null || FtpsCertificatePin is null || ServerTransport is null) return;
        FtpsCertificateHint.Text = string.IsNullOrWhiteSpace(FtpsCertificatePin.Text)
            ? "No fingerprint required. Test Connection checks the certificate automatically."
            : "A certificate fingerprint is recorded for this target. It must match on every FTPS connection.";
    }

    private async Task RefreshSavedCertificateBeforeEditingAsync()
    {
        if (_deployment.Servers.SelectedConnection is not { } previous || previous.Transport != ServerTransportKind.Ftps)
            return;

        await _deployment.Servers.LoadAsync(CancellationToken.None);
        if (_deployment.Servers.SelectedConnection is not { } latest || latest.Id != previous.Id ||
            ServerTargetIdentity.Fingerprint(latest) != ServerTargetIdentity.Fingerprint(previous) ||
            latest.KeyReference != previous.KeyReference)
            throw new InvalidOperationException("The saved FTPS target changed. Reselect it before saving or testing.");

        if (string.Equals(previous.FtpsCertificateSha256, latest.FtpsCertificateSha256, StringComparison.OrdinalIgnoreCase) &&
            previous.FtpsCertificateAutoPinned == latest.FtpsCertificateAutoPinned)
            return;

        // A direct deployment can pin the target after this editor was populated.
        // Never allow a stale empty field to overwrite the newly stored certificate.
        if (previous.FtpsCertificateSha256 is null && latest.FtpsCertificateSha256 is not null &&
            string.IsNullOrWhiteSpace(FtpsCertificatePin.Text) && MatchesSavedConnection(latest))
        {
            FtpsCertificatePin.Text = latest.FtpsCertificateSha256;
            return;
        }
        throw new InvalidOperationException("The saved FTPS certificate changed. Reselect the target before saving or testing.");
    }

    private async Task RememberAutomaticFtpsPinAsync(ServerProfile draft, string pin)
    {
        // Preserve all unsaved edits; testing an existing target only updates the public
        // certificate fingerprint of that exact saved connection, not its password or mapping.
        if (_deployment.Servers.SelectedConnection is { } selected && selected.Id == draft.Id && MatchesSavedConnection(selected))
        {
            await _deployment.Servers.LoadAsync(CancellationToken.None);
            if (_deployment.Servers.SelectedConnection is not { } latest || latest.Id != draft.Id || !MatchesSavedConnection(latest))
                throw new InvalidOperationException("The saved FTPS target changed while testing. Review the target and test again.");
            if (latest.FtpsCertificateSha256 is null)
                await _deployment.Servers.SaveAsync(latest with { FtpsCertificateSha256 = pin, FtpsCertificateAutoPinned = true }, CancellationToken.None);
            else if (!string.Equals(latest.FtpsCertificateSha256, pin, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A different certificate is already saved for this FTPS target. Connection blocked.");
            ServerConnectionStatus.Text = "FTPS connection succeeded. The server certificate was automatically saved for this exact target. Password and other target edits were not changed.";
        }
        else
        {
            // New/edited targets still use the ordinary Save target action. No
            // manual certificate entry or trust confirmation is required.
            ServerConnectionStatus.Text = "FTPS connection succeeded. Certificate recorded automatically; Save target will keep it together with your connection settings.";
        }

        FtpsCertificatePin.Text = pin;
        _automaticallyVerifiedFtpsDraft = draft with { FtpsCertificateSha256 = pin, FtpsCertificateAutoPinned = true };
    }

    private async Task<bool> ConfirmNewFtpsPinAsync(ServerProfile draft)
    {
        if (draft.Transport != ServerTransportKind.Ftps) return true;
        var savedPin = _deployment.Servers.SelectedConnection is { } saved && MatchesSavedConnection(saved)
            ? saved.FtpsCertificateSha256 : null;
        if (string.Equals(savedPin, draft.FtpsCertificateSha256, StringComparison.OrdinalIgnoreCase)) return true;
        if (_automaticallyVerifiedFtpsDraft is { } verified &&
            ServerProfilePolicy.HasSameConnection(verified, draft.Host, draft.Port, draft.Username, draft.Transport) &&
            string.Equals(verified.FtpsCertificateSha256, draft.FtpsCertificateSha256, StringComparison.OrdinalIgnoreCase))
            return true;
        if (draft.FtpsCertificateSha256 is null)
        {
            var remove = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Remove the verified FTPS fingerprint?",
                Content = $"Target: {draft.Host}:{draft.Port}. This deliberately removes the saved pin. The next valid-chain hostname-mismatch certificate may be recorded automatically on first use; untrusted or invalid certificates will still be rejected. Verify the replacement with your hosting provider before resetting.",
                PrimaryButtonText = "Reset saved certificate",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            return await remove.ShowAsync() == ContentDialogResult.Primary;
        }

        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Confirm independently verified FTPS certificate",
            Content = new TextBlock
            {
                Text = $"Target: {draft.Host}:{draft.Port}\nAccount: {draft.Username}\nSHA-256: {draft.FtpsCertificateSha256}\n\nOnly continue if this exact fingerprint matches a certificate independently verified with your hosting provider or already trusted in FileZilla. Do not copy an unverified fingerprint merely to bypass TLS errors.",
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            },
            PrimaryButtonText = "I verified this certificate",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        return await confirmation.ShowAsync() == ContentDialogResult.Primary;
    }

    private void ServerNew_Click(object sender, RoutedEventArgs e)
    {
        if (_serverFormBusy || _deployment.IsExecuting) return;
        _deployment.Servers.SelectedConnection = null;
        ClearBaselineInput();
        RefreshDeploymentSurface();
        PopulateServerEditor(null);
        ServerConnectionStatus.Text = "New server. You can test the connection before saving.";
    }

    private ServerProfile ReadServerDraft()
    {
        int? port = null;
        if (!string.IsNullOrWhiteSpace(ServerPort.Text))
        {
            if (!int.TryParse(ServerPort.Text, out var parsedPort)) throw new InvalidOperationException("Port must be a number.");
            port = parsedPort;
        }
        var selected = _deployment.Servers.SelectedConnection;
        var transport = SelectedServerTransport;
        var authentication=transport==ServerTransportKind.Sftp
            ?(UsesSshPassword?ServerAuthenticationMode.SshPassword:ServerAuthenticationMode.SshKey)
            :ServerAuthenticationMode.ExternalCredentialReference;
        var reference=!UsesProtectedPassword?ServerKeyReference.Text:
            !string.IsNullOrEmpty(ServerPassword.Password)
                ?(UsesSshPassword?DesktopFtpCredentialStore.NewSshPasswordReference():DesktopFtpCredentialStore.NewReference())
                :selected?.KeyReference??string.Empty;
        if(UsesProtectedPassword&&string.IsNullOrEmpty(ServerPassword.Password)&&!CanReuseSavedPassword())
            throw new InvalidOperationException("Enter the account password to create a protected credential.");
        var sshPin=UsesSshPassword?ServerProfilePolicy.NormalizeSshHostKeySha256(SshHostKeyPin.Text):null;
        if(UsesSshPassword&&sshPin is null)throw new InvalidOperationException("Verify the SSH host key before testing or saving.");
        var fingerprint = transport == ServerTransportKind.Ftps
            ? ServerProfilePolicy.NormalizeFtpsCertificateSha256(FtpsCertificatePin.Text) : null;
        var automaticPin = fingerprint is not null &&
            ((selected is { FtpsCertificateAutoPinned: true } && MatchesSavedConnection(selected) &&
              string.Equals(selected.FtpsCertificateSha256, fingerprint, StringComparison.OrdinalIgnoreCase)) ||
             (_automaticallyVerifiedFtpsDraft is { } verified && MatchesSavedConnection(verified) &&
              string.Equals(verified.FtpsCertificateSha256, fingerprint, StringComparison.OrdinalIgnoreCase)));
        return ServerProfilePolicy.Create(selected?.Id ?? Guid.NewGuid().ToString("N"),
            ServerName.Text, ServerHost.Text, port, ServerUsername.Text, selected?.RemoteRoot ?? "/", reference, transport,
            selected?.PathMappings,
            fingerprint, automaticPin,authentication,sshPin);
    }

    private bool BeginServerOperation()
    {
        if (_serverFormBusy || _deployment.IsExecuting || _gitMutationInProgress || ViewModel.IsBusy || _deployment.Queue.Items.Count>0) return false;
        _serverFormBusy = true;
        ServerEditor.IsEnabled = false;
        ServersList.IsEnabled = false;
        DeployButton.IsEnabled = false;
        ShowError(string.Empty);
        return true;
    }

    private void EndServerOperation()
    {
        _serverFormBusy = false;
        ServerEditor.IsEnabled = true;
        ServersList.IsEnabled = true;
        RefreshDeploymentSurface();
    }

    private async Task PersistServerDraftAsync(ServerProfile draft, string password, string successMessage)
    {
        var previousReference = _deployment.Servers.SelectedConnection?.KeyReference;
        bool newCredential=false;
        if(UsesProtectedPasswordFor(draft))
        {
            if(!string.IsNullOrEmpty(password))
            {
                await _ftpCredentials.SaveAsync(draft,password,CancellationToken.None);
                newCredential=true;
            }
            else _=await _ftpCredentials.ResolveAsync(draft,CancellationToken.None);
        }
        try { await _deployment.Servers.SaveAsync(draft,CancellationToken.None); }
        catch
        {
            // A profile may have been written before a reload failed: never delete a
            // credential unless the current persisted profile list proves it is unused.
            if(newCredential)
            {
                try
                {
                    var store=((App)Application.Current).Services.GetRequiredService<IServerProfileStore>();
                    if(!(await store.LoadAsync(CancellationToken.None)).Any(p=>p.KeyReference==draft.KeyReference))
                        _ftpCredentials.Delete(draft.KeyReference);
                }
                catch { /* Retain the protected file rather than risk breaking a saved profile. */ }
            }
            throw;
        }
        ClearBaselineInput();
        PopulateServerEditor(_deployment.Servers.SelectedConnection);
        ServerConnectionStatus.Text = successMessage;
        if (previousReference is not null && previousReference != draft.KeyReference &&
            !_deployment.Servers.Connections.Any(profile => profile.KeyReference == previousReference))
        {
            try { _ftpCredentials.Delete(previousReference); }
            catch (IOException) { ServerConnectionStatus.Text += " An unused encrypted credential could not be removed."; }
            catch (UnauthorizedAccessException) { ServerConnectionStatus.Text += " An unused encrypted credential could not be removed."; }
        }
    }

    private async void ServerSave_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginServerOperation()) return;
        try
        {
            await RefreshSavedCertificateBeforeEditingAsync();
            if(!await EnsureSshHostKeyAsync())return;
            var draft = ReadServerDraft();
            if (!await ConfirmNewFtpsPinAsync(draft)) return;
            if(_deployment.Servers.SelectedConnection is { } current &&
                !ServerProfilePolicy.HasSameConnection(current,draft.Host,draft.Port,draft.Username,draft.Transport))
            {
                var linked=(await _projects.LoadAsync(CancellationToken.None)).Count(project=>project.TargetId==current.Id);
                if(linked>0)
                {
                    var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="Change shared host connection?",
                        Content=$"{linked} project(s) use this connection. Their saved paths are retained, but deployment is blocked until each destination is explicitly verified again.",
                        PrimaryButtonText="Change connection",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
                    if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return;
                }
            }
            await PersistServerDraftAsync(draft, ServerPassword.Password,
                !UsesProtectedPasswordFor(draft)
                    ? "Profile saved. Test Connection verifies the account. Set the destination in Project settings."
                    : "Connection and protected password saved. You do not need to type the password again. Test Connection checks the account root; set project paths in Project settings.");
        }
        catch (Exception ex) { ServerConnectionStatus.Text = "Profile was not saved or could not be reloaded."; ShowError(ex.Message); }
        finally { EndServerOperation(); }
    }

    private async void ServerDelete_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginServerOperation()) return;
        try
        {
            var selected = _deployment.Servers.SelectedConnection;
            if(selected is null)throw new InvalidOperationException("Select a host connection.");
            var linked=(await _projects.LoadAsync(CancellationToken.None)).Count(project=>project.TargetId==selected.Id);
            var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="Remove saved host connection?",
                Content=$"{selected.DisplayName} • {selected.Host}:{selected.Port}\n{linked} project(s) use this connection. Their destination settings and history remain saved, but transfers are blocked until a connection is selected again. No remote files are deleted.",
                PrimaryButtonText="Remove connection",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary||_deployment.Servers.SelectedConnection!=selected)return;
            await _deployment.Servers.DeleteSelectedAsync(CancellationToken.None);
            ClearBaselineInput();
            if (selected is not null && !_deployment.Servers.Connections.Any(p => p.KeyReference == selected.KeyReference))
                _ftpCredentials.Delete(selected.KeyReference);
            PopulateServerEditor(_deployment.Servers.SelectedConnection);
            ServerConnectionStatus.Text = _deployment.Servers.StatusMessage ?? "Profile removed.";
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndServerOperation(); }
    }

    private async void ServerTest_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginServerOperation()) return;
        IDisposable? temporary = null;
        try
        {
            await RefreshSavedCertificateBeforeEditingAsync();
            if(!await EnsureSshHostKeyAsync())return;
            var draft = ReadServerDraft();
            if (draft.Transport == ServerTransportKind.Ftps && draft.FtpsCertificateSha256 is null &&
                _deployment.Servers.SelectedConnection is { FtpsCertificateSha256: not null } saved && MatchesSavedConnection(saved))
            {
                ServerConnectionStatus.Text = "Save target to deliberately reset the previous certificate before testing again.";
                return;
            }
            if (!await ConfirmNewFtpsPinAsync(draft)) return;
            if (draft.Transport == ServerTransportKind.Ftp)
            {
                var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = "Test unencrypted FTP?", Content = "Plain FTP transmits the account password without TLS. Prefer FTPS when available.", PrimaryButtonText = "Test FTP", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            }
            var password = ServerPassword.Password;
            if (UsesProtectedPasswordFor(draft) && !string.IsNullOrEmpty(password))
                temporary = _ftpCredentials.UseTemporary(draft, password);
            ServerConnectionStatus.Text = $"Testing {draft.Transport} connection to {draft.Host}:{draft.Port}...";
            try
            {
                await _deployment.Servers.TestDraftConnectionAsync(draft with {RemoteRoot="/",PathMappings=null}, CancellationToken.None);
                ServerConnectionStatus.Text = _deployment.Servers.StatusMessage ?? "Connection succeeded.";
                // A direct deployment may have automatically pinned the exact saved
                // target since this editor was populated.
                if (draft.Transport == ServerTransportKind.Ftps && draft.FtpsCertificateSha256 is null &&
                    _deployment.Servers.SelectedConnection is { } selected && selected.Id == draft.Id && MatchesSavedConnection(selected))
                {
                    await _deployment.Servers.LoadAsync(CancellationToken.None);
                    if (_deployment.Servers.SelectedConnection is { FtpsCertificateSha256: { } latestPin } latest &&
                        latest.Id == draft.Id && MatchesSavedConnection(latest))
                    {
                        FtpsCertificatePin.Text = latestPin;
                        ServerConnectionStatus.Text = "FTPS connection succeeded using the saved server certificate.";
                    }
                }
            }
            catch (FtpsCertificateRejectedException ex) when (draft.FtpsCertificateSha256 is null && ex.Candidate is { CanAutoPin: true })
            {
                var certificate = ex.Candidate!;
                if (draft.Transport != ServerTransportKind.Ftps ||
                    !string.Equals(certificate.Host, draft.Host, StringComparison.OrdinalIgnoreCase) || certificate.Port != draft.Port)
                    throw;
                // Only an otherwise normally trusted, currently valid certificate
                // with a hostname mismatch is eligible. The first handshake refused
                // it; retry now using this exact leaf and never trust a replacement.
                var confirmedDraft = draft with { FtpsCertificateSha256 = certificate.Sha256, FtpsCertificateAutoPinned = true };
                ServerConnectionStatus.Text = $"Verifying the first server certificate for {draft.Host}:{draft.Port}...";
                await _deployment.Servers.TestDraftConnectionAsync(confirmedDraft with {RemoteRoot="/",PathMappings=null}, CancellationToken.None);
                await RememberAutomaticFtpsPinAsync(draft, certificate.Sha256);
            }
        }
        catch (Exception ex)
        {
            ServerConnectionStatus.Text = ex.Message;
            ShowError(ex.Message);
        }
        finally { temporary?.Dispose(); EndServerOperation(); }
    }

    private async Task LoadCommandsAsync()
    {
        try
        {
            _commands.SetRepository(ViewModel.RepositoryPath);
            UpdateCommandProjectHint();
            await _commands.LoadAsync(CancellationToken.None);
            RefreshCommandsSurface();
        }
        catch(Exception ex){ShowError(ex.Message);}
    }
    private void RefreshCommandsSurface()
    {
        var selected = _commands.SelectedCommand;
        CommandsList.ItemsSource = null;
        CommandsList.ItemsSource = _commands.Commands;
        CommandsList.SelectedItem = selected;
    }
    private void UpdateCommandProjectHint()
    {
        CommandProjectHint.Text = ViewModel.RepositoryPath is {} root
            ? "Current project: " + root
            : "No project open. Open a project or explicitly choose Global.";
    }
    private SavedCommand? _commandEditorOriginal;
    private string? _commandEditorDisplay;
    // WinUI may normalize newline sequences when assigning TextBox.Text. Preserve
    // the exact stored original when the displayed text has not been edited.
    private string GetCommandEditorSource() =>
        _commands.SelectedCommand is { } selected && selected == _commandEditorOriginal &&
        string.Equals(CommandText.Text, _commandEditorDisplay, StringComparison.Ordinal)
            ? selected.CommandText : CommandText.Text;

    private void CommandsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _commands.SelectedCommand = CommandsList.SelectedItem as SavedCommand;
        _commandEditorOriginal=null; _commandEditorDisplay=null;
        if (_commands.SelectedCommand is not { } c) return;
        CommandName.Text=c.Name; CommandText.Text=c.CommandText;
        _commandEditorOriginal=c; _commandEditorDisplay=CommandText.Text;
        CommandWorkingDirectory.Text=c.WorkingDirectoryOverride ?? string.Empty;
        CommandGlobal.IsChecked = c.ProjectRepositoryPath is null;
    }
    private async void CommandSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var script=GetCommandEditorSource();
            if(string.IsNullOrWhiteSpace(CommandName.Text)||string.IsNullOrWhiteSpace(script))
                throw new InvalidOperationException("Command name and command text are required.");
            if (!TerminalViewModel.TryPrepareSavedCommand(script, out _))
                throw new InvalidOperationException(TerminalViewModel.InvalidSavedCommandMessage);
            string? scope = CommandGlobal.IsChecked == true ? null : (ViewModel.RepositoryPath
                ?? throw new InvalidOperationException("Open a project or explicitly select Global command."));
            // The form is bound to the current project; an old form must never save into the next project.
            if(!string.Equals(_commands.RepositoryPath,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Project changed. Reopen Saved commands.");
            var id=_commands.SelectedCommand?.Id ?? Guid.NewGuid().ToString("N");
            await _commands.SaveAsync(new SavedCommand(id,CommandName.Text.Trim(),script,
                string.IsNullOrWhiteSpace(CommandWorkingDirectory.Text)?null:CommandWorkingDirectory.Text.Trim(),scope),CancellationToken.None);
            RefreshCommandsSurface();
            InvalidateTerminalShortcutList();
        }
        catch(Exception ex){ShowError(ex.Message);}
    }
    private void ClearCommandEditor()
    {
        _commands.SelectedCommand=null;
        _commandEditorOriginal=null; _commandEditorDisplay=null;
        CommandsList.SelectedItem=null;
        CommandName.Text=CommandText.Text=CommandWorkingDirectory.Text=string.Empty;
        CommandGlobal.IsChecked = false;
        UpdateCommandProjectHint();
    }
    private void CommandNew_Click(object sender,RoutedEventArgs e)=>ClearCommandEditor();
    private void ResetCommandProjectSurface()
    {
        _commands.SetRepository(ViewModel.RepositoryPath);
        CommandsList.ItemsSource=Array.Empty<SavedCommand>();
        ClearCommandEditor();
        InvalidateTerminalShortcutList();
    }
    private async void CommandDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_commands.SelectedCommand is not { } command) return;
        try
        {
            var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = "Delete saved command?",
                Content = command.Name, PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || _commands.SelectedCommand != command) return;
            await _commands.DeleteSelectedAsync(CancellationToken.None);
            CommandNew_Click(sender, e);
            RefreshCommandsSurface();
            InvalidateTerminalShortcutList();
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }
    private async void CommandRun_Click(object sender,RoutedEventArgs e) => await RunCommandFromLibraryAsync();

    private void ChangesList_SelectionChanged(object sender,SelectionChangedEventArgs e){if(!ViewModel.IsBusy&&ChangesList.SelectedItem is ChangedPathRow { IsFolder: false } row && row.Files.FirstOrDefault() is ChangeItemViewModel item)_=ViewModel.LoadDiffAsync(item,CancellationToken.None);}
    private void ReviewStateComboBox_Loaded(object sender,RoutedEventArgs e){if(sender is ComboBox comboBox&&comboBox.DataContext is ChangeItemViewModel item)comboBox.SelectedIndex=(int)item.ReviewState;}
    private void ReviewStateComboBox_SelectionChanged(object sender,SelectionChangedEventArgs e){if(sender is ComboBox comboBox&&comboBox.DataContext is ChangeItemViewModel item&&comboBox.SelectedIndex>=0)item.ReviewState=(ReviewState)comboBox.SelectedIndex;}
    private void ViewModel_PropertyChanged(object? sender,PropertyChangedEventArgs e){if(e.PropertyName==nameof(RepositoryWorkspaceViewModel.ReviewMode)) UpdateChangesModeSurface();if(e.PropertyName is nameof(RepositoryWorkspaceViewModel.IsBusy) or nameof(RepositoryWorkspaceViewModel.BranchName) or nameof(RepositoryWorkspaceViewModel.RepositoryPath)) UpdateHistoryRefActions();if(e.PropertyName==nameof(RepositoryWorkspaceViewModel.HistoryRefStatus))RefreshQuickProjectSurface();if(e.PropertyName==nameof(RepositoryWorkspaceViewModel.SelectedSection)){UpdateSectionSurface();return;}if(e.PropertyName is nameof(RepositoryWorkspaceViewModel.RepositoryPath) or nameof(RepositoryWorkspaceViewModel.HeadSha) or nameof(RepositoryWorkspaceViewModel.BranchName) or nameof(RepositoryWorkspaceViewModel.HistoryRef)) ResetHistorySelection();if(e.PropertyName==nameof(RepositoryWorkspaceViewModel.RepositoryPath)){ResetProjectDeploymentSurface();ResetMergeViews();_collapsedHistoryBranches.Clear();QueueHistoryBranchRefresh();ResetCommandProjectSurface();ClearBaselineInput();ResetProjectFiles();if(ViewModel.SelectedSection==WorkspaceSection.ProjectFiles) LoadProjectFiles();}if(e.PropertyName==nameof(RepositoryWorkspaceViewModel.ErrorMessage))ShowError(ViewModel.ErrorMessage??string.Empty);}
    private void ClearBaselineInput()
    {
        if (BaseRefTextBox is null || DeploymentBaselineStatus is null) return;
        _pendingTargetFingerprint = null;
        ChangesBaselineExpander.IsExpanded = false;
        BaseRefTextBox.Text = string.Empty;
        DeploymentBaselineStatus.Text = "Load the baseline for the current repository and server.";
    }
    private void ShowError(string message){ErrorInfoBar.Message=message;ErrorInfoBar.IsOpen=!string.IsNullOrWhiteSpace(message);}
}
