using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

/// <summary>Project-bound nonmodal IDE. Only native open tabs have permission to save.</summary>
public sealed partial class CodeWorkspaceWindow : Window
{
    private const string EditorHost="raaya-code-editor.invalid";
    private const string AceUrl="https://"+EditorHost+"/index.html";
    private const string MonacoUrl="https://"+EditorHost+"/monaco.html";
    private string _url=AceUrl;
    private readonly LocalEditorWorkspace _session;
    private readonly ProjectFileBrowser _browser;
    private readonly Func<string?,Task> _verify;
    private readonly Grid _layout=new();
    private readonly WebView2 _web=new();
    private readonly ListView _explorer=new(){SelectionMode=ListViewSelectionMode.Single,IsItemClickEnabled=true};
    private readonly StackPanel _tabs=new(){Orientation=Orientation.Horizontal,Spacing=2};
    private readonly TextBlock _breadcrumb=new(){FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly TextBlock _notice=new(){FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly MenuBar _menu=new();
    private readonly TaskCompletionSource<bool> _initialized=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<string> _dirty=[];
    private string? _active;
    private bool _ready,_busy,_closing,_allowClose;
    private long _stateRevision;
    public event Action<string>? FileSaved;
    public string Root=>_session.Root;

    public CodeWorkspaceWindow(string root,Func<string?,Task> verify,ElementTheme theme,
        Func<XamlRoot,IReadOnlyList<LocalEditorWorkspace.Document>,Action<string>,Task<string>> commit,
        Func<XamlRoot,IReadOnlyList<LocalEditorWorkspace.Document>,bool,Action<string>,Task<string>> publish,Action stopPublish)
    {
        _session=new(root);_browser=new(root);_verify=verify;_commit=commit;_publish=publish;_stopPublish=stopPublish;
        Title="Code workspace • "+Path.GetFileName(root);
        _layout.RequestedTheme=theme;_layout.RowSpacing=2;
        if(DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary) is {} display)
            AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(1420,display.WorkArea.Width),Math.Min(900,display.WorkArea.Height)));
        var icon=Path.Combine(AppContext.BaseDirectory,"Assets","Brand","RaayaGitDeploy.ico");if(File.Exists(icon))AppWindow.SetIcon(icon);
        _layout.RowDefinitions.Add(new(){Height=GridLength.Auto});
        _layout.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        _layout.RowDefinitions.Add(new(){Height=GridLength.Auto});
        AddMenu("File",("Save",()=>SaveCurrentAsync()),("Save all",()=>SaveAllAsync()),("Close tab",()=>CloseCurrentAsync()),("Close workspace",()=>RequestCloseAsync()));
        AddMenu("Edit",("Undo",()=>ToolAsync("undo")),("Redo",()=>ToolAsync("redo")),("Find",()=>ToolAsync("find")),("Replace",()=>ToolAsync("replace")));
        AddMenu("View",("Outline",()=>ToolAsync("outline")),("Word wrap",()=>ToolAsync("wrap")),("Minimap",()=>ToolAsync("minimap")),("Zoom in",()=>ToolAsync("zoomIn")),("Zoom out",()=>ToolAsync("zoomOut")),("Reset zoom",()=>ToolAsync("zoomReset")),("Command palette",()=>ToolAsync("palette")));
        AddMenu("Go",("Go to line",()=>ToolAsync("gotoLine")),("Fold all",()=>ToolAsync("fold")),("Unfold all",()=>ToolAsync("unfold")));
        AddMenu("Git",("Commit saved files…",()=>RunProjectActionAsync(false,false)));
        AddMenu("Publish",("Publish saved local files…",()=>RunProjectActionAsync(true,false)),
            ("Publish last editor commit…",()=>RunProjectActionAsync(true,true)),
            ("Stop after current transfer",()=>{_stopPublish();return Task.CompletedTask;}));
        _layout.Children.Add(_menu);
        var body=new Grid{ColumnSpacing=4};body.ColumnDefinitions.Add(new(){Width=new GridLength(255)});body.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var side=new Grid{Padding=new Thickness(5),RowSpacing=4};side.RowDefinitions.Add(new(){Height=GridLength.Auto});side.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        side.Children.Add(new TextBlock{Text="EXPLORER  •  "+Path.GetFileName(root),FontSize=12,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis});
        Grid.SetRow(_explorer,1);side.Children.Add(_explorer);body.Children.Add(side);
        var content=new Grid();content.RowDefinitions.Add(new(){Height=GridLength.Auto});content.RowDefinitions.Add(new(){Height=GridLength.Auto});content.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var strip=new ScrollViewer{Content=_tabs,HorizontalScrollMode=ScrollMode.Enabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollMode=ScrollMode.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
        content.Children.Add(strip);_breadcrumb.Margin=new Thickness(8,3,8,3);Grid.SetRow(_breadcrumb,1);content.Children.Add(_breadcrumb);Grid.SetRow(_web,2);content.Children.Add(_web);Grid.SetColumn(content,1);body.Children.Add(content);
        Grid.SetRow(body,1);_layout.Children.Add(body);_notice.Margin=new Thickness(8,3,8,3);Grid.SetRow(_notice,2);_layout.Children.Add(_notice);Content=_layout;
        _explorer.ItemClick+=async (_,args)=>{if(args.ClickedItem is ListViewItem {Tag:ProjectFileRow row})await ExplorerClickAsync(row);};
        RefreshExplorer();_breadcrumb.Text="Select a file from Explorer";_notice.Text="Loading offline editor…";
        _layout.Loaded+=async (_,_)=>await InitializeAsync();
        _layout.ActualThemeChanged+=async (_,_)=>{if(_ready)try{await SetThemeAsync();}catch(Exception ex){Notice(ex.Message);}};
        AppWindow.Closing+=WindowClosing;
        Closed+=(_,_)=>_initialized.TrySetResult(false);
    }
    public void ApplyTheme(ElementTheme theme)=>_layout.RequestedTheme=theme;
    private void Notice(string text)=>_notice.Text=text;
    private void AddMenu(string title,params (string Label,Func<Task> Run)[] items)
    {
        var menu=new MenuBarItem{Title=title};
        foreach(var entry in items){var item=new MenuFlyoutItem{Text=entry.Label};item.Click+=async (_,_)=>{try{await entry.Run();}catch(Exception ex){Notice(ex.Message);}};menu.Items.Add(item);}
        _menu.Items.Add(menu);
    }
    private void RefreshExplorer()
    {
        _explorer.Items.Clear();
        foreach(var row in _browser.Rows)
        {
            var label=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,Margin=new Thickness(row.Indent,0,0,0)};
            label.Children.Add(new FontIcon{Glyph=row.IsFolder?(row.IsExpanded?"\uE838":"\uE8B7"):row.IconGlyph,FontSize=13});
            if(!row.IsFolder)label.Children.Add(new TextBlock{Text=row.FormatIconLabel,FontSize=10,VerticalAlignment=VerticalAlignment.Center,Opacity=.75});
            label.Children.Add(new TextBlock{Text=row.Name,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
            var item=new ListViewItem{Tag=row,Content=label,MinHeight=27,Padding=new Thickness(2)};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item,row.RelativePath);
            ToolTipService.SetToolTip(item,row.RelativePath);_explorer.Items.Add(item);
        }
    }
    private async Task ExplorerClickAsync(ProjectFileRow row)
    {
        if(_busy||_closing)return;
        try{if(row.IsFolder){_browser.Toggle(row);RefreshExplorer();}else await OpenAsync(row.RelativePath);}
        catch(Exception ex){Notice(ex.Message);}
    }
    private async Task<string> ScriptAsync(string script)=>await _web.CoreWebView2.ExecuteScriptAsync("raayaEditor."+script);
    private static string J(string s)=>JsonSerializer.Serialize(s);
    private async Task CheckAsync(string script){if(await ScriptAsync(script)!="true")throw new InvalidOperationException("Offline editor could not complete the request.");}
    private Task SetThemeAsync()=>CheckAsync("configureWorkbench("+(_layout.ActualTheme==ElementTheme.Dark?"true":"false")+")");
    private async Task InitializeAsync()
    {
        if(_ready||_busy)return;_busy=true;
        try
        {
            var assets=Path.Combine(AppContext.BaseDirectory,"Assets","CodeEditor");
            await _web.EnsureCoreWebView2Async();var core=_web.CoreWebView2??throw new InvalidOperationException("WebView2 unavailable.");
            core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=true;core.Settings.AreDevToolsEnabled=false;core.Settings.AreDefaultContextMenusEnabled=false;
            core.SetVirtualHostNameToFolderMapping(EditorHost,assets,CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting+=(_,args)=>{if(_ready||args.Uri!=_url)args.Cancel=true;};
            core.NewWindowRequested+=(_,args)=>args.Handled=true;
            core.DownloadStarting+=(_,args)=>args.Cancel=true;
            core.PermissionRequested+=(_,args)=>args.State=CoreWebView2PermissionState.Deny;
            core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.Document);
            core.WebResourceRequested+=(_,args)=>{
                if(Uri.TryCreate(args.Request.Uri,UriKind.Absolute,out var resource)&&resource.Scheme==Uri.UriSchemeHttps&&resource.IsDefaultPort&&string.Equals(resource.Host,EditorHost,StringComparison.OrdinalIgnoreCase))return;
                args.Response=core.Environment.CreateWebResourceResponse(new Windows.Storage.Streams.InMemoryRandomAccessStream(),403,"Offline editor","Content-Length: 0");
            };
            core.WebMessageReceived+=async (_,args)=>{
                if(args.Source!=_url||!_ready||_busy||_closing)return;
                string message;try{message=args.TryGetWebMessageAsString();}catch{return;}
                // A delayed Ctrl+S from a previous tab cannot save the newly selected tab.
                if(_active is {} active && message=="save:"+active)await SaveCurrentAsync();
                else if(message=="changed")
                {
                    try{await RefreshDirtyAsync(ignoreIfBusy:true);}catch(Exception ex){Notice(ex.Message);}
                }
            };
            var files=new[]{"manifest.json","editor.js","editor.css","editor.worker.js","json.worker.js","css.worker.js","html.worker.js","ts.worker.js"};
            var monaco=files.All(f=>File.Exists(Path.Combine(assets,"monaco",f)))&&await NavigateAsync(core,MonacoUrl);
            if(!monaco&&!await NavigateAsync(core,AceUrl))throw new InvalidOperationException("Offline editor failed to load.");
            await SetThemeAsync();_ready=true;Notice(monaco?"Monaco • Local files • Manual save":"Ace fallback (Monaco unavailable) • Local files • Manual save");
            _initialized.TrySetResult(true);
        }
        catch(Exception ex){Notice(ex.Message);_initialized.TrySetResult(false);}
        finally{_busy=false;}
    }
    private async Task<bool> NavigateAsync(CoreWebView2 core,string url)
    {
        _url=url;var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Done(CoreWebView2 _,CoreWebView2NavigationCompletedEventArgs args){if(core.Source==url)completed.TrySetResult(args.IsSuccess);}
        core.NavigationCompleted+=Done;
        try{core.Navigate(url);if(!await completed.Task.WaitAsync(TimeSpan.FromSeconds(15)))return false;for(int i=0;i<30;i++){if(await core.ExecuteScriptAsync("typeof raayaEditor?.openDocument === 'function'")=="true")return true;await Task.Delay(100);}return false;}
        catch(Exception ex) when(ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException){return false;}
        finally{core.NavigationCompleted-=Done;}
    }
    public async Task OpenAsync(string path,bool restoring=false)
    {
        if(!restoring)Activate();if(!await _initialized.Task||_busy||_closing)return;
        _busy=true;try
        {
            if(_session.FindPath(path) is {} existing){await SelectCoreAsync(existing.Id);return;}
            if(ProjectFileBrowser.IsSensitivePath(path))
            {
                if(restoring)return;
                var confirm=new ContentDialog{XamlRoot=_layout.XamlRoot,Title="Open sensitive file?",Content="This file may contain private data or credentials. Open offline only if intended.",PrimaryButtonText="Open locally",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
                if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return;
            }
            await _verify(path);
            var doc=_session.Open(path);
            try{await CheckAsync($"openDocument({J(doc.Id)},{J(doc.File.Text)},{J(doc.Path)})");}
            catch{_session.Close(doc.Id);throw;}
            _active=doc.Id;await RefreshDirtyAsync();Notice("Local working copy • Save explicitly with Ctrl+S or File > Save.");
        }
        catch(Exception ex){Notice(ex.Message);}
        finally{_busy=false;}
    }
    internal (string[] Files,string? Active) CaptureSession()
    {
        var files=_session.Documents.Where(doc=>!ProjectFileBrowser.IsSensitivePath(doc.Path)).Select(doc=>doc.Path).ToArray();
        var active=_session.Documents.FirstOrDefault(doc=>doc.Id==_active)?.Path;
        return (files,files.Contains(active,StringComparer.OrdinalIgnoreCase)?active:null);
    }

    internal async Task RestoreTabsAsync(string[] files,string? active)
    {
        var skipped=0;
        foreach(var path in files.Take(LocalEditorWorkspace.MaximumDocuments))
        {
            await OpenAsync(path,restoring:true);
            if(_session.FindPath(path) is null)skipped++;
        }
        if(active is not null&&_session.FindPath(active) is {} selected)await SelectAsync(selected.Id);
        if(skipped>0)Notice($"Restored available local tabs. {skipped} file(s) could not be reopened.");
    }

    private async Task SelectCoreAsync(string id){_session.Get(id);await CheckAsync("selectDocument("+J(id)+")");_active=id;await RefreshDirtyAsync();}
    private async Task SelectAsync(string id){if(_busy||_closing)return;_busy=true;try{await SelectCoreAsync(id);}catch(Exception ex){Notice(ex.Message);}finally{_busy=false;}}
    private void RefreshTabs()
    {
        _tabs.Children.Clear();
        foreach(var doc in _session.Documents)
        {
            var group=new StackPanel{Orientation=Orientation.Horizontal,Spacing=0};
            var tab=new Button{Content=(doc.Id==_active?"▸ ":"")+Path.GetFileName(doc.Path)+(_dirty.Contains(doc.Id)?" •":""),Padding=new Thickness(8,4,8,4),MinHeight=30};
            if(doc.Id==_active)tab.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            ToolTipService.SetToolTip(tab,doc.Path);tab.Click+=async (_,_)=>await SelectAsync(doc.Id);
            var close=new Button{Content="×",Padding=new Thickness(6,4,6,4),MinHeight=30};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close,"Close "+doc.Path);close.Click+=async (_,_)=>await CloseTabAsync(doc.Id);
            group.Children.Add(tab);group.Children.Add(close);_tabs.Children.Add(group);
        }
        _breadcrumb.Text=_active is null?"Select a file from Explorer":"LOCAL  /  "+_session.Get(_active).Path;
    }
    private async Task RefreshDirtyAsync(bool ignoreIfBusy=false)
    {
        var revision=++_stateRevision;var raw=await ScriptAsync("workspaceState()");
        if(revision!=_stateRevision||(ignoreIfBusy&&(_busy||_closing)))return;
        using var state=JsonDocument.Parse(raw);
        if(state.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidOperationException("Unable to inspect dirty tabs.");
        var ids=new HashSet<string>();var dirty=new HashSet<string>();
        foreach(var item in state.RootElement.EnumerateArray()){var id=item.GetProperty("id").GetString()??"";_session.Get(id);if(!ids.Add(id))throw new InvalidOperationException("Invalid editor tab state.");if(item.GetProperty("dirty").GetBoolean())dirty.Add(id);}
        if(ids.Count!=_session.Documents.Count)throw new InvalidOperationException("Editor tab state is incomplete.");
        _dirty.Clear();_dirty.UnionWith(dirty);RefreshTabs();
    }
    private async Task<bool> SaveCoreAsync(string id)
    {
        var doc=_session.Get(id);
        var text=JsonSerializer.Deserialize<string>(await ScriptAsync("readDocument("+J(id)+")"))??throw new InvalidOperationException("Buffer is unavailable or exceeds 256 KiB.");
        await _verify(doc.Path);var changed=text!=doc.File.Text;doc.File.Save(text);
        if(changed)FileSaved?.Invoke(doc.Path);
        await CheckAsync($"markDocumentSaved({J(id)},{J(text)})");
        Notice("Saved "+doc.Path+" • No commit, push or upload.");return true;
    }
    private async Task<bool> SaveSelectionAsync(bool all)
    {
        if(!_ready||_busy||_closing)return false;
        _busy=true;try
        {
            await CheckAsync("setBusy(true)");await RefreshDirtyAsync();
            var ids=all?_session.Documents.Where(d=>_dirty.Contains(d.Id)).Select(d=>d.Id).ToArray():_active is {} id?new[]{id}:Array.Empty<string>();
            foreach(var selected in ids)await SaveCoreAsync(selected);
            await RefreshDirtyAsync();return true;
        }
        catch(Exception ex){Notice(ex.Message);return false;}
        finally{try{await CheckAsync("setBusy(false)");}catch(Exception ex){Notice(ex.Message);}_busy=false;}
    }
    private Task SaveCurrentAsync()=>SaveSelectionAsync(false);
    private Task SaveAllAsync()=>SaveSelectionAsync(true);
    private async Task ToolAsync(string name){if(_ready&&!_busy&&!_closing)await CheckAsync("tool("+J(name)+")");}
    private Task CloseCurrentAsync()=>_active is {} id?CloseTabAsync(id):Task.CompletedTask;
    private async Task<bool> ConfirmDirtyAsync(string title,string detail,Func<Task> save)
    {
        var confirm=new ContentDialog{XamlRoot=_layout.XamlRoot,Title=title,Content=detail,PrimaryButtonText="Save and close",SecondaryButtonText="Discard and close",CloseButtonText="Keep editing",DefaultButton=ContentDialogButton.Close};
        var result=await confirm.ShowAsync();if(result==ContentDialogResult.None)return false;if(result==ContentDialogResult.Primary)await save();return true;
    }
    private async Task CloseTabAsync(string id)
    {
        if(!_ready||_busy||_closing)return;_busy=true;
        try
        {
            await CheckAsync("setBusy(true)");await RefreshDirtyAsync();
            if(_dirty.Contains(id)&&!await ConfirmDirtyAsync("Unsaved edits",_session.Get(id).Path,async()=>{await SaveCoreAsync(id);} ))return;
            await CheckAsync("closeDocument("+J(id)+")");_session.Close(id);if(_active==id)_active=_session.Documents.FirstOrDefault()?.Id;
            await RefreshDirtyAsync();
        }
        catch(Exception ex){Notice(ex.Message);}
        finally{try{await CheckAsync("setBusy(false)");}catch(Exception ex){Notice(ex.Message);}_busy=false;}
    }
    private async void WindowClosing(AppWindow _,AppWindowClosingEventArgs args)
    {
        if(_allowClose||(!_busy&&_session.Documents.Count==0))return;
        args.Cancel=true;await RequestCloseAsync();
    }
    public async Task<bool> RequestCloseAsync()
    {
        if(_busy||_closing)return false;
        if(_session.Documents.Count==0){_allowClose=true;Close();return true;}
        _closing=true;
        try
        {
            await CheckAsync("setBusy(true)");await RefreshDirtyAsync();
            if(_dirty.Count>0&&!await ConfirmDirtyAsync("Unsaved workspace edits",$"{_dirty.Count} unsaved files. Save all explicitly, discard or keep editing.",async()=>{foreach(var doc in _session.Documents.Where(d=>_dirty.Contains(d.Id)))await SaveCoreAsync(doc.Id);} ))return false;
            _allowClose=true;Close();return true;
        }
        catch(Exception ex){Notice(ex.Message);return false;}
        finally{if(!_allowClose)try{await CheckAsync("setBusy(false)");}catch(Exception ex){Notice(ex.Message);}_closing=false;}
    }
}
