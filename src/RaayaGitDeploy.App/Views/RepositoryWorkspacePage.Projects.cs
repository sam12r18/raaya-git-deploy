using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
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
        if(_projectSettingsOpen||_projectInitializing||HistorySelectionBusy||_deployClickInProgress)return false;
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
            var groups=saved.GroupBy(p=>p.GroupName??string.Empty,StringComparer.OrdinalIgnoreCase)
                .OrderBy(g=>g.Key.Length==0).ThenBy(g=>g.Key,StringComparer.CurrentCultureIgnoreCase)
                .Select(g=>new ProjectListGroup(g.Key.Length==0?"Ungrouped":g.Key,g.ToArray())).ToArray();
            ((CollectionViewSource)ProjectsWorkspace.Resources["GroupedProjectsSource"]).Source=groups;
            ProjectsEmptyText.Visibility=saved.Count==0?Visibility.Visible:Visibility.Collapsed;
            ManageProjectGroupsButton.IsEnabled=saved.Count>0&&!_projectGroupsOpen;
        }catch(Exception ex){ShowError(ex.Message);}
    }

    private bool _projectGroupsOpen;
    public sealed record ProjectListGroup(string Name,DesktopProjectEntry[] Items)
    {
        public string CountLabel=>$"{Items.Length} project{(Items.Length==1?"":"s")}";
    }
    private sealed record ProjectGroupChoice(string Label,string? Name,bool IsNew=false)
    {
        public override string ToString()=>Label;
    }

    private async void ManageProjectGroups_Click(object sender,RoutedEventArgs args)
    {
        if(_projectGroupsOpen || _openingProjectCard || _projectInitializing || _projectSettingsOpen) return;
        _projectGroupsOpen=true;
        ManageProjectGroupsButton.IsEnabled=false;
        try
        {
            var saved=await _projects.LoadAsync(CancellationToken.None);
            if(saved.Count==0)return;
            var root=new StackPanel{Spacing=8};
            root.Children.Add(new TextBlock{Text="Select one or more projects, then choose the group to move them into. Only local organization changes.",TextWrapping=TextWrapping.Wrap});
            var selectedCount=new TextBlock{Text="0 selected",FontWeight=Microsoft.UI.Text.FontWeights.SemiBold};
            root.Children.Add(selectedCount);
            var checks=new Dictionary<CheckBox,string>();
            var checkPanel=new StackPanel{Spacing=4};
            var list=new ScrollViewer{Content=checkPanel,MaxHeight=Math.Max(120,Math.Min(360,XamlRoot.Size.Height-375)),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            root.Children.Add(list);
            foreach(var project in saved)
            {
                var label=new StackPanel{Spacing=2};
                label.Children.Add(new TextBlock{Text=project.Name,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
                label.Children.Add(new TextBlock{Text=$"{project.GroupName??"Ungrouped"} · {project.RepositoryPath}",FontSize=12,TextWrapping=TextWrapping.Wrap});
                var check=new CheckBox{Content=label,HorizontalAlignment=HorizontalAlignment.Stretch};
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check,$"{project.Name}, {project.RepositoryPath}");
                checkPanel.Children.Add(check);checks.Add(check,project.RepositoryPath);
            }
            var group=new ComboBox{Header="Move selected projects to",PlaceholderText="Choose a group",HorizontalAlignment=HorizontalAlignment.Stretch};
            group.Items.Add(new ProjectGroupChoice("Remove from group",null));
            foreach(var name in saved.Select(p=>p.GroupName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n=>n,StringComparer.CurrentCultureIgnoreCase))
                group.Items.Add(new ProjectGroupChoice(name,name));
            group.Items.Add(new ProjectGroupChoice("Create a new group…",null,true));
            root.Children.Add(group);
            var newName=new TextBox{Header="New group name",MaxLength=80,Visibility=Visibility.Collapsed};
            root.Children.Add(newName);
            var error=new InfoBar{Severity=InfoBarSeverity.Error,IsClosable=false,IsOpen=false};root.Children.Add(error);
            var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Manage project groups",Content=root,PrimaryButtonText="Apply",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
            void UpdateSelection()
            {
                var count=checks.Keys.Count(c=>c.IsChecked==true);
                selectedCount.Text=$"{count} selected";
                var choice=group.SelectedItem as ProjectGroupChoice;
                newName.Visibility=choice?.IsNew==true?Visibility.Visible:Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled=count>0&&choice is not null&&(!choice.IsNew||!string.IsNullOrWhiteSpace(newName.Text));
                error.IsOpen=false;
            }
            foreach(var check in checks.Keys){check.Checked+=(_,_)=>UpdateSelection();check.Unchecked+=(_,_)=>UpdateSelection();}
            group.SelectionChanged+=(_,_)=>UpdateSelection();newName.TextChanged+=(_,_)=>UpdateSelection();
            dialog.PrimaryButtonClick+=async (_,eventArgs)=>
            {
                var deferral=eventArgs.GetDeferral();
                try
                {
                    var choice=group.SelectedItem as ProjectGroupChoice??throw new InvalidOperationException("Choose a group.");
                    var paths=checks.Where(pair=>pair.Key.IsChecked==true).Select(pair=>pair.Value).ToArray();
                    var name=choice.IsNew?newName.Text:choice.Name;
                    if(choice.IsNew&&string.IsNullOrWhiteSpace(name))throw new ArgumentException("Enter a group name.");
                    await _projects.AssignGroupAsync(paths,name,CancellationToken.None);
                }
                catch(Exception ex){eventArgs.Cancel=true;error.Message=ex.Message;error.IsOpen=true;}
                finally{deferral.Complete();}
            };
            if(await dialog.ShowAsync()==ContentDialogResult.Primary)
            {
                // Refresh the in-memory current entry, without reopening its repository.
                var updated=await _projects.LoadAsync(CancellationToken.None);
                if(_currentProject is { } current)
                    _currentProject=updated.FirstOrDefault(e=>string.Equals(e.RepositoryPath,current.RepositoryPath,StringComparison.OrdinalIgnoreCase))??current;
            }
        }
        catch(Exception ex){ShowError(ex.Message);}
        finally{_projectGroupsOpen=false;await RefreshProjectsAsync();}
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
            await _projects.CaptureLegacyDestinationAsync(path,_deployment.Servers.Connections,CancellationToken.None);
            _currentProject=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,path,StringComparison.OrdinalIgnoreCase));
            ConfigureCurrentProjectDestination();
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
    private bool _projectSettingsOpen;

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
        if (_openingProjectCard || _projectSettingsOpen || _projectInitializing || HistorySelectionBusy || _deployClickInProgress) return false;
        // A previous failed refresh can leave the same path but no valid branch/HEAD.
        // Reopening that row must reload rather than reuse an incomplete workspace.
        var sameProject = ViewModel.HasCompleteRepositoryContext &&
            string.Equals(ViewModel.RepositoryPath, project.RepositoryPath, StringComparison.OrdinalIgnoreCase) &&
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
        if(_projectSettingsOpen||HistorySelectionBusy||_deployClickInProgress)return;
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

    private void ConfigureCurrentProjectDestination() =>
        _deployment.Servers.ConfigureProjectDestination(connections =>
            _currentProject is { } current && string.Equals(current.RepositoryPath,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase)
                ? current.ResolveTarget(connections) : null);

    private ServerProfile? QuickTarget()
    {
        if(_currentProject is null||!string.Equals(_currentProject.RepositoryPath,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase))return null;
        var effective=_deployment.Servers.Profiles.SingleOrDefault();
        return effective is not null && _currentProject.TargetId==effective.Id && _currentProject.TargetFingerprint==ServerTargetIdentity.Fingerprint(effective) ? effective : null;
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
        if(QuickCheckHostButton is not null)QuickCheckHostButton.IsEnabled=target is not null&&ViewModel.RepositoryPath is not null&&!HistorySelectionBusy&&selected.Length>0;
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
