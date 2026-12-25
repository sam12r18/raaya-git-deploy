using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private bool MappingContextIsCurrent(string root,ProjectConnectionOption choice) =>
        _projectSettingsOpen && _settingsOriginal is { } original && SameSettingsRoot(original.RepositoryPath,root) &&
        SameSettingsRoot(ViewModel.RepositoryPath,root) && ReferenceEquals(ProjectSettingsTarget.SelectedItem,choice);

    private async Task<ServerProfile> ReadMappingConnectionAsync(string root,ProjectConnectionOption choice,CancellationToken ct)
    {
        if(!MappingContextIsCurrent(root,choice))throw new InvalidOperationException("The selected project or connection changed.");
        var services=((App)Application.Current).Services;
        var store=services.GetRequiredService<IServerProfileStore>();
        var saved=(await store.LoadAsync(ct)).SingleOrDefault(p=>p.Id==choice.Profile.Id);
        if(saved is null || saved.UsesProjectDestination || saved.KeyReference!=choice.Profile.KeyReference ||
            saved.AuthenticationMode!=choice.Profile.AuthenticationMode ||
            !string.Equals(saved.SshHostKeySha256,choice.Profile.SshHostKeySha256,StringComparison.Ordinal) ||
            !ServerProfilePolicy.HasSameConnection(saved,choice.Profile.Host,choice.Profile.Port,choice.Profile.Username,choice.Profile.Transport) ||
            (!string.Equals(saved.FtpsCertificateSha256,choice.Profile.FtpsCertificateSha256,StringComparison.OrdinalIgnoreCase) &&
              !(choice.Profile.FtpsCertificateSha256 is null && saved.FtpsCertificateAutoPinned && saved.FtpsCertificateSha256 is not null)))
            throw new InvalidOperationException("The saved connection or trust settings changed. Reopen Project settings.");
        if(!MappingContextIsCurrent(root,choice))throw new InvalidOperationException("The selected project or connection changed.");
        // This is a read-only effective connection for browsing the account root,
        // never a persisted server profile or a selected deployment destination.
        return saved with {RemoteRoot="/",PathMappings=null,UsesProjectDestination=true};
    }

    private async Task<IReadOnlyList<string>> BrowseRemoteFoldersAsync(string root,ProjectConnectionOption choice,string path,CancellationToken ct)
    {
        var connection=await ReadMappingConnectionAsync(root,choice,ct);
        var transport=((App)Application.Current).Services.GetRequiredService<IRemoteTransport>();
        if(transport is not IRemoteFolderBrowser browser)throw new NotSupportedException("Verified folder browsing is unavailable for this connection.");
        var directories=await MappingFolderPaths.ListVerifiedRemoteAsync(browser,connection,path,ct);
        _=await ReadMappingConnectionAsync(root,choice,ct);
        return directories;
    }

    private async void BrowseProjectRemoteRoot_Click(object sender,RoutedEventArgs e)
    {
        if(_settingsBusy || _settingsOriginal is not { } entry || ProjectSettingsTarget.SelectedItem is not ProjectConnectionOption choice)return;
        var root=entry.RepositoryPath;
        string? selected=null;
        SetSettingsBusy(true);
        try
        {
            selected=await ShowMappingFolderBrowserAsync("Choose project remote root",choice.Label,"/","/",
                MappingFolderPaths.RemoteChild,MappingFolderPaths.RemoteParent,
                (path,ct)=>BrowseRemoteFoldersAsync(root,choice,path,ct));
            if(selected is not null)
            {
                _=await ReadMappingConnectionAsync(root,choice,CancellationToken.None);
                _=DeploymentPathMappings.RemoteDirectory(selected);
                ProjectSettingsRemoteRoot.Text=selected;
            }
        }
        catch(Exception ex){selected=null;SetSettingsStatus(InfoBarSeverity.Error,"Folder not selected",ex.Message);}
        finally{SetSettingsBusy(false);}
        if(selected is not null)MarkSettingsEdited();
    }

    private async void BrowseProjectMapping_Click(object sender,RoutedEventArgs e)
    {
        if(_settingsBusy || _settingsOriginal is not { } entry || ProjectSettingsTarget.SelectedItem is not ProjectConnectionOption choice)return;
        var root=entry.RepositoryPath;
        var changed=false;
        SetSettingsBusy(true);
        try
        {
            var remoteRoot=DeploymentPathMappings.RemoteDirectory(ProjectSettingsRemoteRoot.Text);
            var originalMappings=ProjectSettingsPathMappings.Text;
            var rules=DeploymentPathMappings.Parse(originalMappings,remoteRoot);
            var local=await ShowMappingFolderBrowserAsync("Choose local project folder",entry.Name,root,root,
                Path.Combine,path=>Directory.GetParent(path)?.FullName??root,
                (path,ct)=>Task.Run(()=>MappingFolderPaths.ListLocal(root,path),ct));
            if(local is null)return;
            var prefix=MappingFolderPaths.LocalPrefix(root,local);
            if(rules.Any(rule=>string.Equals(rule.LocalPrefix,prefix,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This local folder already has a mapping. Edit its existing row manually.");
            var remote=await ShowMappingFolderBrowserAsync("Choose remote destination",choice.Label,remoteRoot,remoteRoot,
                MappingFolderPaths.RemoteChild,MappingFolderPaths.RemoteParent,
                (path,ct)=>BrowseRemoteFoldersAsync(root,choice,path,ct));
            if(remote is null)return;
            _=await ReadMappingConnectionAsync(root,choice,CancellationToken.None);
            if(!MappingContextIsCurrent(root,choice)||ProjectSettingsPathMappings.Text!=originalMappings||
                DeploymentPathMappings.RemoteDirectory(ProjectSettingsRemoteRoot.Text)!=remoteRoot)
                throw new InvalidOperationException("The mapping draft changed. Browse again.");
            if(!MappingFolderPaths.IsRemoteWithin(remoteRoot,remote))
                throw new InvalidOperationException("Select a folder within the project's remote root.");
            _=MappingFolderPaths.LocalPrefix(root,local);
            var next=DeploymentPathMappings.Normalize(rules.Append(new DeploymentPathMapping(prefix,remote)),remoteRoot);
            ProjectSettingsPathMappings.Text=string.Join(Environment.NewLine,next.Select(rule=>$"{rule.LocalPrefix} => {rule.RemoteDirectory}"));
            changed=true;
        }
        catch(Exception ex){SetSettingsStatus(InfoBarSeverity.Error,"Mapping not added",ex.Message);}
        finally{SetSettingsBusy(false);}
        if(changed)MarkSettingsEdited();
    }

    private async Task<string?> ShowMappingFolderBrowserAsync(string title,string scope,string boundary,string initial,
        Func<string,string,string> child,Func<string,string> parent,Func<string,CancellationToken,Task<IReadOnlyList<string>>> list)
    {
        var description=new TextBlock{Text=scope,TextWrapping=TextWrapping.Wrap,FontSize=12};
        var location=new TextBlock{TextWrapping=TextWrapping.Wrap,FontFamily=new Microsoft.UI.Xaml.Media.FontFamily("Consolas")};
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=12};
        var up=new Button{Content="↑ Parent",IsEnabled=false};
        var refresh=new Button{Content="Refresh"};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        actions.Children.Add(up);actions.Children.Add(refresh);
        var rows=new StackPanel{Spacing=3};
        var scroll=new ScrollViewer{Content=rows,Height=280,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var panel=new StackPanel{Spacing=8,MinWidth=320};
        panel.Children.Add(description);panel.Children.Add(location);panel.Children.Add(actions);panel.Children.Add(scroll);panel.Children.Add(status);
        var dialog=new ContentDialog{XamlRoot=XamlRoot,Title=title,Content=panel,PrimaryButtonText="Select current folder",
            CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
        using var lifetime=new CancellationTokenSource();
        var current=initial;
        var verified=false;
        var navigating=false;
        Task pending=Task.CompletedTask;
        async Task Navigate(string destination)
        {
            if(navigating||lifetime.IsCancellationRequested)return;
            navigating=true;verified=false;dialog.IsPrimaryButtonEnabled=false;
            rows.Children.Clear();up.IsEnabled=refresh.IsEnabled=false;
            location.Text=destination;status.Text="Loading folders…";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var folders=await list(destination,timeout.Token);
                if(lifetime.IsCancellationRequested)return;
                current=destination;verified=true;dialog.IsPrimaryButtonEnabled=true;
                foreach(var name in folders.Where(MappingFolderPaths.IsSafeChild).Take(500))
                {
                    var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
                    row.Children.Add(new SymbolIcon(Symbol.Folder));
                    row.Children.Add(new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
                    var button=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left};
                    ToolTipService.SetToolTip(button,name);
                    button.Click+=(_,_)=>{pending=Navigate(child(current,name));};
                    rows.Children.Add(button);
                }
                status.Text=folders.Count==0?"No child folders. You can select this folder.":folders.Count>500?
                    $"Showing first 500 of {folders.Count} folders. Use manual path entry if needed.":$"{folders.Count} folder(s). Select a folder to open it.";
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            catch(OperationCanceledException){status.Text="Folder listing timed out. Refresh or cancel.";}
            catch(UnauthorizedAccessException){status.Text="Folder access denied. Choose another folder or enter the path manually.";}
            catch(Exception){status.Text="Folder listing failed. Check the saved connection and folder permissions, refresh or cancel.";}
            finally
            {
                navigating=false;
                if(!lifetime.IsCancellationRequested){up.IsEnabled=!string.Equals(current,boundary,StringComparison.Ordinal);refresh.IsEnabled=true;}
            }
        }
        up.Click+=(_,_)=>{if(!string.Equals(current,boundary,StringComparison.Ordinal))pending=Navigate(parent(current));};
        refresh.Click+=(_,_)=>{pending=Navigate(current);};
        var show=dialog.ShowAsync();
        pending=Navigate(initial);
        var answer=await show;
        lifetime.Cancel();
        await pending;
        return answer==ContentDialogResult.Primary&&verified?current:null;
    }
}
