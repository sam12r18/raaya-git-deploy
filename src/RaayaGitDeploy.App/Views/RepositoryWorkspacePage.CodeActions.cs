using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private sealed record EditorCommitOutcome(GitRepositoryContext Context,IReadOnlyList<string> Paths);
    private bool _codeWorkspacePublishing;

    private async Task VerifyEditorProjectAsync(GitRepositoryContext expected,IReadOnlyList<LocalEditorWorkspace.Document> documents)
    {
        if(ViewModel.GetHistoryContext()!=expected)
            throw new InvalidOperationException("The selected repository, branch or HEAD changed. Reopen the code workspace.");
        var services=((App)Application.Current).Services;
        var mutation=services.GetRequiredService<IGitMutationService>();
        var runner=services.GetRequiredService<IGitProcessRunner>();
        await mutation.VerifyEditorOperationContextAsync(expected,CancellationToken.None);
        foreach(var doc in documents)
        {
            doc.File.VerifyUnchanged();
            _=ProjectFileBrowser.ValidateFile(expected.RootPath,doc.Path);
            var entry=await runner.RunAsync(expected.RootPath,["--literal-pathspecs","ls-files","--stage","-z","--",doc.Path],CancellationToken.None);
            var items=entry.StandardOutput.Split('\0',StringSplitOptions.RemoveEmptyEntries);
            if(entry.ExitCode!=0||items.Length!=1||!items[0].EndsWith(" 0\t"+doc.Path,StringComparison.Ordinal)||
               !(items[0].StartsWith("100644 ",StringComparison.Ordinal)||items[0].StartsWith("100755 ",StringComparison.Ordinal)))
                throw new InvalidOperationException("The selected saved file is no longer a tracked regular file.");
        }
        if(ViewModel.GetHistoryContext()!=expected)throw new InvalidOperationException("The selected project changed.");
    }

    private async Task<EditorCommitOutcome?> CommitFromCodeWorkspaceAsync(GitRepositoryContext expected,XamlRoot xamlRoot,
        IReadOnlyList<LocalEditorWorkspace.Document> documents,Action<string> progress)
    {
        if(!TryBeginGitMutation("Reviewing editor commit…"))throw new InvalidOperationException(GitMutationBlockReason()??"Wait for the current Git operation.");
        try
        {
            RequireEmptyReviewQueue();
            await VerifyEditorProjectAsync(expected,documents);
            var services=((App)Application.Current).Services;
            var git=services.GetRequiredService<IGitRepositoryService>();var mutation=services.GetRequiredService<IGitMutationService>();
            var changes=await git.GetWorkingTreeChangesAsync(expected.RootPath,CancellationToken.None);
            if(changes.Any(c=>c.Kind==GitChangeKind.Conflicted))throw new InvalidOperationException("Resolve conflicts before committing.");
            var paths=documents.Where(d=>changes.Any(c=>c.Path==d.Path&&c.Kind==GitChangeKind.Modified&&!c.IsStaged&&c.IsUnstaged&&c.OriginalPath is null)).Select(d=>d.Path).ToArray();
            if(paths.Length==0)throw new InvalidOperationException("No saved, modified, unstaged tracked files are open. Save changes or review staged files separately.");
            var review=await mutation.ReviewEditorCommitAsync(expected,paths,CancellationToken.None);
            var selection=await ReviewEditorCommitDialogAsync(xamlRoot,review);
            if(selection is null)return null;
            // Do not commit any changed bytes or a changed context after the user reviews the exact patch.
            await VerifyEditorProjectAsync(expected,documents);
            progress("Creating the exact selected-file commit…");
            var approved=new GitEditorCommitPreview(expected,review.Files.Where(f=>selection.Value.Paths.Contains(f.Path,StringComparer.Ordinal)).ToArray());
            var next=await mutation.CommitEditorSelectionAsync(approved,selection.Value.Message,CancellationToken.None);
            // Refresh the existing shared view model, then rebind only this verified commit.
            await ViewModel.RefreshCurrentRepositoryAsync(CancellationToken.None);
            if(ViewModel.ErrorMessage is not null||ViewModel.GetHistoryContext()!=next||await git.GetContextAsync(next.RootPath,CancellationToken.None)!=next)
                throw new InvalidOperationException($"Commit {next.HeadSha} was created, but the project could not be refreshed safely. Reopen the code workspace; nothing was published.");
            try{RefreshGitMutationSurface($"Commit created: {next.HeadSha[..8]}");await ReadQuickGitStatusAsync();}
            catch(Exception){/* Commit is already verified; optional display refresh must not cause another commit. */}
            return new(next,approved.Files.Select(f=>f.Path).ToArray());
        }
        finally{EndGitMutation();}
    }

    private static async Task<(string Message,string[] Paths)?> ReviewEditorCommitDialogAsync(XamlRoot root,GitEditorCommitPreview review)
    {
        var message=new TextBox{Header="Commit message",PlaceholderText="Describe these changes",MaxLength=4000};
        var selected=new HashSet<string>(StringComparer.Ordinal);
        var checks=new StackPanel{Spacing=2};
        var patch=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),
            Height=260,Text="Select files to see their exact reviewed patches."};
        ScrollViewer.SetHorizontalScrollBarVisibility(patch,ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(patch,ScrollBarVisibility.Auto);
        var body=new StackPanel{Spacing=8};
        body.Children.Add(new TextBlock{Text=$"{review.Context.BranchName} @ {review.Context.HeadSha[..8]}\nChoose exact saved files. Unrelated or already staged changes are not included. No push or upload.",TextWrapping=TextWrapping.Wrap});
        body.Children.Add(message);
        body.Children.Add(new ScrollViewer{MaxHeight=160,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=checks});
        body.Children.Add(patch);
        var dialog=new ContentDialog{XamlRoot=root,Title="Commit selected saved files",Content=body,PrimaryButtonText="Create commit",
            CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
        dialog.Resources["ContentDialogMaxWidth"]=780d;
        void Update()
        {
            dialog.IsPrimaryButtonEnabled=selected.Count>0&&!string.IsNullOrWhiteSpace(message.Text);
            patch.Text=selected.Count==0?"Select files to see their exact reviewed patches.":string.Join("\n",review.Files.Where(f=>selected.Contains(f.Path)).Select(f=>f.Diff));
        }
        foreach(var file in review.Files)
        {
            var checkbox=new CheckBox{Content=file.Path,IsChecked=false};
            checkbox.Checked+=(_,_)=>{selected.Add(file.Path);Update();};
            checkbox.Unchecked+=(_,_)=>{selected.Remove(file.Path);Update();};
            checks.Children.Add(checkbox);
        }
        message.TextChanged+=(_,_)=>Update();
        if(await dialog.ShowAsync()!=ContentDialogResult.Primary||selected.Count==0||string.IsNullOrWhiteSpace(message.Text))return null;
        return(message.Text,review.Files.Where(f=>selected.Contains(f.Path)).Select(f=>f.Path).ToArray());
    }

    private async Task<string> PublishFromCodeWorkspaceAsync(GitRepositoryContext expected,XamlRoot xamlRoot,
        IReadOnlyList<LocalEditorWorkspace.Document> documents,EditorCommitOutcome? commit,bool committed,Action<string> progress)
    {
        if(committed&&(commit is null||commit.Context!=expected))throw new InvalidOperationException("Create a verified commit in this code workspace first, or publish explicitly selected saved local files.");
        if(_deployClickInProgress||!TryBeginGitMutation("Reviewing editor publication…"))throw new InvalidOperationException("Wait for the current Git or deployment operation.");
        _deployClickInProgress=true;_codeWorkspacePublishing=true;
        try
        {
            await VerifyEditorProjectAsync(expected,documents);
            var candidates=committed?commit!.Paths:documents.Select(d=>d.Path).ToArray();
            var selected=await SelectEditorPublishPathsAsync(xamlRoot,candidates,committed);
            if(selected is null)return "Publication canceled. No files uploaded.";
            await VerifyEditorProjectAsync(expected,documents);
            // Exact saved project destination and exclusions, not an arbitrary global connection.
            await LoadProjectExclusionsAsync(expected.RootPath);
            await _deployment.LoadServersAsync(CancellationToken.None);
            var target=QuickTarget()??throw new InvalidOperationException("Bind a verified deployment destination in Project settings first.");
            var fingerprint=ServerTargetIdentity.Fingerprint(target);
            var project=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,expected.RootPath,StringComparison.OrdinalIgnoreCase));
            if(project is null||!project.MatchesEffectiveTarget(target))throw new InvalidOperationException("The saved project destination changed.");
            var exclusionRules=project.ExclusionRules().ToArray();
            var prepared=committed
                ? await _deployment.PrepareDirectUploadAsync(await ViewModel.ReviewHistoryDeploymentAsync(expected,
                    [new HistoryCommitSelection(commit!.Context.HeadSha,selected)],CancellationToken.None,directUpload:true),target,CancellationToken.None)
                : await _deployment.PrepareProjectFilesUploadAsync(expected.RootPath,selected,target,CancellationToken.None);
            var preview=prepared.PreviewReview??throw new InvalidOperationException("Publication review is missing.");
            if(!prepared.CanDeploy||preview.Operations.Any(o=>o.Kind==DeploymentOperationKind.Delete))throw new InvalidOperationException("Editor publication permits reviewed uploads only.");
            var sensitive=preview.Operations.Where(o=>o.Kind==DeploymentOperationKind.Upload)
                .Select(o=>Path.GetRelativePath(expected.RootPath,o.LocalPath)).Where(ProjectFileBrowser.IsSensitivePath).ToArray();
            var confirm=DeploymentConfirmationDialogFactory.Create(xamlRoot,preview,target.Transport==ServerTransportKind.Ftp,sensitive);
            // Extend the same guarded confirmation with exact successful mappings, target endpoint,
            // and whether the reviewed source is committed HEAD or saved local bytes.
            if(confirm.Content is not ScrollViewer {Content:StackPanel detail})
                throw new InvalidOperationException("The exact upload confirmation could not be displayed.");
            detail.Children.Insert(0,new TextBlock{Text=$"{target.DisplayName} • {target.Transport} • {target.Host}:{target.Port}\n"+
                (committed?$"Committed files from {expected.HeadSha[..8]}.":"Saved local files; no commit is created.")+
                "\n"+string.Join("\n",preview.Operations.Select(o=>$"{o.Kind}: {Path.GetRelativePath(expected.RootPath,o.LocalPath)}"+
                    (o.Kind==DeploymentOperationKind.Upload?$" → {o.RemotePath}":$" — {o.SkipReason}"))),
                TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true,FontFamily=new FontFamily("Consolas")});
            confirm.Resources["ContentDialogMaxWidth"]=780d;
            confirm.Title="Publish selected files";
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return "Publication canceled. No files uploaded.";
            await VerifyEditorProjectAsync(expected,documents);
            var current=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>string.Equals(p.RepositoryPath,expected.RootPath,StringComparison.OrdinalIgnoreCase));
            if(current is null||!current.MatchesEffectiveTarget(target)||!current.ExclusionRules().SequenceEqual(exclusionRules,StringComparer.OrdinalIgnoreCase)||
                !ReferenceEquals(QuickTarget(),target)||ServerTargetIdentity.Fingerprint(target)!=fingerprint)
                throw new InvalidOperationException("Project destination or exclusions changed. Review again.");
            await LoadProjectExclusionsAsync(expected.RootPath);
            // Same reviewed-transfer lifecycle, marks affected publication records stale,
            // displays transfer monitor and persists history. No main-page navigation.
            progress("Publishing reviewed files to the saved host…");
            bool reporting=true;
            DeploymentResult result;
            try
            {
                result=await ExecuteReviewedUploadAsync(async (stop,monitor)=>
                {
                    // The shared lifecycle persists target state before invoking transfer.
                    // Check again immediately before any transport can run.
                    await VerifyEditorProjectAsync(expected,documents);
                    if(!ReferenceEquals(QuickTarget(),target)||ServerTargetIdentity.Fingerprint(target)!=fingerprint)
                        throw new InvalidOperationException("The deployment target changed. Review again.");
                    var combined=new Progress<DeploymentTransferProgress>(p=>{
                        monitor.Report(p);
                        if(reporting)progress($"Publish: file {p.OperationIndex+1}/{preview.Operations.Count} • {p.State}");
                    });
                    return committed
                        ?await _deployment.ExecuteQuickDirectUploadAsync(prepared,expected.RootPath,sensitive.Length>0,CancellationToken.None,stop,combined)
                        :await _deployment.ExecuteProjectFilesUploadAsync(prepared,expected.RootPath,sensitive.Length>0,CancellationToken.None,stop,combined);
                },review:preview,target:target);
            }
            finally{reporting=false;}
            var message=$"{result.UploadedCount} uploaded • {result.SkippedCount} skipped • "+
                $"{result.Items.Count(i=>i.Status is DeploymentItemStatus.Failed or DeploymentItemStatus.Blocked)} failed/blocked."+
                (result.Stopped?" Stopped.":"")+" No Git push; deployed baseline unchanged.";
            if(committed&&!result.Stopped)
            {
                try
                {
                    progress("Checking actual commit publication on the saved host…");
                    var service=((App)Application.Current).Services.GetRequiredService<DesktopCommitPublicationService>();
                    var verified=await service.VerifyAfterUploadAsync(expected.RootPath,[commit!.Context.HeadSha],target,result,_projects,CancellationToken.None,uploadedHead:expected.HeadSha);
                    if(ViewModel.GetHistoryContext()==expected&&QuickTarget() is {} live&&ServerTargetIdentity.Fingerprint(live)==fingerprint)
                    {
                        _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(p=>p.RepositoryPath==expected.RootPath);
                        RefreshPublicationBadges();
                    }
                    if(verified.Count>0)message+=" Commit status: "+string.Join(", ",verified.Select(v=>v.Result.State))+".";
                }
                catch(Exception){message+=" Transfer recorded; commit publication verification unavailable.";}
            }
            return message;
        }
        finally
        {
            _codeWorkspacePublishing=false;_stopDeployment=null;_deployClickInProgress=false;EndGitMutation();
            StopDeploymentButton.IsEnabled=false;RefreshDeploymentSurface();
        }
    }

    private static async Task<string[]?> SelectEditorPublishPathsAsync(XamlRoot root,IReadOnlyList<string> candidates,bool committed)
    {
        if(candidates.Count==0)throw new InvalidOperationException("Open and save at least one tracked file before publishing.");
        var selected=new HashSet<string>(StringComparer.Ordinal);var content=new StackPanel{Spacing=4};
        content.Children.Add(new TextBlock{Text=committed?
            "Select files from the last verified editor commit. Only clean selected HEAD files can be uploaded.":
            "Select saved local files to upload. This does not create a commit or mark one published.",TextWrapping=TextWrapping.Wrap});
        var dialog=new ContentDialog{XamlRoot=root,Title="Select files to publish",Content=new ScrollViewer{MaxHeight=360,Content=content},
            PrimaryButtonText="Review exact destinations",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
        foreach(var path in candidates.Distinct(StringComparer.Ordinal))
        {
            var check=new CheckBox{Content=path,IsChecked=false};
            check.Checked+=(_,_)=>{selected.Add(path);dialog.IsPrimaryButtonEnabled=selected.Count>0;};
            check.Unchecked+=(_,_)=>{selected.Remove(path);dialog.IsPrimaryButtonEnabled=selected.Count>0;};
            content.Children.Add(check);
        }
        if(await dialog.ShowAsync()!=ContentDialogResult.Primary||selected.Count==0)return null;
        return candidates.Where(selected.Contains).Distinct(StringComparer.Ordinal).ToArray();
    }
    private void StopCodeWorkspacePublish()
    {
        if(_codeWorkspacePublishing&&_stopDeployment is {} stop)try{stop.Cancel();}catch(ObjectDisposedException){}
    }
}
