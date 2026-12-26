using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private CodeWorkspaceWindow? _codeWorkspace;
    private GitRepositoryContext? _codeWorkspaceContext;
    private bool _openingCodeWorkspace;

    internal async Task<bool> TryCloseCodeWorkspaceAsync()
    {
        if(_openingCodeWorkspace)return false;
        if(_codeWorkspace is not {} workspace)return true;
        workspace.Activate();
        return await workspace.RequestCloseAsync();
    }

    private async void CodeWorkspace_Click(object sender,RoutedEventArgs e)=>await OpenCodeWorkspaceAsync(null);

    private async Task OpenCodeWorkspaceAsync(string? path, RaayaGitDeploy.Infrastructure.Settings.DesktopSession? resume=null)
    {
        if(_openingCodeWorkspace||HistorySelectionBusy)return;
        _openingCodeWorkspace=true;
        try
        {
            var context=ViewModel.GetHistoryContext();
            if(_codeWorkspace is {} workspace)
            {
                if(_codeWorkspaceContext!=context)
                {
                    workspace.Activate();
                    ShowError("The previous code workspace is still open. Close it or keep its unsaved edits before opening another project or branch.");return;
                }
                workspace.Activate();if(path is not null)await workspace.OpenAsync(path);return;
            }
            var runner=((App)Application.Current).Services.GetRequiredService<IGitProcessRunner>();
            async Task Verify(string? relative)
            {
                if(ViewModel.GetHistoryContext()!=context)throw new InvalidOperationException("The selected project or branch changed. Return to this project before saving, or keep/discard your edits.");
                var head=await runner.RunAsync(context.RootPath,["rev-parse","HEAD"],CancellationToken.None);
                var branch=await runner.RunAsync(context.RootPath,["branch","--show-current"],CancellationToken.None);
                if(head.ExitCode!=0||branch.ExitCode!=0||head.StandardOutput.Trim()!=context.HeadSha||branch.StandardOutput.Trim()!=context.BranchName)
                    throw new InvalidOperationException("The checked-out branch or HEAD changed. Save refused; preserve or discard your unsaved buffer.");
                if(relative is not null)
                {
                    _=ProjectFileBrowser.ValidateFile(context.RootPath,relative);
                    var index=await runner.RunAsync(context.RootPath,["--literal-pathspecs","ls-files","--stage","-z","--",relative],CancellationToken.None);
                    var entries=index.StandardOutput.Split('\0',StringSplitOptions.RemoveEmptyEntries);
                    if(index.ExitCode!=0||entries.Length!=1||!entries[0].EndsWith(" 0\t"+relative,StringComparison.Ordinal)||
                        !(entries[0].StartsWith("100644 ",StringComparison.Ordinal)||entries[0].StartsWith("100755 ",StringComparison.Ordinal)))
                        throw new InvalidOperationException("Only a current tracked regular file can be edited. View the committed snapshot for a missing or deleted path.");
                }
                if(ViewModel.GetHistoryContext()!=context)throw new InvalidOperationException("The selected project or branch changed.");
            }
            await Verify(path);
            if(resume is not null&&!resume.Matches(context.RootPath,context.BranchName,context.HeadSha))return;
            EditorCommitOutcome? lastCommit=null;
            async Task<string> Commit(Microsoft.UI.Xaml.XamlRoot xamlRoot,IReadOnlyList<LocalEditorWorkspace.Document> documents,Action<string> progress)
            {
                var outcome=await CommitFromCodeWorkspaceAsync(context,xamlRoot,documents,progress);
                if(outcome is null)return "Commit canceled; no files committed.";
                context=outcome.Context;_codeWorkspaceContext=context;lastCommit=outcome;
                return $"Commit {context.HeadSha[..8]} created ({outcome.Paths.Count} file(s)). No push or upload.";
            }
            Task<string> Publish(Microsoft.UI.Xaml.XamlRoot xamlRoot,IReadOnlyList<LocalEditorWorkspace.Document> documents,bool commit,Action<string> progress)=>
                PublishFromCodeWorkspaceAsync(context,xamlRoot,documents,commit?lastCommit:null,commit,progress);
            var created=new CodeWorkspaceWindow(context.RootPath,Verify,ActualTheme,Commit,Publish,StopCodeWorkspacePublish);
            _codeWorkspace=created;_codeWorkspaceContext=context;
            void ThemeChanged(FrameworkElement sender,object args)=>created.ApplyTheme(ActualTheme);
            ActualThemeChanged+=ThemeChanged;
            created.FileSaved+=relative=>{
                if(_projectBrowser is not {} browser||!string.Equals(browser.Root,Path.GetFullPath(context.RootPath),StringComparison.OrdinalIgnoreCase))return;
                try{browser.RefreshFileMetadata(relative);RefreshProjectFilesSurface();}catch(Exception ex){ShowError(ex.Message);}
            };
            created.Closed+=(_,_)=>{ActualThemeChanged-=ThemeChanged;if(ReferenceEquals(_codeWorkspace,created)){_codeWorkspace=null;_codeWorkspaceContext=null;}};
            created.Activate();if(path is not null)await created.OpenAsync(path);
            else if(resume is not null)await created.RestoreTabsAsync(resume.Files,resume.ActiveFile);
        }
        catch(Exception ex){ShowError(ex.Message);}
        finally{_openingCodeWorkspace=false;}
    }
}
