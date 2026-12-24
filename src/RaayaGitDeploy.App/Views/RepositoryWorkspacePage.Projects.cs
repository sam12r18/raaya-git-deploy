using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    private DispatcherTimer? _quickNoticeTimer;

    private bool CanOpenProject()
    {
        if(HistorySelectionBusy||_deployClickInProgress)return false;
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

    private async Task RememberCurrentProjectAsync(bool openWorkspace)
    {
        var path=RequiredRepository();
        await _projects.RememberAsync(path,CancellationToken.None);
        await ReadQuickGitStatusAsync();
        await RefreshProjectsAsync();
        await _deployment.LoadServersAsync(CancellationToken.None);
        _deployment.Servers.SelectedProfile=QuickTarget(); // never inherit another project's destination
        RefreshDeploymentSurface();
        if(openWorkspace)NavigateToSection(WorkspaceSection.Commits);
        RefreshQuickProjectSurface();
    }

    private async void ProjectsList_ItemClick(object sender,ItemClickEventArgs args)
    {
        if(args.ClickedItem is not DesktopProjectEntry project||!CanOpenProject())return;
        try{
            var version=_openCoordinator.OpenedVersion;
            await _openCoordinator.OpenSavedRepositoryAsync(project.RepositoryPath,CancellationToken.None);
            if(_openCoordinator.OpenedVersion!=version)await RememberCurrentProjectAsync(openWorkspace:true);
        }catch(Exception ex){ShowError(ex.Message);}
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
            : $"Target: {target.DisplayName} • {target.Transport} • {target.Host}:{target.Port} • {target.RemoteRoot}"+(_currentProject!.PreviewBeforeUpload?" • Preview on":" • Direct upload");
        var git=_currentProject?.GitSummary??"Git status not yet checked.";
        QuickGitStatus.Text=ViewModel.HistoryRefStatus is {} refStatus
            ? $"Browsing {ViewModel.HistoryRef} • {refStatus.Summary} • {ViewModel.LocalChangeCount} checked-out local path(s)"
            : ViewModel.HistoryRef=="HEAD"?$"{git} • {ViewModel.LocalChangeCount} local path(s) • counts from last local Git refs"
            : $"Browsing {ViewModel.HistoryRef} • incoming status unknown • {ViewModel.LocalChangeCount} checked-out local path(s)";
        var selected=CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
        QuickUploadButton.IsEnabled=target is not null&&ViewModel.RepositoryPath is not null&&!HistorySelectionBusy&&selected.Length>0&&ViewModel.HistorySelectionMatches(selected);
        if(QuickCheckHostButton is not null)QuickCheckHostButton.IsEnabled=QuickUploadButton.IsEnabled;
        RefreshPublicationBadges();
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

    private async void QuickProjectSettings_Click(object sender,RoutedEventArgs e)
    {
        if(HistorySelectionBusy||ViewModel.RepositoryPath is null)return;
        try{
            var root=RequiredRepository();
            await _deployment.LoadServersAsync(CancellationToken.None);
            var choices=_deployment.Servers.Profiles.Select(p=>new UploadTargetOption(p)).ToArray();
            if(choices.Length==0){NavigateToSection(WorkspaceSection.Servers);return;}
            var picker=new ComboBox {Header="Deployment destination",ItemsSource=choices,DisplayMemberPath=nameof(UploadTargetOption.Label),HorizontalAlignment=HorizontalAlignment.Stretch};
            var saved=QuickTarget();
            picker.SelectedItem=choices.FirstOrDefault(x=>ReferenceEquals(x.Profile,saved));
            var preview=new CheckBox {Content="Show deployment preview before every upload",IsChecked=_currentProject?.PreviewBeforeUpload??false};
            var content=new StackPanel{Spacing=10};
            content.Children.Add(new TextBlock{Text="Bind a destination to this local project. When preview is off, Upload commits transfers ordinary reviewed files directly. Protected/sensitive transfers still require their existing safety review.",TextWrapping=TextWrapping.Wrap});
            content.Children.Add(picker);content.Children.Add(preview);
            content.Children.Add(new TextBlock{Text="Plain FTP does not encrypt credentials or files. Prefer FTPS or SFTP. Verify the destination and mapped paths before saving.",TextWrapping=TextWrapping.Wrap});
            var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Project settings",Content=content,PrimaryButtonText="Save destination",SecondaryButtonText="Manage targets",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=picker.SelectedItem is not null};
            picker.SelectionChanged+=(_,_)=>dialog.IsPrimaryButtonEnabled=picker.SelectedItem is not null;
            var result=await dialog.ShowAsync();
            if(result==ContentDialogResult.Secondary){NavigateToSection(WorkspaceSection.Servers);return;}
            if(result!=ContentDialogResult.Primary||picker.SelectedItem is not UploadTargetOption choice)return;
            if(ViewModel.RepositoryPath!=root||HistorySelectionBusy||!_deployment.Servers.Profiles.Contains(choice.Profile))throw new InvalidOperationException("Project or target changed.");
            await _projects.BindAsync(root,choice.Profile,preview.IsChecked==true,CancellationToken.None);
            _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(x=>string.Equals(x.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
            // Binding quick deployment does not replace a populated advanced queue or its target.
            if(_deployment.Queue.Items.Count==0)_deployment.Servers.SelectedProfile=choice.Profile;
            RefreshDeploymentSurface();await RefreshProjectsAsync();
            ShowQuickNotice("Project destination saved.",false);
        }catch(Exception ex){ShowError(ex.Message);}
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
