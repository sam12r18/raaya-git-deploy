using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly JsonDesktopProjectCatalog _projects = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RaayaGitDeploy","projects.json"));
    private DesktopProjectEntry? _currentProject;
    private readonly DesktopProjectIconStore _projectIcons = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaayaGitDeploy", "project-icons"));
    private DispatcherTimer? _quickNoticeTimer;

    private bool CanOpenProject()
    {
        if(_projectInitializing||HistorySelectionBusy||_deployClickInProgress)return false;
        if(_deployment.Queue.Items.Count>0)
        {
            ShowError("The advanced deployment queue has pending files. Complete or clear it before switching projects.");
            return false;
        }
        return true;
    }

    private async Task RefreshProjectsAsync()
    {
        try{
            var saved=await _projects.LoadAsync(CancellationToken.None);
            ProjectsList.ItemsSource=saved;
            ProjectsEmptyText.Visibility=saved.Count==0?Visibility.Visible:Visibility.Collapsed;
        }catch(Exception ex){ShowError(ex.Message);}
    }

    private async Task LoadProjectExclusionsAsync(string root)
    {
        var entry=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
        if(!string.Equals(ViewModel.RepositoryPath,root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Project changed while loading exclusions.");
        _deployment.ConfigureProjectExclusions(entry?.ExclusionRules()??[]);
    }

    private async Task RememberCurrentProjectAsync(bool openWorkspace)
    {
        var path=RequiredRepository();
        try
        {
            await _projects.RememberAsync(path,CancellationToken.None);
            await ReadQuickGitStatusAsync();
            await LoadProjectExclusionsAsync(path);
            await RefreshProjectsAsync();
            await _deployment.LoadServersAsync(CancellationToken.None);
            _deployment.Servers.SelectedProfile=QuickTarget(); // never inherit another project's destination
        }
        finally
        {
            _projectInitializing=false;
            RefreshDeploymentSurface();
        }
        await RefreshProjectHeaderIconAsync();
        await LoadProjectHistoryAsync();
        if(openWorkspace)NavigateToSection(WorkspaceSection.Commits);
        RefreshQuickProjectSurface();
    }

    private bool _openingProjectCard;
    private bool _projectSettingsDialogOpen;

    private void ProjectCard_PointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Border { Tag: Brush hover } card) card.Background = hover;
    }

    private void ProjectCard_PointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Border card) card.ClearValue(Border.BackgroundProperty);
    }

    private void ProjectCard_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        // Recycled containers must not carry a previous row's hover fill.
        if (sender is Border card) card.ClearValue(Border.BackgroundProperty);
    }

    private async Task<bool> OpenProjectCardAsync(DesktopProjectEntry project, bool openWorkspace)
    {
        if (_openingProjectCard || _projectSettingsDialogOpen || _projectInitializing || HistorySelectionBusy || _deployClickInProgress) return false;
        var sameProject = string.Equals(ViewModel.RepositoryPath, project.RepositoryPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_currentProject?.RepositoryPath, project.RepositoryPath, StringComparison.OrdinalIgnoreCase);
        if (!sameProject && !CanOpenProject()) return false;
        _openingProjectCard = true;
        try
        {
            if (sameProject)
            {
                if (openWorkspace) NavigateToSection(WorkspaceSection.Commits);
                return true;
            }
            var version = _openCoordinator.OpenedVersion;
            await _openCoordinator.OpenSavedRepositoryAsync(project.RepositoryPath, CancellationToken.None);
            if (_openCoordinator.OpenedVersion == version ||
                !string.Equals(ViewModel.RepositoryPath, project.RepositoryPath, StringComparison.OrdinalIgnoreCase)) return false;
            await RememberCurrentProjectAsync(openWorkspace);
            return string.Equals(_currentProject?.RepositoryPath, project.RepositoryPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) { ShowError(ex.Message); return false; }
        finally { _openingProjectCard = false; }
    }

    private async void ProjectCardOpen_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: DesktopProjectEntry project })
            await OpenProjectCardAsync(project, openWorkspace: true);
    }

    private async void ProjectCardSettings_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: DesktopProjectEntry project }) return;
        if (await OpenProjectCardAsync(project, openWorkspace: false) &&
            string.Equals(ViewModel.RepositoryPath, project.RepositoryPath, StringComparison.OrdinalIgnoreCase))
            await ShowProjectSettingsAsync();
    }

    private void BackToProjects_Click(object sender,RoutedEventArgs e)
    {
        if(HistorySelectionBusy||_deployClickInProgress)return;
        NavigateToSection(WorkspaceSection.Projects);
    }

    private void BackToProjectWorkspace_Click(object sender,RoutedEventArgs e)
    {
        if(!HistorySelectionBusy&&ViewModel.RepositoryPath is not null)NavigateToSection(WorkspaceSection.Commits);
    }

    private void QuickLocalChanges_Click(object sender,RoutedEventArgs e)
    {
        if(HistorySelectionBusy||ViewModel.RepositoryPath is null)return;
        NavigateToSection(WorkspaceSection.Changes);
        LocalChanges_Click(sender,e);
    }

    private ServerProfile? QuickTarget()
    {
        if(_currentProject is null||!string.Equals(_currentProject.RepositoryPath,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase))return null;
        return _currentProject.ResolveTarget(_deployment.Servers.Profiles);
    }

    private void RefreshQuickProjectSurface()
    {
        if(QuickTargetStatus is null||QuickGitStatus is null||QuickUploadButton is null||CommitsList is null)return;
        var target=QuickTarget();
        QuickTargetStatus.Text=target is null
            ? "No verified destination for this project. Open Project settings to bind one."
            : $"Target: {target.DisplayName} • {target.Transport} • {target.Host}:{target.Port} • {target.RemoteRoot}"+(_currentProject!.PreviewBeforeUpload?" • Preview on":" • Direct upload")+$" • {_currentProject.ExclusionRules().Count} exclusion rule(s)";
        var git=_currentProject?.GitSummary??"Git status not yet checked.";
        QuickGitStatus.Text=ViewModel.HistoryRefStatus is {} refStatus
            ? $"Browsing {ViewModel.HistoryRef} • {refStatus.Summary} • {ViewModel.LocalChangeCount} checked-out local path(s)"
            : ViewModel.HistoryRef=="HEAD"?$"{git} • {ViewModel.LocalChangeCount} local path(s) • counts from last local Git refs"
            : $"Browsing {ViewModel.HistoryRef} • incoming status unknown • {ViewModel.LocalChangeCount} checked-out local path(s)";
        var selected=CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
        QuickUploadButton.IsEnabled=target is not null&&ViewModel.RepositoryPath is not null&&!HistorySelectionBusy&&selected.Length>0&&ViewModel.HistorySelectionMatches(selected);
        if(QuickCheckHostButton is not null)QuickCheckHostButton.IsEnabled=QuickUploadButton.IsEnabled;
        RefreshPublicationBadges();
        UpdateProjectTestSurface(selected);
    }

    private async Task ReadQuickGitStatusAsync()
    {
        if(ViewModel.RepositoryPath is not { } root)return;
        int? ahead=null,behind=null;
        var runner=((App)Application.Current).Services.GetRequiredService<IGitProcessRunner>();
        var status=await runner.RunAsync(root,["rev-list","--left-right","--count","HEAD...@{upstream}"],CancellationToken.None);
        if(status.ExitCode==0)
        {
            var fields=status.StandardOutput.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length==2&&int.TryParse(fields[0],out var a)&&int.TryParse(fields[1],out var b)){ahead=a;behind=b;}
        }
        await _projects.RememberAsync(root,CancellationToken.None);
        await _projects.RecordBranchAsync(root,ViewModel.BranchName,ahead,behind,CancellationToken.None);
        _currentProject=(await _projects.LoadAsync(CancellationToken.None)).FirstOrDefault(p=>string.Equals(p.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
        RefreshQuickProjectSurface();
    }

    private async void QuickProjectSettings_Click(object sender,RoutedEventArgs e) => await ShowProjectSettingsAsync();

    private async Task ShowProjectSettingsAsync()
    {
        if(_projectSettingsDialogOpen||HistorySelectionBusy||_deployClickInProgress||ViewModel.RepositoryPath is null)return;
        _projectSettingsDialogOpen=true;
        try{
            var root=RequiredRepository();
            await _deployment.LoadServersAsync(CancellationToken.None);
            var choices=_deployment.Servers.Profiles.Select(p=>new UploadTargetOption(p)).ToArray();
            var picker=new ComboBox {Header="Deployment destination",PlaceholderText="Select a server or manage targets",ItemsSource=choices,DisplayMemberPath=nameof(UploadTargetOption.Label),HorizontalAlignment=HorizontalAlignment.Stretch};
            var saved=QuickTarget();
            picker.SelectedItem=choices.FirstOrDefault(x=>ReferenceEquals(x.Profile,saved));
            var preview=new CheckBox {Content="Show deployment preview before every upload",IsChecked=_currentProject?.PreviewBeforeUpload??false};
            var exclusions=new TextBox {Header="Never transfer these project paths",AcceptsReturn=true,MinHeight=95,TextWrapping=TextWrapping.NoWrap,
                PlaceholderText="docs\ntests",Text=string.Join(Environment.NewLine,_currentProject?.ExclusionRules()??[])};
            var iconSelection = new ProjectIconEditor(this, _currentProject?.IconFile);
            var testRules = new TestRuleEditor(_currentProject?.ValidatedTestRules()??[]);
            if((_currentProject?.TestRules?.Count??0)==0)testRules.Panel.IsExpanded=true;
            var content=new StackPanel{Spacing=10};
            content.Children.Add(iconSelection.Panel);
            content.Children.Add(new TextBlock{Text="Bind a destination to this local project. When preview is off, Upload commits transfers ordinary reviewed files directly. Protected/sensitive transfers still require their existing safety review.",TextWrapping=TextWrapping.Wrap});
            content.Children.Add(picker);content.Children.Add(preview);
            content.Children.Add(exclusions);
            content.Children.Add(new TextBlock{Text="One repository-relative file or folder per line, for example docs or tests. Folder rules also exclude descendants, not similarly named folders. These paths are never uploaded, deleted, or compared with the host for this project.",TextWrapping=TextWrapping.Wrap});
            content.Children.Add(testRules.Panel);
            content.Children.Add(new TextBlock{Text="Plain FTP does not encrypt credentials or files. Prefer FTPS or SFTP. Verify the destination and mapped paths before saving.",TextWrapping=TextWrapping.Wrap});
            var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Project settings",Content=new ScrollViewer{Content=content,MaxHeight=460,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},PrimaryButtonText="Save settings",SecondaryButtonText="Manage targets",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=true};
            dialog.PrimaryButtonClick+=(_,args)=>{if(!testRules.ValidateDraft())args.Cancel=true;};
            var result=await dialog.ShowAsync();
            if(result==ContentDialogResult.Secondary){NavigateToSection(WorkspaceSection.Servers);return;}
            if(result!=ContentDialogResult.Primary)return;
            var choice=(picker.SelectedItem as UploadTargetOption)?.Profile;
            if(ViewModel.RepositoryPath!=root||HistorySelectionBusy||(choice is not null&&!_deployment.Servers.Profiles.Contains(choice)))throw new InvalidOperationException("Project or target changed.");
            var rules=ProjectPathExclusions.Normalize(exclusions.Text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Where(line=>!string.IsNullOrWhiteSpace(line)));
            var icon=await iconSelection.SaveAsync();
            if(ViewModel.RepositoryPath!=root||HistorySelectionBusy)throw new InvalidOperationException("Project changed.");
            await _projects.SaveProjectSettingsAsync(root,choice,preview.IsChecked==true,rules,icon,CancellationToken.None,testRules.GetRules());
            _deployment.ConfigureProjectExclusions(rules);
            _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(x=>string.Equals(x.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
            // Binding quick deployment does not replace a populated advanced queue or its target.
            if(_deployment.Queue.Items.Count==0)_deployment.Servers.SelectedProfile=QuickTarget();
            await RefreshProjectHeaderIconAsync();
            RefreshDeploymentSurface();await RefreshProjectsAsync();
            ShowQuickNotice($"Project settings saved. {rules.Count} exclusion rule(s).",false);
        }catch(Exception ex){ShowError(ex.Message);}
        finally{_projectSettingsDialogOpen=false;}
    }

    private async void QuickPush_Click(object sender,RoutedEventArgs e)
    {
        if(!TryBeginGitMutation("Pushing the exact current commit to its configured upstream..."))return;
        try{
            var context=ViewModel.GetHistoryContext();
            var service=((App)Application.Current).Services.GetRequiredService<IGitMutationService>();
            await service.PushCurrentBranchAsync(context.RootPath,context.BranchName,context.HeadSha,CancellationToken.None);
            await ViewModel.RefreshCurrentRepositoryAsync();RefreshGitMutationSurface("Push completed.");
            ShowQuickNotice("Push completed.",false);await ReadQuickGitStatusAsync();
        }catch(Exception ex){ShowError(ex.Message);}
        finally{EndGitMutation();}
    }

    private void ShowQuickNotice(string message,bool error)
    {
        if(QuickResultNotice is null)return;
        QuickResultNotice.Title=error?"Operation incomplete":"Project result";
        QuickResultNotice.Message=message;
        QuickResultNotice.Severity=error?InfoBarSeverity.Warning:InfoBarSeverity.Success;
        QuickResultNotice.IsOpen=true;
        _quickNoticeTimer?.Stop();
        _quickNoticeTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
        _quickNoticeTimer.Tick+=(_,_)=>{QuickResultNotice.IsOpen=false;_quickNoticeTimer.Stop();};
        _quickNoticeTimer.Start();
    }
}
