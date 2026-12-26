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
    private const string AceEditorUrl="https://"+EditorHost+"/index.html";
    private const string MonacoEditorUrl="https://"+EditorHost+"/monaco.html";
    private string _activeEditorUrl=AceEditorUrl;
    private string _engineLabel="Ace fallback";
    private readonly string _path;
    private readonly string _snapshot;
    private readonly Func<Task> _verifyWorkingCopy;
    private readonly string? _rootPath;
    private readonly bool _localSnapshot;
    private readonly WebView2 _web=new();
    private readonly Grid _layout=new(){Padding=new Thickness(12),RowSpacing=8};
    private readonly TextBlock _caption=new(){TextWrapping=TextWrapping.Wrap,FontSize=12};
    private readonly InfoBar _status=new(){IsOpen=true,IsClosable=false,Severity=InfoBarSeverity.Informational};
    private readonly Button _edit=new(){Content="Open working copy for editing",IsEnabled=false};
    private readonly Button _save=new(){Content="Save local file",IsEnabled=false};
    private readonly TaskCompletionSource _closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LocalCodeDocument? _document;
    private bool _ready,_busy,_closeApproved,_closingPrompt;
    public bool WasSaved{get;private set;}
    public CodeEditorWindow(string path,string snapshot,string metadata,string? rootPath,Func<Task> verifyWorkingCopy,bool localSnapshot=false)
    {
        if(localSnapshot&&rootPath is null)throw new ArgumentException("A verified working-copy root is required.");
        _path=path;_snapshot=snapshot;_rootPath=rootPath;_verifyWorkingCopy=verifyWorkingCopy;_localSnapshot=localSnapshot;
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
        foreach(var element in new UIElement[]{_edit,_save})actions.Children.Add(element);
        var tools=new ScrollViewer{Content=actions,HorizontalScrollMode=ScrollMode.Enabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollMode=ScrollMode.Disabled};
        Grid.SetRow(tools,1);_layout.Children.Add(tools);
        Grid.SetRow(_status,2);_layout.Children.Add(_status);
        Grid.SetRow(_web,3);_layout.Children.Add(_web);Content=_layout;
        _status.Message="Loading local editor…";
        _edit.Click+=async (_,_)=>await EditWorkingCopyAsync();
        _save.Click+=async (_,_)=>await SaveAsync();
        _layout.Loaded+=async (_,_)=>await InitializeAsync();
        AppWindow.Closing+=WindowClosing;
        Closed+=(_,_)=>_closed.TrySetResult();
    }

    public Task ShowAsync(){Activate();return _closed.Task;}

    private void Notice(string text,bool error=false)
    {_status.Message=(_ready||!error?_engineLabel+" • ":"")+text;_status.Severity=error?InfoBarSeverity.Error:InfoBarSeverity.Informational;}

    private void Actions()
    {
        _edit.Visibility=_document is null&&_rootPath is not null?Visibility.Visible:Visibility.Collapsed;
        _edit.IsEnabled=_ready&&!_busy&&_document is null&&_rootPath is not null;
        _save.IsEnabled=_ready&&!_busy&&_document is not null;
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
            // Only a literal save action from the exact packaged editor origin is accepted.
            // No path, source text, arbitrary command or host object crosses this message bridge.
            core.Settings.IsWebMessageEnabled=true;
            core.WebMessageReceived+=EditorMessageReceived;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.SetVirtualHostNameToFolderMapping(EditorHost,assets,CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting+=(_,args)=>{if(_ready||!string.Equals(args.Uri,_activeEditorUrl,StringComparison.Ordinal))args.Cancel=true;};
            core.NewWindowRequested+=(_,args)=>args.Handled=true;
            core.DownloadStarting+=(_,args)=>args.Cancel=true;
            core.PermissionRequested+=(_,args)=>args.State=CoreWebView2PermissionState.Deny;
            // Document requests include dedicated workers. Reject non-local
            // resources at the native boundary as well as in the page CSP.
            core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.Document);
            core.WebResourceRequested+=(_,args)=>
            {
                if(Uri.TryCreate(args.Request.Uri,UriKind.Absolute,out var resource) &&
                    resource.Scheme==Uri.UriSchemeHttps && resource.IsDefaultPort &&
                    string.Equals(resource.Host,EditorHost,StringComparison.OrdinalIgnoreCase))return;
                args.Response=core.Environment.CreateWebResourceResponse(new Windows.Storage.Streams.InMemoryRandomAccessStream(),
                    403,"Offline editor","Content-Length: 0");
            };
            // Select the engine before any working-copy or historical text enters the
            // page. Failure may fall back to Ace here only; never swap a loaded buffer.
            var monacoFiles=new[]{"manifest.json","editor.js","editor.css","editor.worker.js","json.worker.js","css.worker.js","html.worker.js","ts.worker.js"};
            var monacoAvailable=File.Exists(Path.Combine(assets,"monaco.html")) &&
                monacoFiles.All(file=>File.Exists(Path.Combine(assets,"monaco",file)));
            if(monacoAvailable && await NavigateEditorAsync(core,MonacoEditorUrl))
            {
                _engineLabel="Monaco";
            }
            else
            {
                _engineLabel="Ace fallback (Monaco unavailable)";
                if(!await NavigateEditorAsync(core,AceEditorUrl))
                    throw new InvalidOperationException("Offline editor failed to load.");
            }
            Title=_engineLabel+" • "+_path;
            if(_localSnapshot)
            {
                await _verifyWorkingCopy();
                var doc=LocalCodeDocument.Open(_rootPath!,_path);
                await LoadTextAsync(doc.Text,false);_document=doc;
                ShowWorkingCopyCaption();
            }
            else
            {
                await LoadTextAsync(_snapshot,true);
                Notice("Historical commit snapshot • read-only. Open the working copy separately to make changes.");
            }
            _ready=true;
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_busy=false;Actions();}
    }

    private async Task<bool> NavigateEditorAsync(CoreWebView2 core,string url)
    {
        _activeEditorUrl=url;
        var navigation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(CoreWebView2 sender,CoreWebView2NavigationCompletedEventArgs args)
        {
            if(string.Equals(core.Source,url,StringComparison.Ordinal))navigation.TrySetResult(args.IsSuccess);
        }
        core.NavigationCompleted+=Completed;
        try
        {
            core.Navigate(url);
            if(!await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15)))return false;
            // Module loading is asynchronous. Do not send text until the trusted
            // page has installed the existing bounded bridge.
            for(var i=0;i<30;i++)
            {
                if(await core.ExecuteScriptAsync("typeof raayaEditor === 'object' && typeof raayaEditor.load === 'function'")=="true")return true;
                await Task.Delay(100);
            }
            return false;
        }
        catch(Exception ex) when(ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException){return false;}
        finally{core.NavigationCompleted-=Completed;}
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
        return JsonSerializer.Deserialize<string>(result)??throw new InvalidOperationException("The editor could not return its text. Reduce the buffer below the 256 KiB limit and retry.");
    }
    private async void EditorMessageReceived(CoreWebView2 sender,CoreWebView2WebMessageReceivedEventArgs args)
    {
        if(!string.Equals(args.Source,_activeEditorUrl,StringComparison.Ordinal))return;
        string message;
        try{message=args.TryGetWebMessageAsString();}
        catch{ return; } // Objects or malformed messages never authorize a native action.
        if(message=="save")await SaveAsync();
    }

    private async Task SetEditorBusyAsync(bool value)
    {
        if(_ready)await _web.CoreWebView2.ExecuteScriptAsync(value?"raayaEditor.setBusy(true)":"raayaEditor.setBusy(false)");
    }

    private void ShowWorkingCopyCaption()
    {
        _caption.Text="LOCAL WORKING COPY • "+_rootPath+"\n"+_path;
        Notice("Editing current working copy. Ctrl+S or Save checks the repository and original file contents.");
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
            ShowWorkingCopyCaption();
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_busy=false;Actions();}
    }
    private async Task<bool> SaveAsync()
    {
        if(!_ready||_busy||_document is null)return false;
        _busy=true;Actions();
        bool persisted=false;
        try
        {
            await SetEditorBusyAsync(true); // lock keyboard/paste as well as native pointer input
            var text=await ReadTextAsync();
            await _verifyWorkingCopy();
            var changed=text!=_document.Text;
            _document.Save(text);persisted=true;WasSaved|=changed;
            // Update the web dirty baseline only AFTER the local file save succeeds.
            if(await _web.CoreWebView2.ExecuteScriptAsync($"raayaEditor.markSaved({JsonSerializer.Serialize(text)})")!="true")
                throw new InvalidOperationException("File saved; the visual editor baseline could not be refreshed.");
            Notice("Saved local file. No commit, push or upload was performed.");
            return true;
        }
        catch(Exception ex){Notice(ex.Message,true);return persisted;}
        finally
        {
            if(!_closingPrompt)try{await SetEditorBusyAsync(false);}catch(Exception ex){Notice(ex.Message,true);}
            _busy=false;Actions();
        }
    }

    private async void WindowClosing(AppWindow sender,AppWindowClosingEventArgs args)
    {
        if(_closeApproved||(!_busy&&_document is null))return;
        args.Cancel=true;
        if(_busy||_closingPrompt)return;
        _closingPrompt=true;
        try
        {
            bool dirty;
            try{await SetEditorBusyAsync(true);dirty=_document is not null&&await ReadTextAsync()!=_document.Text;}
            catch
            {
                var uncertain=new ContentDialog{XamlRoot=_layout.XamlRoot,Title="Unable to inspect unsaved edits",
                    Content="The editor could not confirm the contents. Continue editing or explicitly discard the unsaved buffer.",
                    PrimaryButtonText="Discard and close",CloseButtonText="Keep editing",DefaultButton=ContentDialogButton.Close};
                if(await uncertain.ShowAsync()!=ContentDialogResult.Primary)return;
                _closeApproved=true;Close();return;
            }
            if(dirty)
            {
                var confirm=new ContentDialog{XamlRoot=_layout.XamlRoot,Title="Unsaved edits",
                    Content="Save your changes to the verified local file, discard them, or continue editing.",
                    PrimaryButtonText="Save and close",SecondaryButtonText="Discard and close",CloseButtonText="Keep editing",DefaultButton=ContentDialogButton.Close};
                var result=await confirm.ShowAsync();
                if(result==ContentDialogResult.None)return;
                if(result==ContentDialogResult.Primary&&!await SaveAsync())return;
            }
            _closeApproved=true;Close();
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally
        {
            if(!_closeApproved)try{await SetEditorBusyAsync(false);}catch(Exception ex){Notice(ex.Message,true);}
            _closingPrompt=false;
        }
    }
}
