using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private sealed record ProjectConnectionOption(ServerProfile Profile)
    {
        public string Label => $"{Profile.DisplayName} • {Profile.Transport} • {Profile.Host}:{Profile.Port}";
    }
    private WorkspaceSection _settingsReturnSection;
    private DesktopProjectEntry? _settingsOriginal;
    private ProjectIconEditor? _settingsIcon;
    private TestRuleEditor? _settingsTests;
    private bool _settingsBusy, _settingsDirty, _settingsPopulating;

    private async Task ShowProjectSettingsAsync()
    {
        if (_projectSettingsOpen || _projectInitializing || HistorySelectionBusy || _deployClickInProgress || ViewModel.RepositoryPath is null) return;
        var root=RequiredRepository();
        _settingsReturnSection=ViewModel.SelectedSection;
        _projectSettingsOpen=true;
        _settingsOriginal=null;
        _settingsIcon=null;_settingsTests=null;
        _settingsDirty=false;
        ProjectSettingsBack.Content="Cancel / Back";
        _settingsPopulating=true;
        ProjectSettingsName.Text=Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        ProjectSettingsDisplayName.PlaceholderText=ProjectSettingsName.Text;
        ProjectSettingsDisplayName.Text=string.Empty;
        ProjectSettingsPath.Text=root;
        ToolTipService.SetToolTip(ProjectSettingsPath,root);
        ProjectSettingsIconHost.Content=null;
        ProjectSettingsTestsHost.Content=null;
        NavigateToSection(WorkspaceSection.ProjectSettings);
        WorkbenchNavigation.IsEnabled=false;
        foreach (var control in ProjectHeaderActions.Children.OfType<Control>()) control.IsEnabled=false;
        SetSettingsBusy(true);
        SetSettingsStatus(InfoBarSeverity.Informational,"Loading settings","Reading the saved project and available targets.");
        try
        {
            await _deployment.LoadServersAsync(CancellationToken.None);
            if (_deployment.Servers.HasError) throw new InvalidOperationException(_deployment.Servers.StatusMessage??"Could not load targets.");
            var entry=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>SameSettingsRoot(p.RepositoryPath,root));
            if (entry is null || !SameSettingsRoot(ViewModel.RepositoryPath,root)) throw new InvalidOperationException("The selected project is no longer available.");
            var choices=_deployment.Servers.Connections.Select(p=>new ProjectConnectionOption(p)).ToArray();
            ProjectSettingsTarget.ItemsSource=choices;
            var target=entry.ResolveTarget(_deployment.Servers.Connections);
            ProjectSettingsTarget.SelectedItem=target is null ? null : choices.FirstOrDefault(x=>x.Profile.Id==target.Id);
            ProjectSettingsRemoteRoot.Text=entry.ProjectRemoteRoot??target?.RemoteRoot??string.Empty;
            ProjectSettingsPathMappings.Text=string.Join(Environment.NewLine,(entry.ProjectPathMappings??target?.PathMappings??[]).Select(rule=>$"{rule.LocalPrefix} => {rule.RemoteDirectory}"));
            ProjectSettingsName.Text=entry.Name;
            ProjectSettingsDisplayName.Text=entry.DisplayName??string.Empty;
            ProjectSettingsPreview.IsChecked=entry.PreviewBeforeUpload;
            ProjectSettingsExclusions.Text=string.Join(Environment.NewLine,entry.ExclusionRules());
            _settingsIcon=new ProjectIconEditor(this,entry.IconFile,MarkSettingsEdited);
            _settingsTests=new TestRuleEditor(entry.ValidatedTestRules(),MarkSettingsEdited);
            ProjectSettingsIconHost.Content=_settingsIcon.Panel;
            ProjectSettingsTestsHost.Content=_settingsTests.Panel;
            _settingsOriginal=entry;
            UpdateSettingsTargetHint();
            SetSettingsStatus(InfoBarSeverity.Informational,"Ready to edit","Choose a destination or change project settings, then select Save settings.");
        }
        catch(Exception ex)
        {
            SetSettingsStatus(InfoBarSeverity.Error,"Could not load settings",ex.Message);
        }
        finally
        {
            _settingsPopulating=false;
            SetSettingsBusy(false);
        }
    }

    private static bool SameSettingsRoot(string? left,string? right)=>string.Equals(left,right,StringComparison.OrdinalIgnoreCase);
    private void SetSettingsBusy(bool busy)
    {
        _settingsBusy=busy;
        ProjectSettingsColumns.IsHitTestVisible=!busy;
        ProjectSettingsTarget.IsEnabled=ProjectSettingsRemoteRoot.IsEnabled=ProjectSettingsPathMappings.IsEnabled=ProjectSettingsPreview.IsEnabled=ProjectSettingsExclusions.IsEnabled=
            ProjectSettingsDisplayName.IsEnabled=ProjectSettingsResetName.IsEnabled=!busy&&_settingsOriginal is not null;
        ProjectSettingsIconHost.IsEnabled=ProjectSettingsTestsHost.IsEnabled=!busy&&_settingsOriginal is not null;
        ProjectSettingsBrowseRemoteRoot.IsEnabled=ProjectSettingsBrowseMapping.IsEnabled=!busy&&_settingsOriginal is not null&&ProjectSettingsTarget.SelectedItem is ProjectConnectionOption;
        ProjectSettingsManageTargets.IsEnabled=!busy;
        ProjectSettingsBack.IsEnabled=!busy;
        ProjectSettingsSave.IsEnabled=!busy&&_settingsOriginal is not null;
        ProjectSettingsProgress.IsActive=busy;
        ProjectSettingsProgress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
    }

    private void SetSettingsStatus(InfoBarSeverity severity,string title,string message)
    {
        ProjectSettingsStatus.Severity=severity;
        ProjectSettingsStatus.Title=title;
        ProjectSettingsStatus.Message=message;
        ProjectSettingsStatus.IsOpen=true;
    }

    private void MarkSettingsEdited()
    {
        if (!_projectSettingsOpen || _settingsPopulating || _settingsBusy) return;
        _settingsDirty=true;
        ProjectSettingsBack.Content="Cancel / Back";
        SetSettingsStatus(InfoBarSeverity.Informational,"Unsaved settings","Select Save settings to keep your changes.");
    }
    private void ProjectSettingsTarget_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!_projectSettingsOpen) return;
        if(!_settingsPopulating && ProjectSettingsTarget.SelectedItem is ProjectConnectionOption option && option.Profile.Id!=_settingsOriginal?.TargetId)
        {
            ProjectSettingsRemoteRoot.Text=string.Empty;
            ProjectSettingsPathMappings.Text=string.Empty;
        }
        UpdateSettingsTargetHint();
        ProjectSettingsBrowseRemoteRoot.IsEnabled=ProjectSettingsBrowseMapping.IsEnabled=!_settingsBusy&&_settingsOriginal is not null&&ProjectSettingsTarget.SelectedItem is ProjectConnectionOption;
        MarkSettingsEdited();
    }
    private void ProjectSettingsDestination_Changed(object sender,TextChangedEventArgs e)
    {
        if(ProjectSettingsTargetHint is null || ProjectSettingsRemoteRoot is null || ProjectSettingsPathMappings is null) return;
        UpdateSettingsTargetHint();
        MarkSettingsEdited();
    }

    private ServerProfile ReadProjectDestination(ServerProfile connection) =>
        DesktopProjectEntry.WithProjectDestination(connection, ProjectSettingsRemoteRoot.Text,
            DeploymentPathMappings.Parse(ProjectSettingsPathMappings.Text,ProjectSettingsRemoteRoot.Text));

    private void ProjectSettingsDisplayName_Changed(object sender,TextChangedEventArgs e)=>MarkSettingsEdited();
    private void ProjectSettingsResetName_Click(object sender,RoutedEventArgs e)
    {
        if(!_settingsBusy && _settingsOriginal is not null) ProjectSettingsDisplayName.Text=string.Empty;
    }
    private void ProjectSettingsPreview_Changed(object sender,RoutedEventArgs e)=>MarkSettingsEdited();
    private void ProjectSettingsExclusions_Changed(object sender,TextChangedEventArgs e)=>MarkSettingsEdited();
    private void UpdateSettingsTargetHint()
    {
        if(ProjectSettingsTargetHint is null || ProjectSettingsRemoteRoot is null || ProjectSettingsPathMappings is null) return;
        if(ProjectSettingsTarget.SelectedItem is not ProjectConnectionOption option)
        {
            ProjectSettingsTargetHint.Text=_settingsOriginal?.TargetId is null ?
                "Choose a saved connection and enter the project's remote root." :
                "No verified destination. The previous binding is retained but unavailable; choose a connection and explicitly verify its paths to rebind.";
            return;
        }
        try
        {
            var target=ReadProjectDestination(option.Profile);
            ProjectSettingsTargetHint.Text=$"Effective destination: {option.Label} • {target.RemoteRoot} • {target.PathMappings?.Count??0} mapping(s)";
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException)
        { ProjectSettingsTargetHint.Text="Destination not valid: "+ex.Message; }
    }

    private void ProjectSettingsColumns_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(ProjectSettingsRulesPane is null || ProjectSettingsColumns is null) return;
        var narrow=e.NewSize.Width<720;
        Grid.SetColumn(ProjectSettingsRulesPane,narrow?0:1);
        Grid.SetRow(ProjectSettingsRulesPane,narrow?1:0);
        ProjectSettingsColumns.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1,GridUnitType.Star);
    }

    private async void ProjectSettingsSave_Click(object sender,RoutedEventArgs e)
    {
        if (_settingsBusy || _settingsOriginal is not {} original || _settingsIcon is not {} iconEditor || _settingsTests is not {} testEditor) return;
        var root=original.RepositoryPath;
        if (!SameSettingsRoot(ViewModel.RepositoryPath,root) || HistorySelectionBusy || _deployClickInProgress)
        {
            SetSettingsStatus(InfoBarSeverity.Error,"Settings not saved","The project or operation changed. Wait for the operation or reopen the intended project.");
            return;
        }
        var written=false;
        SetSettingsBusy(true);
        SetSettingsStatus(InfoBarSeverity.Informational,"Saving settings","Validating the project settings before saving.");
        try
        {
            if (!testEditor.ValidateDraft(out var ruleError))
                throw new InvalidOperationException("Test rules: "+ruleError);
            var testRules=testEditor.GetRules();
            var displayName=ProjectSettingsDisplayName.Text;
            _=DesktopProjectEntry.NormalizeDisplayName(displayName);
            var connection=(ProjectSettingsTarget.SelectedItem as ProjectConnectionOption)?.Profile;
            if (connection is not null && !_deployment.Servers.Connections.Contains(connection))
                throw new InvalidOperationException("The chosen connection changed. Reopen Project settings and choose the intended connection.");
            if(connection is null && (!string.Equals(ProjectSettingsRemoteRoot.Text.Trim(),original.ProjectRemoteRoot??string.Empty,StringComparison.Ordinal) ||
                !string.Equals(ProjectSettingsPathMappings.Text.Trim(),string.Join(Environment.NewLine,(original.ProjectPathMappings??[]).Select(rule=>$"{rule.LocalPrefix} => {rule.RemoteDirectory}")).Trim(),StringComparison.Ordinal)))
                throw new InvalidOperationException("Choose a connection before changing project folders.");
            var choice=connection is null?null:ReadProjectDestination(connection);
            if(_deployment.Queue.Items.Count>0 && choice is not null && (choice.Id!=original.TargetId || ServerTargetIdentity.Fingerprint(choice)!=original.TargetFingerprint))
                throw new InvalidOperationException("Complete or clear the deployment queue before changing its project destination.");
            var rules=ProjectPathExclusions.Normalize(ProjectSettingsExclusions.Text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries).Where(line=>!string.IsNullOrWhiteSpace(line)));
            var preview=ProjectSettingsPreview.IsChecked==true;
            var icon=await iconEditor.SaveAsync();
            if (!SameSettingsRoot(ViewModel.RepositoryPath,root) || HistorySelectionBusy || _deployClickInProgress)
                throw new InvalidOperationException("Project changed while saving. Reopen the intended project.");
            await _projects.SaveProjectSettingsAsync(root,choice,preview,rules,icon,CancellationToken.None,testRules,displayName);
            written=true;
            var saved=(await _projects.LoadAsync(CancellationToken.None)).Single(x=>SameSettingsRoot(x.RepositoryPath,root));
            VerifySavedProjectSettings(saved,original,choice,preview,rules,icon,testRules,displayName);
            _settingsOriginal=saved;
            ProjectSettingsName.Text=saved.Name;
            _settingsPopulating=true;
            try{ProjectSettingsDisplayName.Text=saved.DisplayName??string.Empty;}
            finally{_settingsPopulating=false;}
            _currentProject=saved;
            _deployment.ConfigureProjectExclusions(rules);
            // Preserve a populated advanced queue and its active destination.
            ConfigureCurrentProjectDestination();
            await RefreshProjectHeaderIconAsync();
            RefreshDeploymentSurface();
            await RefreshProjectsAsync();
            _settingsDirty=false;
            ProjectSettingsBack.Content="Back";
            SetSettingsStatus(InfoBarSeverity.Success,"Settings saved and verified",
                $"Saved {rules.Count} exclusion rule(s) and {testRules.Count} test rule(s). "+
                (choice is not null?$"Destination: {choice.DisplayName}.":"No destination change.")+" No files were uploaded.");
        }
        catch(Exception ex)
        {
            _settingsDirty=true;
            SetSettingsStatus(InfoBarSeverity.Error,written?"Settings write completed; verification or refresh failed":"Settings not saved",ex.Message);
        }
        finally{SetSettingsBusy(false);}
    }

    private static void VerifySavedProjectSettings(DesktopProjectEntry saved, DesktopProjectEntry original, ServerProfile? choice,
        bool preview,IReadOnlyList<string> rules,string? icon,IReadOnlyList<ProjectTestRule> testRules,string? displayName)
    {
        if (!saved.MatchesProjectSettings(original,choice,preview,rules,icon,testRules,displayName))
            throw new InvalidOperationException("The reloaded catalog does not match your selected settings. Close and reopen the project to inspect the saved values.");
    }

    private void ProjectSettingsCancel_Click(object sender,RoutedEventArgs e)
    {
        if (!_settingsBusy) ExitProjectSettings(_settingsReturnSection);
    }

    private async void ProjectSettingsManageTargets_Click(object sender,RoutedEventArgs e)
    {
        if (_settingsBusy) return;
        if (_settingsDirty)
        {
            var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="Discard unsaved settings?",Content="Manage targets opens a separate screen. Save your changes first or discard the current draft.",PrimaryButtonText="Discard and open targets",CloseButtonText="Keep editing",DefaultButton=ContentDialogButton.Close};
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return;
        }
        if (!_settingsBusy) ExitProjectSettings(WorkspaceSection.Servers);
    }

    private void ExitProjectSettings(WorkspaceSection destination)
    {
        _projectSettingsOpen=false;
        _settingsOriginal=null;_settingsIcon=null;_settingsTests=null;_settingsDirty=false;
        ProjectSettingsIconHost.Content=null;ProjectSettingsTestsHost.Content=null;
        WorkbenchNavigation.IsEnabled=true;
        foreach (var control in ProjectHeaderActions.Children.OfType<Control>()) control.IsEnabled=true;
        NavigateToSection(destination);
    }
}
