using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private sealed record HostFileChoice(RemoteEditorEntry Entry)
    {
        public string Label=>Entry.Kind==RemoteEditorEntryKind.Directory?$"[Folder]  {Entry.Name}":
            $"[File]  {Entry.Name}"+(Entry.Size is long size?$"  ·  {size:N0} bytes":"");
    }

    private async void HostFiles_Click(object sender,RoutedEventArgs args)
    {
        if(ViewModel.RepositoryPath is not {} root||QuickTarget() is not {} target)
        {ShowError("Bind the current project to a saved destination before opening Host files.");return;}
        if(!TryBeginGitMutation("Opening the project host file explorer…"))return;
        try{
            var services=((App)Application.Current).Services;
            var store=services.GetRequiredService<IServerProfileStore>();
            async Task<ServerProfile> Resolve(CancellationToken ct)
            {
                if(!string.Equals(ViewModel.RepositoryPath,root,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The current project changed.");
                var project=(await _projects.LoadAsync(ct)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
                return project?.ResolveTarget(await store.LoadAsync(ct))??throw new InvalidOperationException("The verified project destination is unavailable.");
            }
            var transport=services.GetRequiredService<IRemoteTransport>() as IRemoteProjectFileEditorTransport
                ??throw new NotSupportedException("The host editor is unavailable.");
            var host=new RemoteProjectFileWorkspace(target,transport,Resolve);
            var directory=host.Root;
            while(true)
            {
                var entries=await host.ListAsync(directory,CancellationToken.None);
                var choices=entries.Take(500).Select(e=>new HostFileChoice(e)).ToArray();
                var list=new ListView{ItemsSource=choices,DisplayMemberPath=nameof(HostFileChoice.Label),SelectionMode=ListViewSelectionMode.Single,Height=300};
                var panel=new StackPanel{Spacing=8};
                panel.Children.Add(new TextBlock{Text=$"{target.DisplayName} • {target.Transport}\n{directory}",TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas")});
                panel.Children.Add(new TextBlock{Text=host.CanAttemptAtomicSave?"SFTP: reviewed save with atomic-replacement/readback checks. No automatic local copy.":"FTPS: reviewed direct overwrite. Not atomic; interruption may damage the existing file.",TextWrapping=TextWrapping.Wrap});
                panel.Children.Add(new TextBlock{Text=$"{choices.Length} of {entries.Count} verified item(s). Links and ambiguous entries are excluded.",TextWrapping=TextWrapping.Wrap});
                panel.Children.Add(list);
                var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Host files",Content=panel,PrimaryButtonText="Open",
                    SecondaryButtonText=directory==host.Root?"":"Parent folder",CloseButtonText="Close",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
                list.SelectionChanged+=(_,_)=>dialog.IsPrimaryButtonEnabled=list.SelectedItem is HostFileChoice;
                var result=await dialog.ShowAsync();
                if(result==ContentDialogResult.Secondary){directory=MappingFolderPaths.RemoteParent(directory);continue;}
                if(result!=ContentDialogResult.Primary||list.SelectedItem is not HostFileChoice choice)break;
                var path=MappingFolderPaths.RemoteChild(directory,choice.Entry.Name);
                if(choice.Entry.Kind==RemoteEditorEntryKind.Directory){directory=path;continue;}
                if(RemoteEditorPaths.IsSensitive(path))
                {
                    var warning=new ContentDialog{XamlRoot=XamlRoot,Title="Sensitive host file",Content=new TextBlock{Text="This file may contain passwords or configuration secrets. It will be shown in local memory only. It will never be copied into the Git checkout or saved in editor history.",TextWrapping=TextWrapping.Wrap},
                        PrimaryButtonText="Open local view",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
                    if(await warning.ShowAsync()!=ContentDialogResult.Primary)continue;
                }
                var document=await host.OpenAsync(path,CancellationToken.None);
                await ShowHostEditorAsync(host,document,root,target,services.GetRequiredService<IGitRepositoryService>());
            }
        }
        catch(Exception ex){ShowError(ex is InvalidOperationException or NotSupportedException?ex.Message:"Host explorer operation failed. Check the saved connection and folder access.");}
        finally{EndGitMutation();}
    }

    private async Task ShowHostEditorAsync(RemoteProjectFileWorkspace host,RemoteEditorDocument document,string root,ServerProfile target,IGitRepositoryService git)
    {
        var text=new TextBox{Text=document.Text,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),
            Height=320,IsReadOnly=!host.CanAttemptSave,IsSpellCheckEnabled=false,IsTextPredictionEnabled=false};
        var panel=new StackPanel{Spacing=8};
        panel.Children.Add(new TextBlock{Text=$"{target.Host}:{target.Port}\n{document.Path}",TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas")});
        panel.Children.Add(new TextBlock{Text=document.Sensitive?
            (host.CanAttemptAtomicSave?"Sensitive • host-only. No local or Git copy. Two confirmations; private mode 0600 and matching ownership required.":"Sensitive • host-only. FTPS direct overwrite; two confirmations. Existing permissions are not changed by the app but cannot be independently guaranteed."):
            "Remote text snapshot • no automatic local copy. Review changes explicitly before saving.",TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(text);
        var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Remote file",Content=panel,
            PrimaryButtonText=host.CanAttemptSave?"Review save…":"",
            SecondaryButtonText=document.Sensitive?"":"Copy host version to local…",CloseButtonText="Close",DefaultButton=ContentDialogButton.Close};
        try{
            var choice=await dialog.ShowAsync();
            if(choice==ContentDialogResult.Secondary&&!document.Sensitive)
            {
                await ReviewHostCopyAsync(host,document.Path,root,git);return;
            }
            if(choice!=ContentDialogResult.Primary||!host.CanAttemptSave)return;
            var edited=text.Text;
            var review=host.PrepareReview(document,edited);
            async Task<bool> Confirm(string title,string action,string intro)
            {
                var content=new StackPanel{Spacing=8};
                content.Children.Add(new TextBlock{Text=intro,TextWrapping=TextWrapping.Wrap});
                // Actual before/after values are shown on the user's own screen, never in logs or persisted history.
                content.Children.Add(new TextBlock{Text=review.RevealInLocalUi(),TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas"),IsTextSelectionEnabled=false});
                var confirm=new ContentDialog{XamlRoot=XamlRoot,Title=title,Content=new ScrollViewer{MaxHeight=400,Content=content},
                    PrimaryButtonText=action,CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
                return await confirm.ShowAsync()==ContentDialogResult.Primary;
            }
            if(!await Confirm("Review exact changes","Continue",document.Sensitive?
                "Sensitive host-only change. Actual values are displayed only here. Verify the before and after lines.":"Verify the exact replacement lines."))return;
            host.ConfirmFirstReview(review);
            if(!await Confirm("Confirm remote save","Save on host",
                $"Host: {target.DisplayName} • {target.Host}:{target.Port}\nFile: {document.Path}\n"+
                (host.CanAttemptAtomicSave?
                    "The original bytes and metadata will be checked again just before an atomic SFTP replacement. This is not a server-side compare-and-swap; another server writer can still race. Unsupported replacement fails closed."+
                    (document.Sensitive?" A private same-folder staging file is used. Only continue if the folder is not publicly served; the app cannot verify web-server dotfile rules.":""):
                    "FTPS writes the reviewed bytes directly to this existing file, then verifies them by reading back. This is NOT atomic. A disconnect or interruption may leave the destination incomplete or damaged; another writer can race the last check. No automatic retry or rollback. The app does not intentionally delete or change permissions, but cannot verify that the server preserves ownership/permissions."+
                    (document.Sensitive?" Only continue if this file is private and not publicly served. No temporary file or local/Git copy is created.":""))))return;
            // An uncertain replacement may still have changed the host. Keep historical evidence but mark affected checks stale.
            await _projects.MarkPublicationsStaleAsync(root,ServerTargetIdentity.Fingerprint(target),[document.Path],CancellationToken.None);
            _currentProject=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
            RefreshPublicationBadges();
            var result=await host.SaveReviewedAsync(review,edited,true,CancellationToken.None);
            ShowQuickNotice(result==RemoteEditorSaveState.Verified?"Remote file saved; exact bytes verified. No local/Git changes.":"No changes to save.",false);
        }
        finally{text.Text=string.Empty;}
    }

    private async Task ReviewHostCopyAsync(RemoteProjectFileWorkspace host,string remote,string root,IGitRepositoryService git)
    {
        var copy=new RemoteToLocalCopy(host,git,root,()=>string.Equals(ViewModel.RepositoryPath,root,StringComparison.OrdinalIgnoreCase),_currentProject?.ExclusionRules());
        var review=await copy.PrepareAsync(remote,CancellationToken.None);
        var content=new StackPanel{Spacing=6};
        content.Children.Add(new TextBlock{Text=$"Host: {review.RemotePath}\nExisting local file: {review.RelativePath}\nOnly the freshly read host version is copied; any unsaved editor draft is excluded. The clean tracked working file will become a local change. Nothing is staged or committed.",TextWrapping=TextWrapping.Wrap});
        content.Children.Add(new TextBlock{Text="Local before",FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
        content.Children.Add(new TextBox{Text=review.LocalText,IsReadOnly=true,AcceptsReturn=true,Height=120,FontFamily=new FontFamily("Consolas"),TextWrapping=TextWrapping.NoWrap});
        content.Children.Add(new TextBlock{Text="Host version to copy",FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
        content.Children.Add(new TextBox{Text=review.RemoteText,IsReadOnly=true,AcceptsReturn=true,Height=120,FontFamily=new FontFamily("Consolas"),TextWrapping=TextWrapping.NoWrap});
        var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Copy exact host version to local?",Content=new ScrollViewer{MaxHeight=420,Content=content},
            PrimaryButtonText="Copy to working file",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
        if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
        await copy.ApplyAsync(review,true,CancellationToken.None);
        ShowQuickNotice("Host version copied and verified in the local working file. Nothing staged or committed.",false);
        LoadProjectFiles();
    }
}
