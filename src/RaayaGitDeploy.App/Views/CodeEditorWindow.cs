using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

/// <summary>Separate offline editor. The historical snapshot is never a writable document.</summary>
public sealed class CodeEditorWindow : Window
{
    private const string EditorHost="raaya-code-editor.invalid";
    private const string EditorUrl="https://"+EditorHost+"/index.html";
    private readonly string _path;
    private readonly string _snapshot;
    private readonly Func<Task> _verifyWorkingCopy;
    private readonly string? _rootPath;
    private readonly WebView2 _web=new();
    private readonly Grid _layout=new(){Padding=new Thickness(12),RowSpacing=8};
    private readonly TextBlock _caption=new(){TextWrapping=TextWrapping.Wrap,FontSize=12};
    private readonly InfoBar _status=new(){IsOpen=true,IsClosable=false,Severity=InfoBarSeverity.Informational};
    private readonly Button _edit=new(){Content="Open working copy for editing",IsEnabled=false};
    private readonly Button _save=new(){Content="Save local file",IsEnabled=false};
    private readonly Button _find=new(){Content="Find",IsEnabled=false};
    private readonly Button _undo=new(){Content="Undo",IsEnabled=false};
    private readonly Button _redo=new(){Content="Redo",IsEnabled=false};
    private readonly CheckBox _wrap=new(){Content="Wrap lines",IsEnabled=false};
    private readonly TaskCompletionSource _closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LocalCodeDocument? _document;
    private bool _ready,_busy,_closeApproved,_closingPrompt;
    public CodeEditorWindow(string path,string snapshot,string metadata,string? rootPath,Func<Task> verifyWorkingCopy)
    {
        _path=path;_snapshot=snapshot;_rootPath=rootPath;_verifyWorkingCopy=verifyWorkingCopy;
        Title="Code editor • "+path;
        // A separate resizable window matches the app branding and gives the code room.
        var icon=Path.Combine(AppContext.BaseDirectory,"Assets","Brand","RaayaGitDeploy.ico");
        if(File.Exists(icon))AppWindow.SetIcon(icon);
        if(DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary) is {} display)
        {
            var work=display.WorkArea;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(1180,work.Width),Math.Min(800,work.Height)));
        }
        _layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        _layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        _layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        _layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        _caption.Text=metadata;
        _layout.Children.Add(_caption);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        foreach(var element in new UIElement[]{_edit,_save,_find,_undo,_redo,_wrap})actions.Children.Add(element);
        var tools=new ScrollViewer{Content=actions,HorizontalScrollMode=ScrollMode.Enabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollMode=ScrollMode.Disabled};
        Grid.SetRow(tools,1);_layout.Children.Add(tools);
        Grid.SetRow(_status,2);_layout.Children.Add(_status);
        Grid.SetRow(_web,3);_layout.Children.Add(_web);Content=_layout;
        _status.Message="Loading local editor…";
        _edit.Click+=async (_,_)=>await EditWorkingCopyAsync();
        _save.Click+=async (_,_)=>await SaveAsync();
        _find.Click+=async (_,_)=>await CommandAsync("raayaEditor.find()");
        _undo.Click+=async (_,_)=>await CommandAsync("raayaEditor.undo()");
        _redo.Click+=async (_,_)=>await CommandAsync("raayaEditor.redo()");
        _wrap.Checked+=async (_,_)=>await CommandAsync("raayaEditor.wrap(true)");
        _wrap.Unchecked+=async (_,_)=>await CommandAsync("raayaEditor.wrap(false)");
        _layout.Loaded+=async (_,_)=>await InitializeAsync();
        AppWindow.Closing+=WindowClosing;
        Closed+=(_,_)=>_closed.TrySetResult();
    }

    public Task ShowAsync(){Activate();return _closed.Task;}

    private void Notice(string text,bool error=false)
    {_status.Message=text;_status.Severity=error?InfoBarSeverity.Error:InfoBarSeverity.Informational;}

    private void Actions()
    {
        _edit.IsEnabled=_ready&&!_busy&&_document is null&&_rootPath is not null;
        _find.IsEnabled=_wrap.IsEnabled=_ready&&!_busy;
        _save.IsEnabled=_undo.IsEnabled=_redo.IsEnabled=_ready&&!_busy&&_document is not null;
        _web.IsHitTestVisible=!_busy;
    }

    private async Task InitializeAsync()
    {
        if(_ready||_busy)return;_busy=true;Actions();
        try
        {
            var assets=Path.Combine(AppContext.BaseDirectory,"Assets","CodeEditor");
            if(!File.Exists(Path.Combine(assets,"ace","ace.js")))throw new InvalidOperationException("The bundled Ace editor assets are missing.");
            await _web.EnsureCoreWebView2Async();
            var core=_web.CoreWebView2??throw new InvalidOperationException("WebView2 initialization did not provide a core.");
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.SetVirtualHostNameToFolderMapping(EditorHost,assets,CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting+=(_,args)=>{if(!string.Equals(args.Uri,EditorUrl,StringComparison.Ordinal))args.Cancel=true;};
            core.NewWindowRequested+=(_,args)=>args.Handled=true;
            core.DownloadStarting+=(_,args)=>args.Cancel=true;
            var navigation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted+=(_,args)=>navigation.TrySetResult(args.IsSuccess);
            core.Navigate(EditorUrl);
            if(!await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15)))throw new InvalidOperationException("Offline editor failed to load.");
            await LoadTextAsync(_snapshot,true);
            _ready=true;Notice("Historical commit snapshot • read-only. Open the working copy separately to make changes.");
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_busy=false;Actions();}
    }

    private async Task LoadTextAsync(string text,bool readOnly)
    {
        // JSON arguments only. File content is data, never HTML or executable JavaScript.
        var dark=_layout.ActualTheme==ElementTheme.Dark;
        var script=$"raayaEditor.load({JsonSerializer.Serialize(text)},{JsonSerializer.Serialize(_path)},{JsonSerializer.Serialize(readOnly)},{JsonSerializer.Serialize(dark)})";
        if(await _web.CoreWebView2.ExecuteScriptAsync(script)!="true")throw new InvalidOperationException("The local editor could not load text.");
    }
    private async Task<string> ReadTextAsync()
    {
        var result=await _web.CoreWebView2.ExecuteScriptAsync("raayaEditor.text()");
        return JsonSerializer.Deserialize<string>(result)??throw new InvalidOperationException("The editor could not return its text.");
    }
    private async Task CommandAsync(string script)
    {
        try{if(_ready&&!_busy)await _web.CoreWebView2.ExecuteScriptAsync(script);}
        catch(Exception ex){Notice(ex.Message,true);}
    }
    private async Task EditWorkingCopyAsync()
    {
        if(!_ready||_busy||_rootPath is null||_document is not null)return;
        _busy=true;Actions();
        try
        {
            var warning=ProjectFileBrowser.IsSensitivePath(_path)?" This path may contain sensitive local data.":"";
            var confirm=new ContentDialog{XamlRoot=_layout.XamlRoot,Title="Edit the checked-out file?",
                Content=new TextBlock{Text="This opens the current local working copy, not the historical snapshot. Saving will change only the checked-out file."+warning,TextWrapping=TextWrapping.Wrap},
                PrimaryButtonText="Open working copy",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return;
            await _verifyWorkingCopy();
            var doc=LocalCodeDocument.Open(_rootPath,_path);
            // Use current file text, never the committed snapshot, as the editable baseline.
            await LoadTextAsync(doc.Text,false);_document=doc;
            _caption.Text="LOCAL WORKING COPY • "+_rootPath+"\n"+_path;
            Notice("Editing current working copy. Save checks the branch, HEAD and original file contents.");
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_busy=false;Actions();}
    }
    private async Task SaveAsync()
    {
        if(!_ready||_busy||_document is null)return;
        _busy=true;Actions();
        try
        {
            var text=await ReadTextAsync();
            await _verifyWorkingCopy();
            _document.Save(text);
            Notice("Saved local file. No commit, push or upload was performed.");
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_busy=false;Actions();}
    }
    private async void WindowClosing(AppWindow sender,AppWindowClosingEventArgs args)
    {
        if(_closeApproved||(!_busy&&_document is null))return;
        args.Cancel=true;
        if(_busy||_closingPrompt)return;
        _closingPrompt=true;
        try
        {
            if(_document is not null && await ReadTextAsync()!=_document.Text)
            {
                var confirm=new ContentDialog{XamlRoot=_layout.XamlRoot,Title="Discard unsaved edits?",
                    Content="Your unsaved local edits will be lost. Cancel to continue editing or save.",PrimaryButtonText="Discard and close",CloseButtonText="Keep editing",DefaultButton=ContentDialogButton.Close};
                if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return;
            }
            _closeApproved=true;Close();
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_closingPrompt=false;}
    }
}
