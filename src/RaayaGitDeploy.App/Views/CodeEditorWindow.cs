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
    private readonly WebView2 _web=new();
    private readonly Grid _layout=new(){Padding=new Thickness(12),RowSpacing=8};
    private readonly TextBlock _caption=new(){TextWrapping=TextWrapping.Wrap,FontSize=12};
    private readonly InfoBar _status=new(){IsOpen=true,IsClosable=false,Severity=InfoBarSeverity.Informational};
    private readonly TaskCompletionSource _closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _ready,_busy;
    public CodeEditorWindow(string path,string snapshot,string metadata)
    {
        _path=path;_snapshot=snapshot;
        Title="Committed snapshot • "+path;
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
        Grid.SetRow(_status,2);_layout.Children.Add(_status);
        Grid.SetRow(_web,3);_layout.Children.Add(_web);Content=_layout;
        _status.Message="Loading local editor…";
        _layout.Loaded+=async (_,_)=>await InitializeAsync();
        Closed+=(_,_)=>_closed.TrySetResult();
    }

    public Task ShowAsync(){Activate();return _closed.Task;}

    private void Notice(string text,bool error=false)
    {_status.Message=(_ready||!error?_engineLabel+" • ":"")+text;_status.Severity=error?InfoBarSeverity.Error:InfoBarSeverity.Informational;}

    private async Task InitializeAsync()
    {
        if(_ready||_busy)return;_busy=true;
        try
        {
            var assets=Path.Combine(AppContext.BaseDirectory,"Assets","CodeEditor");
            if(!File.Exists(Path.Combine(assets,"ace","ace.js")))throw new InvalidOperationException("The bundled Ace editor assets are missing.");
            await _web.EnsureCoreWebView2Async();
            var core=_web.CoreWebView2??throw new InvalidOperationException("WebView2 initialization did not provide a core.");
            core.Settings.AreHostObjectsAllowed=false;
            // Historical data has no write bridge, even if a script requests one.
            core.Settings.IsWebMessageEnabled=false;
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
            Title="Committed snapshot • "+_path;
            await LoadTextAsync(_snapshot,true);
            Notice("Historical commit snapshot • read-only. Use Code workspace for the current working copy.");
            _ready=true;
        }
        catch(Exception ex){Notice(ex.Message,true);}
        finally{_busy=false;}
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
}
