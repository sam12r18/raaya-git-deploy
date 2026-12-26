using RaayaGitDeploy.Infrastructure.Settings;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly JsonDesktopSessionStore _desktopSessionStore=new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RaayaGitDeploy","desktop-session.json"));

    internal DesktopSession? CaptureDesktopSession()
    {
        if(!ViewModel.HasCompleteRepositoryContext||ViewModel.IsBusy)return null;
        var context=ViewModel.GetHistoryContext();
        var files=Array.Empty<string>();
        string? active=null;
        if(_codeWorkspace is {} workspace&&_codeWorkspaceContext==context)
            (files,active)=workspace.CaptureSession();
        return new(context.RootPath,context.BranchName,context.HeadSha,ViewModel.SelectedSection.ToString(),files,active);
    }

    internal void SaveDesktopSession(DesktopSession? session)
    {
        if(session is null)return;
        try {_desktopSessionStore.Save(session);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {System.Diagnostics.Debug.WriteLine("Desktop session preference could not be saved.");}
    }

    private async Task ResumeDesktopSessionAsync()
    {
        // Explicit navigation wins over the asynchronous startup restore.
        if(!ViewModel.HasCompleteRepositoryContext||ViewModel.SelectedSection!=WorkspaceSection.Projects)return;
        var context=ViewModel.GetHistoryContext();
        var session=_desktopSessionStore.Load();
        if(session is null||!session.Matches(context.RootPath,context.BranchName,context.HeadSha))
        {
            NavigateToSection(WorkspaceSection.Commits);
            if(session is not null)ShowQuickNotice("Previous editor tabs were not reopened because the project or revision changed.",false);
            return;
        }
        if(Enum.TryParse<WorkspaceSection>(session.Section,out var section))NavigateToSection(section);
        if(session.Files.Length>0&&ViewModel.GetHistoryContext()==context&&ViewModel.SelectedSection==section)
            await OpenCodeWorkspaceAsync(null,session);
    }
}
