using Microsoft.UI.Xaml;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class CodeWorkspaceWindow
{
    private readonly Func<XamlRoot,IReadOnlyList<LocalEditorWorkspace.Document>,Action<string>,Task<string>> _commit;
    private readonly Func<XamlRoot,IReadOnlyList<LocalEditorWorkspace.Document>,bool,Action<string>,Task<string>> _publish;
    private readonly Action _stopPublish;

    private async Task RunProjectActionAsync(bool publish,bool committed)
    {
        if(!_ready||_busy||_closing)return;
        _busy=true;
        try
        {
            await CheckAsync("setBusy(true)");await RefreshDirtyAsync();
            if(_dirty.Count!=0)throw new InvalidOperationException("Save or discard all unsaved tabs explicitly before committing or publishing. Nothing was saved automatically.");
            // Native documents own exact path and saved baseline; renderer never chooses a target.
            var documents=_session.Documents.ToArray();
            foreach(var doc in documents)
            {
                await _verify(doc.Path);
                doc.File.VerifyUnchanged();
            }
            await _verify(null);
            Notice(publish?"Reviewing publish selection…":"Reviewing saved changes…");
            var result=publish?await _publish(_layout.XamlRoot,documents,committed,Notice):await _commit(_layout.XamlRoot,documents,Notice);
            Notice(result);
        }
        catch(Exception ex){Notice(ex.Message);}
        finally
        {
            try{await CheckAsync("setBusy(false)");}catch(Exception ex){Notice(ex.Message);}
            _busy=false;
        }
    }
}
