using global::Android.App;
using global::Android.Content;
using Color=global::Android.Graphics.Color;
using global::Android.OS;
using global::Android.Text;
using global::Android.Views;
using global::Android.Widget;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Security;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Android;

[Activity(Label="رایا گیت دیپلوی",MainLauncher=true,Exported=true,Theme="@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges=global::Android.Content.PM.ConfigChanges.Orientation|global::Android.Content.PM.ConfigChanges.ScreenSize)]
public sealed partial class DirectProjectsActivity:Activity
{
    private readonly CancellationTokenSource _life=new();
    private DirectProjectWorkspace _workspace=null!;
    private DirectGitHubAccountManager _accounts=null!;
    private IReadOnlyList<DirectGitHubAccount> _connections=[];
    private HashSet<long> _connectedIds=[];
    private bool _accountConnected=>_connectedIds.Count>0;
    private bool _accountEditing;
    private long? _editingConnectionId;
    private long? _settingsConnectionId;
    private string _accountReturnPage="home",_settingsReturnPage="project",_historyReturnPage="home",_hostsReturnPage="home";
    private ServerProfile? _editingHost;
    private DirectProject? _historyScope;
    private JsonServerProfileStore _profiles=null!;
    private JsonDeploymentHistoryStore _history=null!;
    private AndroidFtpSecretStore _ftpSecrets=null!;
    private AndroidSshSecretStore _sshSecrets=null!;
    private RemoteTransportRouter _transport=null!;
    private FtpRemoteTransport _ftpTransport=null!;
    private HttpClient _http=null!;
    private DirectProject? _project;
    private IReadOnlyList<DirectProject> _projects=[];
    private IReadOnlyList<ServerProfile> _servers=[];
    private IReadOnlyList<DirectGitHubBranch> _branches=[];
    private IReadOnlyList<DirectGitHubCommit> _commits=[];
    private int _historyPage;
    private bool _historyHasMore;
    private int? _restoreScrollY;
    private readonly HashSet<string> _selected=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,DirectGitHubCommitFiles> _files=new(StringComparer.OrdinalIgnoreCase);
    private readonly DirectSessionCache _sessionCache=new();
    private readonly Dictionary<string,DirectPublicationResult> _checks=new(StringComparer.OrdinalIgnoreCase);
    private LinearLayout _root=null!,_header=null!,_body=null!,_bottom=null!,_notice=null!;
    private ScrollView _scroll=null!;
    private ProgressBar _progress=null!;
    private TextView _progressCaption=null!;
    private Handler _handler=null!;
    private string _page="home",_tab="git",_theme="system";
    private bool _busy,_dark=true;
    private int? _aheadCount;
    private byte[]? _pendingKey;
    private TextView? _keyLabel;
    private int _noticeId;
    private global::Android.Graphics.Typeface? _regularFont,_headingFont;
    private bool _fontsLoaded;
    private const int KeyPicker=201;
    private string PrivatePath=>FilesDir?.AbsolutePath??throw new InvalidOperationException("Private storage unavailable.");
    private string CachePath=>CacheDir?.AbsolutePath??throw new InvalidOperationException("Cache unavailable.");
    private ISharedPreferences Preferences=>GetSharedPreferences("raaya_projects_ui",FileCreationMode.Private)!;
    private Color Bg=>Color.ParseColor(_dark?"#0b1120":"#f2f5f9");
    private Color Card=>Color.ParseColor(_dark?"#121e31":"#ffffff");
    private Color Surface=>Color.ParseColor(_dark?"#18263c":"#e9eff5");
    private Color Line=>Color.ParseColor(_dark?"#25364d":"#d6e0e9");
    private Color Blue=>Color.ParseColor(_dark?"#a8c8ff":"#245cb2");
    private Color Ink=>Color.ParseColor(_dark?"#eaf1ff":"#172437");
    private Color Muted=>Color.ParseColor(_dark?"#9cacc4":"#52647a");
    private Color Accent=>Color.ParseColor(_dark?"#69e8c9":"#066b59");
    private int Dp(int value)=>(int)(value*(Resources?.DisplayMetrics?.Density??1f)+.5f);
    private static string Short(string? sha)=>string.IsNullOrEmpty(sha)?"—":sha[..Math.Min(8,sha.Length)];

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);_handler=new Handler(Looper.MainLooper!);
        _workspace=new(Path.Combine(PrivatePath,"direct-projects.json"));_profiles=new(Path.Combine(PrivatePath,"direct-server-profiles.json"));
        _history=new(Path.Combine(PrivatePath,"direct-deployment-history.json"));_ftpSecrets=new(this);_sshSecrets=new(this);
        _ftpTransport=new FtpRemoteTransport(p=>new FluentFtpClientAdapter(p.FtpsCertificateSha256,p.FtpsCertificateAutoPinned),_ftpSecrets,_profiles);
        _transport=new RemoteTransportRouter(new Dictionary<ServerTransportKind,IRemoteTransport>{
            [ServerTransportKind.Ftp]=_ftpTransport,[ServerTransportKind.Ftps]=_ftpTransport,[ServerTransportKind.Sftp]=new AndroidSftpRemoteTransport(_sshSecrets)});
        _http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(60)};
        _accounts=new(_http,new DirectGitHubAccountStore(Path.Combine(PrivatePath,"managed-github-account.json")),id=>AndroidAccessTokenStoreFactory.CreateForManagedGitHub(this,id));
        _theme=Preferences.GetString("theme","system")??"system";ApplyTheme();Render();
        _=RunAsync("خواندن پروژه‌ها",ReloadAsync);
    }

    private void ApplyTheme()
    {
        _dark=_theme=="dark"||(_theme=="system"&&(Resources?.Configuration?.UiMode&global::Android.Content.Res.UiMode.NightMask)==global::Android.Content.Res.UiMode.NightYes);
        Window?.SetStatusBarColor(Card);Window?.SetNavigationBarColor(Card);
        if(Window?.DecorView is View decor)
        {
            var flags=_dark?0:(int)SystemUiFlags.LightStatusBar;
            if(Build.VERSION.SdkInt>=BuildVersionCodes.O&&!_dark)flags|=(int)SystemUiFlags.LightNavigationBar;
            decor.SystemUiVisibility=(StatusBarVisibility)flags;
        }
    }
    private LinearLayout Column()=>new(this){Orientation=Orientation.Vertical,LayoutDirection=global::Android.Views.LayoutDirection.Rtl};
    private LinearLayout Row(){var row=new LinearLayout(this){Orientation=Orientation.Horizontal,LayoutDirection=global::Android.Views.LayoutDirection.Rtl};row.SetGravity(GravityFlags.CenterVertical);return row;}
    private global::Android.Graphics.Typeface Font(bool heading=false)
    {
        if(!_fontsLoaded)
        {
            _fontsLoaded=true;
            // Keep the native system font as a fallback if an asset cannot be loaded.
            try
            {
                _regularFont=global::Android.Graphics.Typeface.CreateFromAsset(Assets!,"Fonts/Vazirmatn-Regular.ttf");
                _headingFont=global::Android.Graphics.Typeface.CreateFromAsset(Assets!,"Fonts/Vazirmatn-SemiBold.ttf");
            }
            catch { }
        }
        return heading?(_headingFont??global::Android.Graphics.Typeface.DefaultBold!):(_regularFont??global::Android.Graphics.Typeface.Default!);
    }
    private TextView Text(string text,float size=13,bool muted=false)
    {
        var v=new TextView(this){Text=text,TextSize=size,Typeface=Font(),TextDirection=TextDirection.Rtl,TextAlignment=TextAlignment.Gravity,Gravity=GravityFlags.Right|GravityFlags.CenterVertical};v.SetTextColor(muted?Muted:Ink);
        v.SetPadding(Dp(2),Dp(2),Dp(2),Dp(2));return v;
    }
    private global::Android.Graphics.Drawables.GradientDrawable Shape(Color fill,int radius=14)
    {
        var shape=new global::Android.Graphics.Drawables.GradientDrawable();shape.SetColor(fill);shape.SetCornerRadius(Dp(radius));return shape;
    }
    private TextView Heading(string text,float size=18)
    {
        var label=Text(text,size);label.Typeface=Font(true);return label;
    }
    private TextView Ltr(string text,float size=11,bool muted=true)
    {
        var label=Text(text,size,muted);label.TextDirection=TextDirection.Ltr;label.TextAlignment=TextAlignment.Gravity;label.Gravity=GravityFlags.Left;return label;
    }
    private global::Android.Graphics.Drawables.GradientDrawable Bordered(Color fill,int radius=14,Color? stroke=null)
    {
        var shape=Shape(fill,radius);shape.SetStroke(Dp(1),stroke??Line);return shape;
    }
    private void Rule(LinearLayout layout)
    {
        var rule=new View(this);rule.SetBackgroundColor(Line);
        var lp=new LinearLayout.LayoutParams(-1,Dp(1));lp.SetMargins(0,Dp(8),0,Dp(8));layout.AddView(rule,lp);
    }
    private AlertDialog.Builder DialogBuilder()=>new(this,_dark?global::Android.Resource.Style.ThemeMaterialDialogAlert:global::Android.Resource.Style.ThemeMaterialLightDialogAlert);
    private TextView Tag(string text,Color color,Color fill)
    {
        var t=Text(text,11);t.SetTextColor(color);t.Background=Shape(fill,7);t.SetPadding(Dp(8),Dp(4),Dp(8),Dp(4));return t;
    }
    private global::Android.Graphics.Drawables.GradientDrawable CommitCardShape(bool selected)
    {
        var fill=Bordered(Card);
        if(selected){fill.SetColor(Color.ParseColor(_dark?"#203953":"#dcefe9"));fill.SetStroke(Dp(2),Accent);}
        return fill;
    }
    private (Color Fill,Color Text,Color Border) PublicationPalette(DirectPublicationState state)
    {
        var colors=(state,_dark) switch
        {
            (DirectPublicationState.Published,false)=>("#EAF7ED","#176D3E","#BDE4C7"),
            (DirectPublicationState.Published,true)=>("#183B32","#7BE3B0","#31664A"),
            (DirectPublicationState.Partial,false)=>("#FFF4D9","#805600","#E7D29D"),
            (DirectPublicationState.Partial,true)=>("#41341B","#FFDA84","#715A2A"),
            (DirectPublicationState.NotPublished,false)=>("#FDEBEC","#9C3038","#EDC4C8"),
            (DirectPublicationState.NotPublished,true)=>("#42262D","#FFB3B7","#754049"),
            (_,false)=>("#F0F3F7","#465468","#D2DCE8"),
            _=>("#1A283B","#B6C5D8","#34455C")
        };
        return (Color.ParseColor(colors.Item1),Color.ParseColor(colors.Item2),Color.ParseColor(colors.Item3));
    }
    private void StyleStatus(Button button,DirectPublicationState state)
    {
        var palette=PublicationPalette(state);var states=new global::Android.Graphics.Drawables.StateListDrawable();
        states.AddState(new[]{global::Android.Resource.Attribute.StatePressed},Bordered(Surface,10,palette.Text));
        states.AddState(Array.Empty<int>(),Bordered(palette.Fill,10,palette.Border));
        button.Background=states;button.SetTextColor(palette.Text);
        button.TextSize=12;button.Typeface=Font(true);
    }
    private LinearLayout Box(LinearLayout parent)
    {
        var card=Column();card.Background=Bordered(Card,15);card.SetPadding(Dp(13),Dp(11),Dp(13),Dp(11));
        var lp=new LinearLayout.LayoutParams(-1,-2);lp.SetMargins(0,Dp(5),0,Dp(5));parent.AddView(card,lp);return card;
    }
    private Button Button(string label,Action action,bool primary=false,bool allowWhileBusy=false)
    {
        var b=new Button(this){Text=label,TextSize=12,Typeface=Font(primary)};b.SetMinHeight(Dp(44));b.SetAllCaps(false);
        b.SetTextColor(new global::Android.Content.Res.ColorStateList(
            new[]{new[]{-global::Android.Resource.Attribute.StateEnabled},Array.Empty<int>()},
            new[]{Muted.ToArgb(),(primary?(_dark?Color.ParseColor("#072c25"):Color.White):Ink).ToArgb()}));
        var normal=primary?Shape(Accent,11):Bordered(Card,11);
        var states=new global::Android.Graphics.Drawables.StateListDrawable();
        states.AddState(new[]{-global::Android.Resource.Attribute.StateEnabled},Bordered(Surface,11));
        states.AddState(new[]{global::Android.Resource.Attribute.StatePressed},primary?Shape(Accent,11):Bordered(Surface,11,Accent));
        states.AddState(Array.Empty<int>(),normal);b.Background=states;
        b.StateListAnimator=null;
        b.SetPadding(Dp(8),Dp(4),Dp(8),Dp(4));
        b.Click+=(_,_)=>{if(!_busy||allowWhileBusy)action();};return b;
    }
    private ImageButton IconButton(int resource,string label,Action action,bool allowWhileBusy=false)
    {
        var b=new ImageButton(this){ContentDescription=label,Background=Bordered(Card,11)};
        b.SetImageResource(resource);b.SetColorFilter(Ink);b.SetScaleType(ImageView.ScaleType.CenterInside);
        b.SetPadding(Dp(10),Dp(10),Dp(10),Dp(10));b.StateListAnimator=null;b.Click+=(_,_)=>{if(!_busy||allowWhileBusy)action();};return b;
    }
    private View ToolbarAction(int icon,string label,Action action,bool enabled)
    {
        var row=Row();row.LayoutDirection=global::Android.Views.LayoutDirection.Ltr;row.SetGravity(GravityFlags.Center);
        var states=new global::Android.Graphics.Drawables.StateListDrawable();
        states.AddState(new[]{-global::Android.Resource.Attribute.StateEnabled},Bordered(Surface,10));
        states.AddState(new[]{global::Android.Resource.Attribute.StatePressed},Bordered(Surface,10,Accent));
        states.AddState(Array.Empty<int>(),Bordered(Card,10));
        row.Background=states;row.ContentDescription=label;row.Clickable=enabled;row.Focusable=enabled;row.Enabled=enabled;
        var graphic=new ImageView(this);graphic.SetImageResource(icon);graphic.SetColorFilter(enabled?Accent:Muted);graphic.ImportantForAccessibility=ImportantForAccessibility.No;
        row.AddView(graphic,new LinearLayout.LayoutParams(Dp(20),Dp(20)));
        var text=Ltr(label,14,!enabled);text.Typeface=Font(true);text.SetPadding(Dp(6),0,0,0);text.ImportantForAccessibility=ImportantForAccessibility.No;row.AddView(text);
        row.Click+=(_,_)=>{if(enabled&&!_busy)action();};return row;
    }
    private void AddEqualAction(LinearLayout row,View control,int height=44,int gap=8)
    {
        if(row.ChildCount>0)row.AddView(new Space(this),new LinearLayout.LayoutParams(Dp(gap),1));
        row.AddView(control,new LinearLayout.LayoutParams(0,Dp(height),1));
    }
    private void AddButton(LinearLayout layout,string label,Action action,bool primary=false)
    {
        var b=Button(label,action,primary);var lp=new LinearLayout.LayoutParams(-1,Dp(46));lp.SetMargins(0,Dp(3),0,Dp(3));layout.AddView(b,lp);
    }

    private void Render()
    {
        if(_life.IsCancellationRequested)return;
        _root=Column();_root.SetFitsSystemWindows(true);_root.SetBackgroundColor(Bg);_header=Row();_header.SetBackgroundColor(Card);
        _header.SetPadding(Dp(13),Dp(5),Dp(13),Dp(5));_root.AddView(_header,new LinearLayout.LayoutParams(-1,Dp(56)));
        if(_page!="home")
        {
            var back=IconButton(Resource.Drawable.ui_back,"بازگشت",Back);_header.AddView(back,new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        }
        else
        {
            var brand=new ImageView(this); brand.SetImageResource(Resource.Drawable.brand_mark);
            brand.ContentDescription="رایا گیت دیپلوی";
            _header.AddView(brand,new LinearLayout.LayoutParams(Dp(38),Dp(38)));
        }
        var brandText=Column();brandText.SetPadding(Dp(9),0,Dp(9),0);brandText.SetGravity(GravityFlags.Right);
        brandText.AddView(Heading(_page switch{"home"=>"رایا گیت دیپلوی","settings"=>"تنظیمات پروژه","account"=>"مدیریت اتصال گیت","history"=>"تاریخچه انتقال‌ها","hosts"=>"مدیریت اتصال هاست","host-editor"=>"اتصال هاست",_=>_project?.Name??"پروژه"},15));
        var subtitle=_page switch{"home"=>"Git → Host","settings"=>_project?.Name??"پروژه جدید","account"=>"حساب‌ها و توکن‌های GitHub","history"=>_historyScope?.Name??"همه پروژه‌ها","hosts"=>"اتصال‌های مشترک","host-editor"=>_editingHost?.DisplayName??"اتصال جدید",_=>_project?.Repository??""};
        brandText.AddView(Text(subtitle,10,true),new LinearLayout.LayoutParams(-1,-2));_header.AddView(brandText,new LinearLayout.LayoutParams(0,-2,1));
        var menu=IconButton(Resource.Drawable.ui_menu,"منو",Menu);_header.AddView(menu,new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        var headerLine=new View(this);headerLine.SetBackgroundColor(Line);_root.AddView(headerLine,new LinearLayout.LayoutParams(-1,Dp(1)));
        _progress=new ProgressBar(this,null,global::Android.Resource.Attribute.ProgressBarStyleHorizontal){Max=100,Indeterminate=true,Visibility=ViewStates.Gone};
        _progress.ProgressTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
        _progress.IndeterminateTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
        _root.AddView(_progress,new LinearLayout.LayoutParams(-1,Dp(4)));
        _progressCaption=Text("",12,true);_progressCaption.Visibility=ViewStates.Gone;_root.AddView(_progressCaption);
        _notice=Row();_notice.SetPadding(Dp(10),0,Dp(10),0);_notice.Visibility=ViewStates.Gone;_root.AddView(_notice);
        _scroll=new ScrollView(this){FillViewport=true};_body=Column();_body.SetPadding(Dp(15),Dp(12),Dp(15),Dp(12));_scroll.AddView(_body);
        _root.AddView(_scroll,new LinearLayout.LayoutParams(-1,0,1));
        _bottom=Column();_bottom.SetBackgroundColor(Card);_bottom.SetPadding(Dp(15),Dp(7),Dp(15),Dp(7));
        var bottomLine=new View(this);bottomLine.SetBackgroundColor(Line);_root.AddView(bottomLine,new LinearLayout.LayoutParams(-1,Dp(1)));_root.AddView(_bottom);
        SetContentView(_root);
        if(_page=="home")Home();else if(_page=="project")Project();else if(_page=="settings")Settings();else if(_page=="account")AccountSettings();else if(_page=="hosts")HostConnections();else if(_page=="host-editor")HostConnectionEditor();else _body.AddView(Text("در حال خواندن تاریخچه…",14,true));
        if(_restoreScrollY is int position){_restoreScrollY=null;var scroll=_scroll;scroll.Post(()=>scroll.ScrollTo(0,position));}
    }
    private void Show(string page){_page=page;if(page=="home"){if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;}_project=null;}Render();}
    private void Back()
    {
        if(_busy)return;
        if(_page=="host-editor"){if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;} _editingHost=null;Show("hosts");return;}
        if(_page=="hosts"){if(_hostsReturnPage=="history")OpenHistory(_historyScope,_historyReturnPage);else Show(_hostsReturnPage);return;}
        if(_page=="account"){if(_accountEditing){_accountEditing=false;_editingConnectionId=null;Render();return;}if(_accountReturnPage=="history")OpenHistory(_historyScope,_historyReturnPage);else Show(_accountReturnPage);return;}
        if(_page=="history"){var previous=_historyReturnPage;_historyScope=null;Show(previous=="project"&&_project is null?"home":previous);return;}
        if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;}
        Show(_page=="settings"&&_project is not null?_settingsReturnPage:"home");
    }
    private void OpenProjectSettings(DirectProject project,string returnPage)
    {
        if(returnPage=="home"){if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;}ResetCommitHistory();_files.Clear();_selected.Clear();_checks.Clear();}
        _project=project;_settingsConnectionId=project.GitHubAccountId;_settingsReturnPage=returnPage;_tab="git";Show("settings");
    }
    private void OpenHistory(DirectProject? scope,string returnPage)
    {
        _historyScope=scope;_historyReturnPage=returnPage=="history"?_historyReturnPage:returnPage;
        _page="history";Render();_=RunAsync("دریافت تاریخچه",HistoryAsync,false);
    }
    public override void OnBackPressed(){if(!_busy){if(_page=="home")base.OnBackPressed();else Back();}}
    private void Menu()
    {
        if(_busy)return;
        var dialog=new Dialog(this);
        dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var sheet=Column();sheet.Background=Shape(Card,0);sheet.SetPadding(Dp(16),Dp(16),Dp(16),Dp(12));
        var head=Row();var brand=new ImageView(this);brand.SetImageResource(Resource.Drawable.brand_mark);head.AddView(brand,new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        var titles=Column();titles.SetPadding(Dp(9),0,Dp(5),0);titles.AddView(Heading("رایا گیت دیپلوی",16));titles.AddView(Text("انتشار سریع پروژه‌ها",11,true));head.AddView(titles,new LinearLayout.LayoutParams(0,-2,1));
        head.AddView(IconButton(Resource.Drawable.ui_close,"بستن منو",dialog.Dismiss),new LinearLayout.LayoutParams(Dp(44),Dp(44)));sheet.AddView(head);
        Rule(sheet);
        var scroll=new ScrollView(this){FillViewport=false};var navigation=Column();scroll.AddView(navigation);sheet.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        navigation.AddView(Text("برنامه",11,true));
        void Item(int icon,string title,Action action)
        {
            var row=Row();row.SetPadding(Dp(6),Dp(4),Dp(6),Dp(4));
            var graphic=new ImageView(this){Background=Shape(Surface,8)};graphic.SetImageResource(icon);graphic.SetColorFilter(Accent);graphic.SetScaleType(ImageView.ScaleType.CenterInside);graphic.SetPadding(Dp(7),Dp(7),Dp(7),Dp(7));row.AddView(graphic,new LinearLayout.LayoutParams(Dp(34),Dp(34)));
            var label=Text(title,13);label.SetPadding(Dp(10),Dp(4),Dp(3),Dp(4));row.AddView(label,new LinearLayout.LayoutParams(0,-2,1));
            var arrow=new ImageView(this);arrow.SetImageResource(Resource.Drawable.ui_forward);arrow.SetColorFilter(Muted);row.AddView(arrow,new LinearLayout.LayoutParams(Dp(18),Dp(18)));
            row.Clickable=true;row.Focusable=true;row.ContentDescription=title;
            row.Background=_page=="home"&&title=="پروژه‌ها"?Shape(Surface,10):Shape(Color.Transparent,10);
            row.Click+=(_,_)=>{dialog.Dismiss();action();};var lp=new LinearLayout.LayoutParams(-1,Dp(48));lp.BottomMargin=Dp(3);navigation.AddView(row,lp);
        }
        Item(Resource.Drawable.ui_folder,"پروژه‌ها",()=>Show("home"));
        Item(Resource.Drawable.ui_git,"مدیریت اتصال گیت",()=>OpenAccount(_page=="account"?_accountReturnPage:_page));
        Item(Resource.Drawable.ui_settings,"مدیریت اتصال هاست",()=>OpenHosts(_page is "hosts" or "host-editor"?_hostsReturnPage:_page));
        Item(Resource.Drawable.ui_history,"تاریخچه همه پروژه‌ها",()=>OpenHistory(null,_page));
        Item(Resource.Drawable.ui_theme,"تم برنامه",ThemeDialog);
        Rule(sheet);
        var footer=Column();footer.Background=Shape(Color.White,10);footer.SetPadding(Dp(9),Dp(7),Dp(9),Dp(7));
        var logo=new ImageView(this){ContentDescription="رایاسان"};logo.SetImageResource(Resource.Drawable.raayasun_logo);logo.SetScaleType(ImageView.ScaleType.FitCenter);footer.AddView(logo,new LinearLayout.LayoutParams(-1,Dp(42)));sheet.AddView(footer);
        dialog.SetContentView(sheet);
        if(dialog.Window is Window window)
        {
            window.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(Color.Transparent));
            window.SetGravity(GravityFlags.Left|GravityFlags.Top);
            window.SetWindowAnimations(Resource.Style.RaayaDrawerAnimation);
            window.SetDimAmount(.42f);
        }
        dialog.Show();
        if(dialog.Window is Window displayed)
        {
            var metrics=Resources!.DisplayMetrics!;
            displayed.SetLayout(Math.Min(metrics.WidthPixels-Dp(40),Dp(325)),-1);
        }
    }
    private void ThemeDialog()
    {
        string[] labels=["مطابق گوشی","روشن","تیره"], values=["system","light","dark"];
        DialogBuilder().SetTitle("تم برنامه").SetSingleChoiceItems(labels,Array.IndexOf(values,_theme),(_,e)=>{
            _theme=values[e.Which];Preferences.Edit()!.PutString("theme",_theme)!.Apply();ApplyTheme();Render();
        }).SetPositiveButton("بستن",(_,_)=>{}).Show();
    }
    private async Task RunAsync(string caption,Func<CancellationToken,Task> action,bool rerender=true)
    {
        if(_busy||_life.IsCancellationRequested)return;_busy=true;Progress(caption,null);
        string? failure=null;
        try{await action(_life.Token);}
        catch(global::System.OperationCanceledException)when(_life.IsCancellationRequested){return;}
        catch(DirectGitHubAuthenticationException)
        {
            failure="توکن معتبر نیست یا منقضی شده. حساب GitHub را بررسی کنید.";_sessionCache.Clear();_files.Clear();ResetCommitHistory();
            try{await RefreshAccountLocalAsync(_life.Token);}catch{_connectedIds.Clear();}
        }
        catch(ArgumentException ex){failure=ex.ParamName switch{
            "name"=>"نام پروژه را وارد کنید (حداکثر ۱۲۰ نویسه).",
            "repository"=>"مخزن را به شکل owner/repo یا لینک معتبر github.com وارد کنید.",
            "branch"=>"نام شاخه را وارد کنید.",
            "githubUser"=>"نام کاربری معتبر GitHub را وارد کنید.",
            _=>ex.Message};}
        catch(HttpRequestException ex){failure=ex.StatusCode switch{
            global::System.Net.HttpStatusCode.NotFound=>"مخزن یا شاخه پیدا نشد؛ دسترسی توکن را بررسی کنید.",
            global::System.Net.HttpStatusCode.Forbidden or global::System.Net.HttpStatusCode.TooManyRequests=>"دسترسی مخزن یا محدودیت درخواست GitHub را بررسی کنید.",
            _=>"ارتباط با GitHub یا هاست برقرار نشد."};}
        catch(FtpsCertificateRejectedException ex){failure=TlsFailureMessage(ex.Reason);}
        catch(global::System.Security.Authentication.AuthenticationException){failure=TlsFailureMessage(RemoteTlsFailureReason.HandshakeUnknown);}
        catch(InvalidOperationException ex){failure=ex.Message;}
        catch(Exception){failure="عملیات انجام نشد. اتصال، دسترسی و تنظیمات پروژه را بررسی کنید.";}
        finally{_busy=false;if(!_life.IsCancellationRequested){if(rerender&&(failure is null||(_page!="settings"&&_page!="host-editor"&&(_page!="account"||!_accountEditing))))Render();_progress.Visibility=ViewStates.Gone;_progressCaption.Visibility=ViewStates.Gone;if(failure is not null){_queuedNotice=null;Notice(failure,true);}else if(_queuedNotice is not null){var message=_queuedNotice;_queuedNotice=null;Notice(message,warning:_queuedNoticeWarning);_queuedNoticeWarning=false;}}}
    }
    private string? _queuedNotice;
    private bool _queuedNoticeWarning;
    private void Result(string text,bool warning=false){_queuedNotice=text;_queuedNoticeWarning=warning;}
    private void Progress(string caption,int? percent)
    {
        if(!_busy||_life.IsCancellationRequested)return;
        _progress.Visibility=ViewStates.Visible;_progressCaption.Visibility=ViewStates.Visible;_progressCaption.Text=caption;
        _progress.Indeterminate=percent is null;if(percent is int n)_progress.Progress=Math.Clamp(n,0,100);
    }
    private void Notice(string text,bool error=false,bool warning=false)
    {
        _notice.RemoveAllViews();_notice.Background=Shape(error?Color.ParseColor("#a13a47"):warning?Color.ParseColor(_dark?"#594519":"#fff0c7"):(_dark?Color.ParseColor("#18483d"):Color.ParseColor("#d1f4e7")));
        var message=Text(text,12); if(error)message.SetTextColor(Color.White);message.SetPadding(Dp(9),Dp(7),Dp(7),Dp(7));
        _notice.AddView(message,new LinearLayout.LayoutParams(0,-2,1));var close=Button("×",()=>_notice.Visibility=ViewStates.Gone);close.ContentDescription="بستن پیام";close.Background=Shape(Color.Transparent,8);close.SetTextColor(error?Color.White:Ink);
        // Dismiss also while a different operation is running.
        close.Click+=(_,_)=>_notice.Visibility=ViewStates.Gone;
        _notice.AddView(close,new LinearLayout.LayoutParams(Dp(44),Dp(44)));_notice.Visibility=ViewStates.Visible;
        var id=++_noticeId;_handler.PostDelayed(()=>{if(id==_noticeId&&!_life.IsCancellationRequested)_notice.Visibility=ViewStates.Gone;},10000);
    }
    private async Task ReloadAsync(CancellationToken ct)
    {
        _projects=await _workspace.LoadAsync(ct);_servers=await _profiles.LoadAsync(ct);
        var history=await _history.LoadAsync(ct);bool migrated=false;
        foreach(var project in _projects.Where(p=>p.Destination is null))
        {
            var host=_servers.SingleOrDefault(h=>h.Id==project.ProfileId);
            if(host is not null&&DirectProjectDestination.Legacy(project,host,_projects,history) is { } destination)
            {
                await _workspace.SaveAsync(project with{Destination=destination},ct);migrated=true;
            }
        }
        if(migrated)_projects=await _workspace.LoadAsync(ct);
        if(_project is { } current)_project=_projects.SingleOrDefault(p=>p.Id==current.Id)??current;
        await RefreshAccountLocalAsync(ct);
    }
    private async Task RefreshAccountLocalAsync(CancellationToken ct)
    {
        var next=await _accounts.LoadAllAsync(ct);var connected=new HashSet<long>();
        foreach(var account in next)if(await _accounts.HasTokenAsync(account,ct))connected.Add(account.Id);
        if(!_connectedIds.SetEquals(connected))_sessionCache.Clear();
        _connections=next;_connectedIds=connected;
    }
    private DirectGitHubAccount? Connection(long? id)=>id is long key?_connections.FirstOrDefault(x=>x.Id==key):null;
    private bool Connected(DirectGitHubAccount? account)=>account is not null&&_connectedIds.Contains(account.Id);
    private bool ProjectLinked(DirectProject? project)=>Connected(Connection(project?.GitHubAccountId));
    private DirectGitHubClient ConnectionGit(DirectGitHubAccount? account)=>Connected(account)?_accounts.Client(account!):
        throw new InvalidOperationException("ابتدا اتصال GitHub موردنظر پروژه را برقرار کنید.");
    private void OpenAccount(string returnPage){_accountReturnPage=returnPage;_accountEditing=false;_editingConnectionId=null;_page="account";Render();}
    private void EditConnection(long? id){_accountEditing=true;_editingConnectionId=id;Render();}

    private void AccountSettings()
    {
        if(_accountEditing){ConnectionEditor();return;}
        _body.AddView(Heading("اتصال‌های GitHub",19));
        _body.AddView(Text("هر اتصال یک توکن مستقل دارد؛ حتی برای سازمان‌های مختلف با نام کاربری یکسان.",12,true));
        if(_connections.Count==0)
        {
            var empty=Box(_body);empty.AddView(Heading("هنوز اتصالی ثبت نشده",15));
            empty.AddView(Text("توکن GitHub را یک‌بار ذخیره کنید و در تنظیمات هر پروژه همان اتصال را انتخاب کنید.",12,true));
        }
        foreach(var account in _connections)
        {
            var connected=Connected(account);var group=Box(_body);var head=Row();group.AddView(head);
            var identity=Column();identity.AddView(Heading(account.DisplayName,16));identity.AddView(Ltr("@"+account.Login,12,true));
            head.AddView(identity,new LinearLayout.LayoutParams(0,-2,1));
            head.AddView(Tag(connected?"توکن ذخیره‌شده":"نیاز به اتصال",connected?Accent:Muted,Surface));
            var usage=_projects.Count(p=>p.GitHubAccountId==account.Id);
            group.AddView(Text($"{usage} پروژه مرتبط",11,true));Rule(group);
            var row=Row();group.AddView(row);
            AddEqualAction(row,Button(connected?"ویرایش توکن":"اتصال مجدد",()=>EditConnection(account.Id)));
            if(connected)
            {
                AddEqualAction(row,Button("بررسی هویت",()=>_=RunAsync("بررسی "+account.DisplayName,async ct=>{
                    var verified=await ConnectionGit(account).GetAuthenticatedUserAsync(ct);
                    if(verified.ActualUserId!=account.ActualUserId)throw new InvalidOperationException("هویت توکن با حساب ذخیره‌شده سازگار نیست.");
                    Result("هویت "+account.DisplayName+" تأیید شد؛ دسترسی مخزن باید جداگانه بررسی شود.");
                })));
                AddButton(group,"قطع اتصال",()=>DialogBuilder().SetTitle("قطع اتصال "+account.DisplayName)
                    .SetMessage("فقط توکن همین اتصال پاک می‌شود؛ پروژه‌ها، تنظیمات هاست و سایر توکن‌ها باقی می‌مانند. برای ادامه این پروژه‌ها می‌توانید همین اتصال را مجدداً برقرار کنید.")
                    .SetPositiveButton("قطع اتصال",(_,_)=>_=RunAsync("قطع اتصال",async ct=>{
                        await _accounts.DisconnectConnectionAsync(account.Id,ct);_sessionCache.Clear();await RefreshAccountLocalAsync(ct);
                        if(_project?.GitHubAccountId==account.Id){ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();}
                        Result("اتصال "+account.DisplayName+" قطع شد.");
                    })).SetNegativeButton("انصراف",(_,_)=>{}).Show());
            }
        }
        var guidance=Box(_body);guidance.AddView(Heading("دسترسی مخزن‌های سازمانی",14));
        guidance.AddView(Text("برای توکن Fine-grained در GitHub، Resource owner را روی سازمان موردنظر (مثل tak30pay یا ketabno) بگذارید، مخزن‌ها را انتخاب کنید و در صورت نیاز تأیید سازمان را بگیرید. Contents و Metadata فقط خواندنی کافی‌اند.",12,true));
        AddButton(_bottom,"+ افزودن اتصال GitHub",()=>EditConnection(null),true);
    }
    private void ConnectionEditor()
    {
        var prior=Connection(_editingConnectionId);
        _body.AddView(Heading(prior is null?"اتصال جدید":"ویرایش اتصال",19));
        _body.AddView(Text("عنوان، توکن و مالک دسترسی را مشخص کنید. توکن فقط در حافظه رمزگذاری‌شده گوشی ذخیره می‌شود.",12,true));
        var card=Box(_body);
        if(prior is not null)card.AddView(Ltr("@"+prior.Login,13,true));
        var title=Field(card,"عنوان اتصال *",prior?.DisplayName??"");title.Hint="مثلاً شخصی، تک‌سی یا کتابنو";
        var token=Field(card,"توکن شخصی GitHub (PAT)",secret:true,paste:true);token.Hint="github_pat_…";
        var owner=Field(card,"مالک مخزن برای ساخت توکن (اختیاری)",technical:true);owner.Hint="sam12r18 / tak30pay";
        AddButton(card,"↗  ساخت توکن در GitHub",()=>OpenNewGitHubToken(owner.Text));
        card.AddView(Text("در Resource owner مالک درست را انتخاب کنید. Repository access باید شامل مخزن موردنظر باشد. توکن Pending تا تأیید سازمان به مخزن خصوصی دسترسی ندارد. دسترسی نوشتن لازم نیست.",12,true));
        var buttons=Row();_bottom.AddView(buttons);
        AddEqualAction(buttons,Button(prior is null?"اتصال و ذخیره":"ذخیره توکن",()=>_=RunAsync("تأیید هویت GitHub",async ct=>{
            var value=token.Text?.Trim()??"";if(value.Length==0)throw new InvalidOperationException("توکن GitHub را وارد کنید.");
            var saved=prior is null?await _accounts.AddAsync(title.Text??"",value,ct):await _accounts.ReplaceAsync(prior.Id,title.Text??"",value,ct);
            _sessionCache.Clear();token.Text="";await RefreshAccountLocalAsync(ct);_accountEditing=false;_editingConnectionId=null;
            if(_project?.GitHubAccountId==saved.Id){ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();}
            // Newly added connection is only a local draft choice, never silently relinks an existing project.
            if(_accountReturnPage=="settings"&&(_project is null||!ProjectLinked(_project)))_settingsConnectionId=saved.Id;
            Result("هویت "+saved.DisplayName+" تأیید و توکن ذخیره شد؛ دسترسی مخزن را در تنظیمات پروژه بررسی کنید.");
        }),true));
        AddEqualAction(buttons,Button("انصراف",()=>{_accountEditing=false;_editingConnectionId=null;Render();}));
    }

    private void Home()
    {
        _body.AddView(Heading("پروژه‌های من",22));
        _body.AddView(Text("مخزن را انتخاب کنید و تغییرات را سریع منتشر کنید.",12,true));
        // Prompt only before connecting; afterward the dedicated account page stays in the hamburger menu.
        if(!_accountConnected)
        {
            var accountCard=Box(_body);var accountRow=Row();accountCard.AddView(accountRow);
            var icon=new ImageView(this){Background=Shape(Surface,10)};icon.SetImageResource(Resource.Drawable.ui_git);icon.SetColorFilter(Accent);icon.SetPadding(Dp(7),Dp(7),Dp(7),Dp(7));accountRow.AddView(icon,new LinearLayout.LayoutParams(Dp(36),Dp(36)));
            var accountLabel=Column();accountLabel.SetPadding(Dp(8),0,Dp(8),0);accountLabel.AddView(Heading("اتصال GitHub",13));
            accountLabel.AddView(Text("اتصال GitHub موردنیاز پروژه را اضافه کنید",11,true));accountRow.AddView(accountLabel,new LinearLayout.LayoutParams(0,-2,1));
            accountRow.AddView(Button("اتصال",()=>OpenAccount("home")),new LinearLayout.LayoutParams(Dp(72),Dp(44)));
        }
        var list=Column();
        if(_projects.Count>0)
        {
            var search=new EditText(this){TextSize=13,Hint="جستجوی پروژه یا مخزن"};search.SetSingleLine(true);search.Typeface=Font();
            search.SetTextColor(Ink);search.SetHintTextColor(Muted);search.SetPadding(Dp(12),Dp(6),Dp(12),Dp(6));search.Background=Bordered(Card,11);
            var lp=new LinearLayout.LayoutParams(-1,Dp(46));lp.SetMargins(0,Dp(11),0,Dp(8));_body.AddView(search,lp);
            search.TextChanged+=(_,_)=>RenderProjects(list,search.Text??"");
        }
        _body.AddView(list);RenderProjects(list,"");
        AddButton(_bottom,"+  افزودن پروژه",()=>{_project=null;_settingsConnectionId=null;_settingsReturnPage="project";_tab="git";if(_accountConnected)Show("settings");else OpenAccount("settings");},true);
    }
    private void RenderProjects(LinearLayout list,string query)
    {
        list.RemoveAllViews();
        if(_projects.Count==0)
        {
            var empty=Box(list);empty.SetGravity(GravityFlags.Center);empty.SetPadding(Dp(16),Dp(19),Dp(16),Dp(19));
            var icon=new ImageView(this);icon.SetImageResource(Resource.Drawable.brand_mark);empty.AddView(icon,new LinearLayout.LayoutParams(Dp(48),Dp(48)));
            var heading=Heading("اولین پروژه خود را اضافه کنید",16);heading.TextAlignment=TextAlignment.Gravity;heading.Gravity=GravityFlags.Center;empty.AddView(heading);
            var lead=Text("مخزن GitHub و مقصد هاست را یک‌بار تنظیم کنید؛ سپس فایل‌ها را با چند لمس منتشر کنید.",12,true);lead.TextAlignment=TextAlignment.Gravity;lead.Gravity=GravityFlags.Center;empty.AddView(lead);
            return;
        }
        var rows=_projects.Where(p=>p.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||p.Repository.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        list.AddView(Text($"{rows.Length} پروژه",12,true));
        if(rows.Length==0){var message=Box(list);message.AddView(Text("پروژه‌ای با این جستجو پیدا نشد.",13,true));return;}
        foreach(var project in rows)
        {
            var c=Box(list);var top=Row();c.AddView(top);
            var avatar=Tag(global::System.Globalization.StringInfo.GetNextTextElement(project.Name),Accent,Surface);avatar.TextSize=20;avatar.Gravity=GravityFlags.Center;
            top.AddView(avatar,new LinearLayout.LayoutParams(Dp(43),Dp(43)));
            var identity=Column();identity.SetPadding(Dp(10),0,Dp(10),0);identity.AddView(Heading(project.Name,15));var repoLabel=Ltr(project.Repository);repoLabel.Gravity=GravityFlags.Right;identity.AddView(repoLabel,new LinearLayout.LayoutParams(-1,-2));top.AddView(identity,new LinearLayout.LayoutParams(0,-2,1));
            var arrow=new ImageView(this);arrow.SetImageResource(Resource.Drawable.ui_forward);arrow.SetColorFilter(Muted);top.AddView(arrow,new LinearLayout.LayoutParams(Dp(18),Dp(18)));Rule(c);
            var host=project.ResolveTarget(_servers);var info=Row();c.AddView(info);
            info.AddView(Tag(project.Branch,Blue,Surface));info.AddView(Text(host is null?"هاست تنظیم نشده":host.DisplayName+" · "+host.Transport+" · "+host.RemoteRoot,11,true),new LinearLayout.LayoutParams(0,-2,1));
            var status=!ProjectLinked(project)?"نیاز به اتصال به حساب GitHub":project.FetchedAheadCount is int ahead&&ahead>0?$"{ahead} کامیت جدید":project.FetchedHead is not null&&project.FetchedHead!=project.PulledHead?"تغییرات دریافت‌نشده":project.PulledHead is null?"هنوز دریافت نشده":"گیت: "+Short(project.PulledHead);
            var cardFooter=Row();cardFooter.AddView(Text(status,11,true),new LinearLayout.LayoutParams(0,-2,1));
            var settings=IconButton(Resource.Drawable.ui_settings,"تنظیمات "+project.Name,()=>OpenProjectSettings(project,"home"));
            cardFooter.AddView(settings,new LinearLayout.LayoutParams(Dp(44),Dp(44)));c.AddView(cardFooter);
            c.Clickable=true;c.Focusable=true;c.ContentDescription=project.Name+"، ورود به پروژه";c.Click+=(_,_)=>{if(!_busy)Open(project);};
        }
    }
    private DirectGitHubClient Git()=>ConnectionGit(Connection(_project?.GitHubAccountId));
    private DirectDeploymentService Deploy()
    {
        var project=_project??throw new InvalidOperationException("پروژه را انتخاب کنید.");
        if(project.ResolveTarget(_servers) is null)throw new InvalidOperationException("ابتدا مسیرهای مقصد همین پروژه را تأیید و ذخیره کنید.");
        return new(Git(),new DirectProjectTargetStore(_workspace,_profiles,project),_transport,_history,Path.Combine(CachePath,"direct-deploy-stage"),project.ExcludedPaths,project.Id);
    }
    private void Open(DirectProject project)
    {
        _project=project;_branches=[];ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();_aheadCount=project.FetchedAheadCount;
        bool linked=ProjectLinked(project)&&project.PulledHead is not null;
        bool warm=linked&&RestoreHistory(project);
        if(warm)RestoreFiles(project);
        Show("project");
        if(linked&&(!warm||_commits.Take(10).Any(c=>!_files.ContainsKey(c.Sha))))
            _=RunAsync("خواندن تاریخچه گیت",async ct=>{if(!warm)await LoadFirstHistoryAsync(project,ct);await LoadFileCountsAsync(ct);});
    }
    private void Project()
    {
        var p=_project!;var host=p.ResolveTarget(_servers);
        var context=Box(_body);
        if(!ProjectLinked(p)){
            context.AddView(Text("اتصال GitHub این پروژه در دسترس نیست؛ اتصال را از تنظیمات بررسی کنید.",12,true));
            AddButton(context,"اتصال پروژه",()=>OpenProjectSettings(p,"project"));
        }
        if(Connection(p.GitHubAccountId) is DirectGitHubAccount connection)context.AddView(Text("اتصال گیت: "+connection.DisplayName,11,true));
        var gitContext=Row();gitContext.AddView(Tag(p.Branch,Blue,Surface));gitContext.AddView(Ltr($"HEAD {Short(p.PulledHead)}"),new LinearLayout.LayoutParams(0,-2,1));context.AddView(gitContext);
        Rule(context);
        var projectActions=Row();
        projectActions.AddView(Text(host is null?"مقصد تنظیم نشده":$"{host.DisplayName} · {host.Transport} · {host.RemoteRoot}",12,true),new LinearLayout.LayoutParams(0,-2,1));
        projectActions.AddView(IconButton(Resource.Drawable.ui_history,"تاریخچه همین پروژه",()=>OpenHistory(p,"project")),new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        projectActions.AddView(new Space(this),new LinearLayout.LayoutParams(Dp(8),1));
        projectActions.AddView(IconButton(Resource.Drawable.ui_settings,"تنظیمات همین پروژه",()=>OpenProjectSettings(p,"project")),new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        context.AddView(projectActions);
        if(host is not null) AddButton(context,"فایل‌های هاست",()=>_=RunAsync("مرور فایل‌های هاست",OpenHostFilesAsync));
        if(_aheadCount is >0)context.AddView(Tag($"{_aheadCount} کامیت جدید",Accent,Surface));
        var toolbar=Row();_body.AddView(toolbar);
        foreach(var (icon,label,action) in new (int,string,Action)[]{
            (Resource.Drawable.ui_fetch,"Fetch",()=>_=RunAsync("دریافت شاخه‌ها و کامیت‌های جدید",FetchAsync)),
            (Resource.Drawable.ui_pull,"Pull",()=>_=RunAsync("دریافت نسخه انتخابی گیت",PullAsync)),
            (Resource.Drawable.ui_switch,"Switch",()=>_=RunAsync("خواندن شاخه‌ها",SwitchAsync,false))})
            AddEqualAction(toolbar,ToolbarAction(icon,label,action,ProjectLinked(p)));
        var historyHeader=Row();historyHeader.AddView(Heading("تاریخچه کامیت‌ها",17),new LinearLayout.LayoutParams(0,-2,1));
        var headerParams=new LinearLayout.LayoutParams(-1,-2);headerParams.TopMargin=Dp(12);headerParams.BottomMargin=Dp(4);_body.AddView(historyHeader,headerParams);
        if(p.FetchedHead is not null&&p.FetchedHead!=p.PulledHead)_body.AddView(Text("نسخه جدید دریافت شده؛ Pull را بزنید.",12,true));
        if(_commits.Count==0)_body.AddView(Text("برای مشاهده کامیت‌ها Fetch و سپس Pull را بزنید.",13,true));
        foreach(var c in _commits)
        {
            var row=Row();row.SetGravity(GravityFlags.Top);_body.AddView(row,new LinearLayout.LayoutParams(-1,-2));
            var rail=new FrameLayout(this);var line=new View(this);line.SetBackgroundColor(Line);rail.AddView(line,new FrameLayout.LayoutParams(Dp(2),-1,GravityFlags.CenterHorizontal));
            var dot=new View(this);dot.Background=Bordered(_selected.Contains(c.Sha)?Accent:Card,9,Blue);var dotParams=new FrameLayout.LayoutParams(Dp(12),Dp(12),GravityFlags.Top|GravityFlags.CenterHorizontal);dotParams.TopMargin=Dp(24);rail.AddView(dot,dotParams);row.AddView(rail,new LinearLayout.LayoutParams(Dp(22),-1));
            var column=Column();row.AddView(column,new LinearLayout.LayoutParams(0,-2,1));var card=Box(column);card.Background=CommitCardShape(_selected.Contains(c.Sha));
            var top=Row();card.AddView(top);var check=new CheckBox(this){Checked=_selected.Contains(c.Sha),ContentDescription="انتخاب کامیت "+Short(c.Sha)};check.ButtonTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
            top.AddView(check);var caption=Heading(c.Subject,13);caption.TextDirection=TextDirection.FirstStrong;caption.TextAlignment=TextAlignment.Gravity;caption.Gravity=GravityFlags.Start|GravityFlags.CenterVertical;top.AddView(caption,new LinearLayout.LayoutParams(0,-2,1));
            check.CheckedChange+=(_,_)=>{
                if(check.Checked&&_selected.Count>=DirectCommitHistory.MaxSelected&&!_selected.Contains(c.Sha))
                {check.Checked=false;Notice("در هر آپلود حداکثر ۳۰ کامیت قابل انتخاب است.",true);return;}
                if(check.Checked)_selected.Add(c.Sha);else _selected.Remove(c.Sha);card.Background=CommitCardShape(check.Checked);dot.Background=Bordered(check.Checked?Accent:Card,9,Blue);ProjectFooter();};
            card.AddView(Ltr($"{Short(c.Sha)}  ·  {c.Author}  ·  {c.AuthoredAt?.ToLocalTime():MM/dd HH:mm}",10));
            var details=Row();card.AddView(details);
            var evidence=host is null?null:p.PublicationFor(c.Sha,ServerTargetIdentity.Fingerprint(host));
            var status=evidence is null?"نامشخص":Label(evidence.State);
            var statusButton=Button(status,()=>ConfirmCompare(c));
            StyleStatus(statusButton,evidence?.State??DirectPublicationState.Unknown);
            statusButton.ContentDescription=status+"؛ بررسی وضعیت هاست";
            AddEqualAction(details,statusButton);
            var countLabel=_files.TryGetValue(c.Sha,out var list)?$"نمایش {list.Files.Count} فایل":"نمایش فایل‌ها";
            AddEqualAction(details,Button(countLabel,()=>_=RunAsync("خواندن فایل‌های کامیت",ct=>FilesAsync(c,ct),false)));
        }
        if(_historyHasMore)AddButton(_body,$"کامیت‌های قدیمی‌تر ({_commits.Count} دریافت شده)",()=>_=RunAsync("خواندن صفحه بعدی تاریخچه گیت",LoadOlderHistoryAsync));
        else if(_historyPage>=DirectCommitHistory.MaxPages)_body.AddView(Text("حداکثر ۶۰۰ کامیت از نسخه دریافت‌شده نمایش داده شده‌اند.",12,true));
        else if(_commits.Count>0)_body.AddView(Text($"پایان تاریخچه · {_commits.Count} کامیت",12,true));
        ProjectFooter();
    }
    private void ProjectFooter()
    {
        _bottom.RemoveAllViews();var summary=Row();summary.AddView(Heading($"{_selected.Count} کامیت انتخاب‌شده",12),new LinearLayout.LayoutParams(0,-2,1));
        if(_selected.Count>0)summary.AddView(Button("لغو انتخاب",()=>{_selected.Clear();Render();}),new LinearLayout.LayoutParams(Dp(100),Dp(44)));
        var summaryParams=new LinearLayout.LayoutParams(-1,-2);summaryParams.BottomMargin=Dp(6);_bottom.AddView(summary,summaryParams);
        bool can=ProjectLinked(_project)&&_selected.Count is >0 and <=DirectCommitHistory.MaxSelected&&_project?.ResolveTarget(_servers) is not null&&_project?.PulledHead is not null;
        var actions=Row();_bottom.AddView(actions);
        var choose=Button("انتخاب فایل‌ها",()=>_=RunAsync("آماده‌سازی فایل‌های انتخابی",ct=>UploadAsync(ct,true)));
        choose.Enabled=can;AddEqualAction(actions,choose,46);
        var button=Button("↑  آپلود همه",()=>_=RunAsync("آماده‌سازی فایل‌های انتخابی",ct=>UploadAsync(ct,false)),true);
        button.Enabled=can;AddEqualAction(actions,button,46);
    }
    private async Task FetchAsync(CancellationToken ct)
    {
        var p=_project!;var git=Git();_branches=await git.GetBranchesAsync(p.Repository,ct);
        var branch=_branches.SingleOrDefault(x=>x.Name==p.Branch)??throw new InvalidOperationException("شاخه پیدا نشد؛ Switch را بزنید.");
        _aheadCount=p.PulledHead is null?null:await git.GetAheadCountAsync(p.Repository,p.PulledHead,branch.HeadSha,ct);
        _project=p.WithFetched(branch.HeadSha,_aheadCount);await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);
        Result("Fetch انجام شد.");
    }
    private async Task PullAsync(CancellationToken ct)
    {
        await FetchAsync(ct);
        var p=_project!;var next=p.WithPulled();
        if(!_sessionCache.TryGetHistory(next,out var history)||history is null)
        {
            var page=await Git().GetCommitPageAsync(p.Repository,p.FetchedHead!,1,ct);
            history=new(DirectCommitHistory.Append(p.FetchedHead!,[],page),1,page.HasMore);
            _sessionCache.PutHistory(next,history);
        }
        _project=next;await _workspace.SaveAsync(_project,ct);_commits=history.Commits;_historyPage=history.Page;_historyHasMore=history.HasMore;
        _selected.Clear();_files.Clear();RestoreFiles(next);_checks.Clear();_aheadCount=0;await ReloadAsync(ct);await LoadFileCountsAsync(ct);
        Result("Pull انجام شد؛ فایل‌های منتخب در زمان آپلود از همین نسخه دریافت می‌شوند.");
    }
    private async Task SwitchAsync(CancellationToken ct)
    {
        var p=_project!;_branches=await Git().GetBranchesAsync(p.Repository,ct);
        var names=_branches.Select(b=>b.Name).ToArray();
        DialogBuilder().SetTitle("انتخاب شاخه").SetItems(names,(_,e)=>_=RunAsync("تغییر شاخه",async token=>{
            _project=p.SwitchBranch(names[e.Which]);await _workspace.SaveAsync(_project,token);
            ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();_aheadCount=null;await ReloadAsync(token);await FetchAsync(token);
        })).SetNegativeButton("انصراف",(_,_)=>{}).Show();
    }
    private void ResetCommitHistory(){_commits=[];_historyPage=0;_historyHasMore=false;_restoreScrollY=null;}
    private bool RestoreHistory(DirectProject project)
    {
        if(!_sessionCache.TryGetHistory(project,out var snapshot)||snapshot is null)return false;
        _commits=snapshot.Commits;_historyPage=snapshot.Page;_historyHasMore=snapshot.HasMore;return true;
    }
    private void RestoreFiles(DirectProject project)
    {
        foreach(var commit in _commits)
            if(_sessionCache.TryGetFiles(project,commit.Sha,out var value)&&value is not null)_files[commit.Sha]=value;
    }
    private async Task<DirectGitHubCommitFiles> GetFileMetadataAsync(DirectProject project,string sha,CancellationToken ct)
    {
        if(_sessionCache.TryGetFiles(project,sha,out var cached)&&cached is not null){_files[sha]=cached;return cached;}
        var value=await Git().GetCommitFilesAsync(project.Repository,sha,ct);
        value=value with{Files=value.Files.Select(f=>f with{Patch=null}).ToArray()};
        _sessionCache.PutFiles(project,value);_files[sha]=value;return value;
    }
    private async Task LoadFirstHistoryAsync(DirectProject project,CancellationToken ct)
    {
        if(project.PulledHead is null)return;
        var page=await Git().GetCommitPageAsync(project.Repository,project.PulledHead,1,ct);
        _commits=DirectCommitHistory.Append(project.PulledHead,[],page);_historyPage=1;_historyHasMore=page.HasMore;_sessionCache.PutHistory(project,new(_commits,_historyPage,_historyHasMore));RestoreFiles(project);
    }
    private async Task LoadOlderHistoryAsync(CancellationToken ct)
    {
        var p=_project!;
        if(!_historyHasMore||p.PulledHead is null||_historyPage>=DirectCommitHistory.MaxPages)return;
        _restoreScrollY=_scroll.ScrollY;
        var page=await Git().GetCommitPageAsync(p.Repository,p.PulledHead,_historyPage+1,ct);
        if(page.Number!=_historyPage+1)throw new InvalidOperationException("صفحه تاریخچه نامعتبر است.");
        _commits=DirectCommitHistory.Append(p.PulledHead,_commits,page);_historyPage=page.Number;_historyHasMore=page.HasMore;_sessionCache.PutHistory(p,new(_commits,_historyPage,_historyHasMore));RestoreFiles(p);
        await LoadFileCountsAsync(ct,page.Commits);
    }
    private async Task LoadFileCountsAsync(CancellationToken ct,IReadOnlyList<DirectGitHubCommit>? batch=null)
    {
        var p=_project!;
        var rows=(batch??_commits).Take(10).Where(c=>!_files.TryGetValue(c.Sha,out var details)||!details.IsComplete).ToArray();
        for(int i=0;i<rows.Length;i++)
        {
            ct.ThrowIfCancellationRequested();
            Progress($"خواندن فهرست فایل‌ها {i+1} از {rows.Length}",100*i/Math.Max(1,rows.Length));
            try{var commit=rows[i];await GetFileMetadataAsync(p,commit.Sha,ct);}
            catch(global::System.OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch{break;} // file details can be retried on demand
        }
    }
    private async Task FilesAsync(DirectGitHubCommit c,CancellationToken ct)
    {
        var project=_project!;
        if(!_files.TryGetValue(c.Sha,out var details)||!details.IsComplete)details=await GetFileMetadataAsync(project,c.Sha,ct);
        var dialog=new Dialog(this);
        var shell=FileDialogShell(dialog,$"{details.Files.Count} فایل","کامیت "+Short(c.Sha),out var rows,out var footer);
        var entries=details.Files.GroupBy(f=>f.Path,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>(g.First().Status,g.First().PreviousPath is null?null:"← "+g.First().PreviousPath),StringComparer.Ordinal);
        AddFileTree(rows,entries,warning:details.IsComplete?null:"فهرست کامل نیست.",openDiff:path=>OpenCommitDiff(project,c,path));
        footer.AddView(Button("بستن",dialog.Dismiss,allowWhileBusy:true),new LinearLayout.LayoutParams(-1,Dp(44)));
        ShowFileDialog(dialog,shell);
    }
    private LinearLayout FileDialogShell(Dialog dialog,string title,string subtitle,out LinearLayout rows,out LinearLayout footer)
    {
        var shell=Column();shell.Background=Bordered(Card,18);shell.SetPadding(Dp(14),Dp(12),Dp(14),Dp(12));
        var head=Row();var labels=Column();labels.AddView(Heading(title,16));labels.AddView(Text(subtitle,11,true));head.AddView(labels,new LinearLayout.LayoutParams(0,-2,1));
        head.AddView(IconButton(Resource.Drawable.ui_close,"بستن پنجره",dialog.Dismiss,allowWhileBusy:true),new LinearLayout.LayoutParams(Dp(44),Dp(44)));shell.AddView(head);
        Rule(shell);
        var scroll=new ScrollView(this){FillViewport=false};rows=Column();scroll.AddView(rows);shell.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        Rule(shell);footer=Row();shell.AddView(footer);return shell;
    }
    private void ShowFileDialog(Dialog dialog,LinearLayout shell)
    {
        dialog.SetContentView(shell);dialog.Show();
        if(dialog.Window is Window window)
        {
            window.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(Color.Transparent));
            var metrics=Resources!.DisplayMetrics!;
            window.SetLayout(Math.Min(metrics.WidthPixels-Dp(24),Dp(480)),Math.Min(metrics.HeightPixels-Dp(100),Dp(600)));
            window.SetDimAmount(.5f);
        }
    }
    private void AddTreeIndent(LinearLayout row,int depth)
    {
        for(int i=0;i<Math.Min(depth,7);i++)
        {
            var guide=new View(this);guide.SetBackgroundColor(Line);
            var position=new LinearLayout.LayoutParams(Dp(1),-1);position.SetMargins(Dp(4),Dp(1),Dp(6),Dp(1));row.AddView(guide,position);
        }
    }

    private global::Android.Graphics.Drawables.StateListDrawable TreeRowBackground()
    {
        var states=new global::Android.Graphics.Drawables.StateListDrawable();
        states.AddState(new[]{global::Android.Resource.Attribute.StatePressed},Shape(Surface,5));
        states.AddState(new[]{global::Android.Resource.Attribute.StateFocused},Bordered(Surface,5,Accent));
        states.AddState(Array.Empty<int>(),Shape(Color.Transparent,5));return states;
    }

    private void AddFileRow(LinearLayout parent,string path,string change,string? extra=null,Action<bool>? select=null,int depth=0,bool tree=false,bool isChecked=false,Action? openDiff=null)
    {
        var visual=DirectFilePresentation.Describe(path,change);
        var row=Row();row.LayoutDirection=global::Android.Views.LayoutDirection.Ltr;
        if(tree){row.SetPadding(Dp(2),0,Dp(2),0);row.SetMinimumHeight(Dp(36));row.Background=TreeRowBackground();AddTreeIndent(row,depth);row.AddView(new Space(this),new LinearLayout.LayoutParams(Dp(14),1));}
        else row.SetPadding(Dp(2),Dp(4),Dp(2),Dp(4));
        var badge=Text(visual.TypeBadge,tree?(visual.TypeBadge.Length>3?6.5f:8f):(visual.TypeBadge.Length>3?8f:10f));badge.Typeface=Font(true);badge.TextDirection=TextDirection.Ltr;badge.Gravity=GravityFlags.Center;badge.SetTextColor(Color.White);badge.Background=Shape(Color.ParseColor(visual.TypeColor),tree?4:7);badge.SetPadding(0,0,0,0);
        badge.ImportantForAccessibility=ImportantForAccessibility.No;
        row.AddView(badge,new LinearLayout.LayoutParams(Dp(tree?22:34),Dp(tree?22:32)));
        var names=Column();names.LayoutDirection=global::Android.Views.LayoutDirection.Ltr;names.SetPadding(Dp(tree?5:9),0,Dp(4),0);
        int split=path.LastIndexOf('/');
        var filename=split<0?path:path[(split+1)..];
        var name=Ltr(filename,tree?12:13,false);name.Typeface=tree?global::Android.Graphics.Typeface.Monospace:Font(true);name.SetTextColor(Color.ParseColor(_dark?visual.DarkChangeColor:visual.LightChangeColor));
        if(tree){name.SetMaxLines(2);name.Ellipsize=global::Android.Text.TextUtils.TruncateAt.End;}
        names.AddView(name);
        if(split>=0&&!tree)names.AddView(Ltr(path[..(split+1)],10,true));
        if(extra is not null)names.AddView(Ltr(extra,tree?9.5f:10,true));
        row.AddView(names,new LinearLayout.LayoutParams(0,-2,1));
        // Change labels are available to accessibility services, not repeated in each visible row.
        if(select is null)
        {
            row.ContentDescription=path+"، "+visual.ChangeLabel+(openDiff is null?"":"، مشاهده تغییرات");row.Focusable=true;
            if(openDiff is not null)
            {
                var open=new ImageButton(this){ContentDescription="مشاهده تغییرات "+path,Background=TreeRowBackground()};
                open.SetImageResource(Resource.Drawable.ui_open_diff);open.SetColorFilter(Accent);open.SetScaleType(ImageView.ScaleType.CenterInside);open.SetPadding(Dp(9),Dp(9),Dp(9),Dp(9));open.StateListAnimator=null;
                row.AddView(open,new LinearLayout.LayoutParams(Dp(40),Dp(36)));
                open.Click+=(_,_)=>{if(!_busy)openDiff();};
                row.Clickable=true;row.Click+=(_,_)=>{if(!_busy)openDiff();};
            }
        }
        else
        {
            var check=new CheckBox(this){ContentDescription="انتخاب "+path+"، "+visual.ChangeLabel,Checked=isChecked};
            check.ButtonTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
            check.CheckedChange+=(_,_)=>select(check.Checked);
            row.AddView(check,new LinearLayout.LayoutParams(Dp(tree?40:44),Dp(tree?38:44)));
            row.Clickable=true;row.Click+=(_,_)=>check.Checked=!check.Checked;
        }
        parent.AddView(row,new LinearLayout.LayoutParams(-1,-2));
        if(!tree){var line=new View(this);line.SetBackgroundColor(Line);parent.AddView(line,new LinearLayout.LayoutParams(-1,Dp(1)));}
    }
    private void AddFileTree(LinearLayout parent,IReadOnlyDictionary<string,(string Change,string? Extra)> entries,
        Func<string,bool>? selected=null,Action<string,bool>? setSelection=null,string? warning=null,Action<string>? openDiff=null)
    {
        var roots=DirectFileTree.Build(entries.Keys);
        var expanded=roots.Where(n=>n.IsFolder).Select(n=>n.Path).ToHashSet(StringComparer.Ordinal);
        void Draw()
        {
            var scroll=parent.Parent as ScrollView;
            var priorY=scroll?.ScrollY??0;
            parent.RemoveAllViews();
            foreach(var root in roots)DrawNode(root,0);
            if(warning is not null)parent.AddView(Text(warning,12,true));
            if(scroll is not null&&priorY>0)scroll.Post(()=>scroll.ScrollTo(0,priorY));
        }
        void DrawNode(DirectFileTreeNode node,int depth)
        {
            if(!node.IsFolder)
            {
                var info=entries[node.Path];AddFileRow(parent,node.Path,info.Change,info.Extra,
                    setSelection is null?null:value=>setSelection(node.Path,value),depth,true,selected?.Invoke(node.Path)??false,
                    openDiff is null?null:()=>openDiff(node.Path));
                return;
            }
            var open=expanded.Contains(node.Path);var row=Row();row.LayoutDirection=global::Android.Views.LayoutDirection.Ltr;
            row.Background=TreeRowBackground();row.SetPadding(Dp(2),0,Dp(4),0);AddTreeIndent(row,depth);
            var arrow=new ImageView(this);arrow.SetImageResource(Resource.Drawable.ui_tree_chevron);arrow.SetColorFilter(Muted);arrow.Rotation=open?90:0;arrow.ImportantForAccessibility=ImportantForAccessibility.No;arrow.SetPadding(Dp(2),Dp(2),Dp(2),Dp(2));
            row.AddView(arrow,new LinearLayout.LayoutParams(Dp(14),Dp(14)));
            var folder=new ImageView(this);folder.SetImageResource(Resource.Drawable.ui_folder);folder.SetColorFilter(open?Accent:Muted);folder.ImportantForAccessibility=ImportantForAccessibility.No;row.AddView(folder,new LinearLayout.LayoutParams(Dp(17),Dp(17)));
            var label=Ltr(node.Name,12,false);label.Typeface=global::Android.Graphics.Typeface.Monospace;label.SetPadding(Dp(5),0,Dp(3),0);row.AddView(label,new LinearLayout.LayoutParams(0,-2,1));
            var amount=Ltr(node.FileCount.ToString(),10,true);amount.SetPadding(Dp(4),0,Dp(3),0);row.AddView(amount);
            row.ContentDescription=node.Path+"، "+node.FileCount+" فایل، "+(open?"باز":"بسته");row.Focusable=true;row.Clickable=true;
            row.Click+=(_,_)=>{if(!expanded.Add(node.Path))expanded.Remove(node.Path);Draw();};
            parent.AddView(row,new LinearLayout.LayoutParams(-1,Dp(32)));
            if(open)foreach(var child in node.Children)DrawNode(child,depth+1);
        }
        Draw();
    }

    private void OpenCommitDiff(DirectProject project,DirectGitHubCommit commit,string path)
    {
        if(_busy||_project?.Id!=project.Id||!ProjectLinked(project)){Notice("اتصال GitHub پروژه را بررسی کنید.",true);return;}
        var connection=Connection(project.GitHubAccountId);
        var dialog=new Dialog(this);var shell=Column();shell.SetFitsSystemWindows(true);shell.SetBackgroundColor(Bg);
        PickerHeader(shell,dialog,"تغییرات فایل (Diff)","کامیت "+Short(commit.Sha));
        var details=Column();details.SetPadding(Dp(11),Dp(4),Dp(11),Dp(4));shell.AddView(details);
        var meta=Box(details);var name=Ltr(path,12,false);name.Typeface=global::Android.Graphics.Typeface.Monospace;meta.AddView(name);
        var repo=Ltr(project.Repository+"  •  "+Short(commit.Sha),11,true);meta.AddView(repo);
        var status=Text("در حال دریافت تغییرات دقیق این فایل…",12,true);status.SetPadding(Dp(4),Dp(5),Dp(4),Dp(5));details.AddView(status);
        var progress=new ProgressBar(this,null,global::Android.Resource.Attribute.ProgressBarStyleHorizontal){Indeterminate=true};progress.IndeterminateTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);details.AddView(progress,new LinearLayout.LayoutParams(-1,Dp(3)));
        var content=Column();content.SetPadding(Dp(8),0,Dp(8),Dp(8));shell.AddView(content,new LinearLayout.LayoutParams(-1,0,1));
        CancellationTokenSource? active=null;
        dialog.DismissEvent+=(_,_)=>active?.Cancel();
        ShowPicker(dialog,shell,true);
        _=RunAsync("دریافت Diff",async life=>{
            using var request=CancellationTokenSource.CreateLinkedTokenSource(life);active=request;
            try
            {
                var diff=await ConnectionGit(connection).GetCommitFileDiffAsync(project.Repository,commit.Sha,path,request.Token);
                if(!dialog.IsShowing||request.IsCancellationRequested)return;
                status.Text=diff.Status switch{
                    DirectGitHubFileDiffStatus.Available=>"تغییرات متنی ثبت‌شده در GitHub",
                    DirectGitHubFileDiffStatus.PatchUnavailable=>"GitHub متن Diff این فایل را ارائه نکرده است (مثلاً فایل باینری یا تغییر نام بدون تغییر متن).",
                    DirectGitHubFileDiffStatus.PartialPatch=>"فقط بخشی از Diff توسط GitHub ارائه شده است؛ متن کامل تضمین نمی‌شود.",
                    DirectGitHubFileDiffStatus.DisplayTruncated=>"Diff بزرگ است؛ برای پایداری گوشی نمایش محدود شده است.",
                    DirectGitHubFileDiffStatus.FileNotFound=>"فایل دقیقاً در این کامیت پیدا نشد.",
                    _=>"فهرست GitHub کامل نبود؛ وجود فایل تأیید نشد."
                };
                if(diff.IsDisplayTruncated&&diff.Status!=DirectGitHubFileDiffStatus.DisplayTruncated)status.Text+=" نمایش نیز محدود شده است.";
                if(diff.IsDisplayTruncated&&!diff.IsPatchComplete)status.Text+=" کامل بودن متن دریافتی نیز تأیید نشده است.";
                if(diff.File is DirectGitHubFile file)
                {
                    var metrics=Row();metrics.LayoutDirection=global::Android.Views.LayoutDirection.Ltr;metrics.SetPadding(0,Dp(5),0,0);meta.AddView(metrics);
                    metrics.AddView(Tag("+"+file.Additions,Color.ParseColor(_dark?"#79E1A0":"#176D3E"),Surface));
                    metrics.AddView(new Space(this),new LinearLayout.LayoutParams(Dp(6),1));
                    metrics.AddView(Tag("−"+file.Deletions,Color.ParseColor(_dark?"#FFABB0":"#A33036"),Surface));
                    metrics.AddView(new Space(this),new LinearLayout.LayoutParams(Dp(6),1));
                    var visual=DirectFilePresentation.Describe(file.Path,file.Status);
                    metrics.AddView(Tag(visual.ChangeLabel,Color.ParseColor(_dark?visual.DarkChangeColor:visual.LightChangeColor),Surface));
                    if(file.PreviousPath is not null)meta.AddView(Ltr("← "+file.PreviousPath,10,true));
                }
                progress.Visibility=ViewStates.Gone;
                if(diff.Lines.Count>0)RenderCodeDiff(content,diff.Lines);
                else {var empty=Box(content);empty.AddView(Heading("متن تغییرات در دسترس نیست",14));empty.AddView(Text("در این حالت محتوای فایل حدس زده نمی‌شود.",12,true));}
            }
            catch(global::System.OperationCanceledException)when(request.IsCancellationRequested){}
            catch(DirectGitHubAuthenticationException){if(dialog.IsShowing){status.Text="توکن اتصال نامعتبر یا منقضی شده است.";progress.Visibility=ViewStates.Gone;}_sessionCache.Clear();await RefreshAccountLocalAsync(life);}
            catch(HttpRequestException){if(dialog.IsShowing){status.Text="دریافت تغییرات از GitHub ممکن نشد. دسترسی مخزن یا ارتباط اینترنت را بررسی کنید.";progress.Visibility=ViewStates.Gone;}}
            catch(Exception){if(dialog.IsShowing){status.Text="پاسخ تغییرات قابل نمایش نبود. دوباره تلاش کنید.";progress.Visibility=ViewStates.Gone;}}
            finally{active=null;}
        },false);
    }

    private void RenderCodeDiff(LinearLayout parent,IReadOnlyList<DirectDiffLine> lines)
    {
        var vertical=new ScrollView(this){FillViewport=true};var horizontal=new HorizontalScrollView(this){FillViewport=true};vertical.AddView(horizontal);parent.AddView(vertical,new LinearLayout.LayoutParams(-1,-1));
        var code=new TextView(this){TextSize=11.5f,Typeface=global::Android.Graphics.Typeface.Monospace,TextDirection=TextDirection.Ltr,Gravity=GravityFlags.Left|GravityFlags.Top};
        code.SetTextColor(Ink);code.SetBackgroundColor(Card);code.SetPadding(Dp(7),Dp(5),Dp(8),Dp(5));code.SetSingleLine(false);code.SetHorizontallyScrolling(true);code.SetTextIsSelectable(true);code.SetLineSpacing(Dp(2),1f);
        var builder=new SpannableStringBuilder();int offset=0;
        var width=Math.Clamp(lines.Select(l=>Math.Max(l.OldLine??0,l.NewLine??0)).DefaultIfEmpty(0).Max().ToString(global::System.Globalization.CultureInfo.InvariantCulture).Length,3,10);
        string Num(int? n)=>n?.ToString(global::System.Globalization.CultureInfo.InvariantCulture).PadLeft(width)??new string(' ',width);
        foreach(var line in lines)
        {
            var gutter=Num(line.OldLine)+" "+Num(line.NewLine)+"  ";
            var text=gutter+line.Text+"\n";
            var start=offset;builder.Append(text);offset+=text.Length;
            var (color,fill)=line.Kind switch{
                DirectDiffLineKind.Added=>(Color.ParseColor(_dark?"#A1F0B6":"#155B30"),Color.ParseColor(_dark?"#18382B":"#E3F7E8")),
                DirectDiffLineKind.Deleted=>(Color.ParseColor(_dark?"#FFB8BD":"#982B37"),Color.ParseColor(_dark?"#402B32":"#FCE8E9")),
                DirectDiffLineKind.Hunk=>(Blue,Surface),
                DirectDiffLineKind.Metadata=>(Muted,Card),
                _=>(Ink,Card)
            };
            builder.SetSpan(new global::Android.Text.Style.ForegroundColorSpan(color),start,offset-1,SpanTypes.ExclusiveExclusive);
            if(line.Kind is DirectDiffLineKind.Added or DirectDiffLineKind.Deleted or DirectDiffLineKind.Hunk)
                builder.SetSpan(new global::Android.Text.Style.BackgroundColorSpan(fill),start,offset-1,SpanTypes.ExclusiveExclusive);
            builder.SetSpan(new global::Android.Text.Style.ForegroundColorSpan(Muted),start,start+gutter.Length,SpanTypes.ExclusiveExclusive);
        }
        code.TextFormatted=builder;horizontal.AddView(code,new FrameLayout.LayoutParams(-2,-2));
    }

    private static string TlsFailureMessage(RemoteTlsFailureReason? reason)=>reason switch
    {
        RemoteTlsFailureReason.CertificateMissing=>"گواهی هاست ارائه نشد یا قابل خواندن نیست؛ از میزبان سرور بخواهید اتصال FTPS را بررسی کند.",
        RemoteTlsFailureReason.CertificateExpiredOrNotYetValid=>"تاریخ اعتبار گواهی هاست قابل تأیید نیست؛ تاریخ و ساعت گوشی و تاریخ اعتبار گواهی را بررسی کنید.",
        RemoteTlsFailureReason.CertificateRevoked=>"گواهی هاست باطل شده است؛ اتصال مسدود ماند. سرویس‌دهنده باید گواهی معتبر ارائه کند.",
        RemoteTlsFailureReason.CertificateChainUntrusted=>"زنجیره گواهی هاست قابل اعتماد نیست؛ از سرویس‌دهنده بخواهید زنجیره معتبر یا کامل را روی FTPS تنظیم کند.",
        RemoteTlsFailureReason.HostnameMismatch=>"نام هاست با نام روی گواهی TLS مطابقت ندارد؛ آدرس رسمی FTPS اعلام‌شده توسط سرویس‌دهنده را در تنظیمات وارد کنید.",
        RemoteTlsFailureReason.CertificatePinChanged=>"گواهی فعلی با گواهی ثبت‌شده قبلی متفاوت است؛ اتصال تا بررسی گواهی جدید مسدود است. اثر انگشت جدید را از سرویس‌دهنده تأیید کنید.",
        RemoteTlsFailureReason.CertificateRevocationUnavailable=>"بررسی آنلاین وضعیت ابطال گواهی انجام نشد. اینترنت گوشی، دسترسی به سرویس اعتبارسنجی گواهی و تنظیمات گواهی FTPS را بررسی کنید؛ اتصال به‌صورت امن مسدود ماند.",
        RemoteTlsFailureReason.CertificateInvalid=>"گواهی TLS هاست معتبر تشخیص داده نشد؛ سرویس‌دهنده باید خطای گواهی را بررسی کند.",
        _=>"اتصال امن TLS به هاست برقرار نشد؛ خطای دست‌دهی لزوماً به معنی گواهی نامعتبر نیست. «تست اتصال ذخیره‌شده» را در تنظیمات هاست اجرا کنید."
    };
    private static string FtpProbeMessage(FtpConnectionProbeResult result)
    {
        var stage=result.Stage switch
        {
            FtpProbeStage.SavedProfile=>"بازیابی تنظیمات ذخیره‌شده",
            FtpProbeStage.Credentials=>"خواندن رمز ذخیره‌شده",
            FtpProbeStage.ConnectAndLogin=>"برقراری ارتباط و ورود",
            FtpProbeStage.RootListing=>"خواندن فهرست پوشهٔ ریشه",
            FtpProbeStage.Cleanup=>"بستن نشست",
            _=>"تست اتصال"
        };
        var detail=result.Failure switch
        {
            FtpProbeFailure.CredentialUnavailable=>"رمز ذخیره‌شده در دسترس نیست؛ رمز را فقط در خود برنامه دوباره وارد و ذخیره کنید.",
            FtpProbeFailure.Dns=>"نام هاست resolve نشد؛ آدرس هاست و شبکه را بررسی کنید.",
            FtpProbeFailure.ConnectionRefused=>"سرور اتصال به پورت تنظیم‌شده را نپذیرفت.",
            FtpProbeFailure.Timeout=>"زمان انتظار پاسخ تمام شد؛ اتصال شبکه یا پاسخ‌گویی سرور را بررسی کنید.",
            FtpProbeFailure.Network=>"ارتباط شبکه قطع شد یا در دسترس نبود.",
            FtpProbeFailure.Tls=>TlsFailureMessage(result.TlsReason),
            FtpProbeFailure.ExplicitTlsUnavailable=>"سرور FTPS صریح را نپذیرفت. پروتکل و پورت رسمی سرویس‌دهنده را بررسی کنید؛ اتصال بدون رمزگذاری انجام نشد.",
            FtpProbeFailure.LoginRejected=>"سرور ورود FTP را نپذیرفت؛ نام کاربری، رمز و اجازه ورود را بررسی کنید.",
            FtpProbeFailure.PathRejected=>"اتصال برقرار شد، اما سرور خواندن ریشه را نپذیرفت؛ مسیر ریشه و مجوز فهرست‌خوانی را بررسی کنید.",
            FtpProbeFailure.DataChannel=>"کانال دادهٔ FTP برقرار نشد یا قطع شد؛ تنظیمات حالت Passive و فایروال هاست را بررسی کنید.",
            FtpProbeFailure.ListingParser=>"فهرست سرور قابل تفسیر نبود؛ اتصال به‌تنهایی دسترسی خواندن را ثابت نمی‌کند.",
            FtpProbeFailure.CommandRejected=>"سرور فرمان FTP را نپذیرفت؛ کد پاسخ را به پشتیبانی بدهید.",
            FtpProbeFailure.Access=>"دسترسی لازم برای این مرحله رد شد.",
            _=>result.Stage==FtpProbeStage.RootListing?"ورود انجام شد، اما خواندن فهرست ریشه تأیید نشد.":"این مرحله کامل نشد؛ کد تشخیصی زیر را برای بررسی ارسال کنید."
        };
        var code=$"FTP/{result.Stage}/{result.Failure}"+(result.TlsReason is null?"":$"/{result.TlsReason}")+(result.ReplyCode is null?"":$"/{result.ReplyCode}")+(result.ExceptionType is null?"":$"/{result.ExceptionType}");
        var evidence=result.Certificate is { } cert
            ? $"\n\nTLS Policy: {cert.PolicyErrors}\nTLS Chain: {cert.ChainErrors}\nSHA256: {cert.Sha256}\nValidity (UTC): {cert.ValidFromUtc:u} — {cert.ValidUntilUtc:u}"
            : "";
        return $"مرحله: {stage}\n\n{detail}\n\nکد تشخیصی: {code}{evidence}";
    }

    private async Task TestSavedHostAsync(ServerProfile profile,CancellationToken ct)
    {
        if(!profile.UsesProjectDestination)profile=profile with{RemoteRoot="/",PathMappings=null,UsesProjectDestination=true};
        if(profile.Transport is ServerTransportKind.Ftp or ServerTransportKind.Ftps)
        {
            var result=await _ftpTransport.ProbeSavedConnectionAsync(profile,ct);
            if(result.Succeeded){Result($"اتصال و خواندن ریشه تأیید شد ({result.EntryCount} مورد).");return;}
            var message=FtpProbeMessage(result);
            if(_life.IsCancellationRequested)return;
            DialogBuilder().SetTitle("نتیجه تست اتصال هاست").SetMessage(message)
                .SetPositiveButton("بستن",(_,_)=>{})
                .SetNeutralButton("کپی گزارش",(_,_)=>{
                    var clipboard=GetSystemService(ClipboardService) as global::Android.Content.ClipboardManager;
                    if(clipboard is not null)clipboard.PrimaryClip=ClipData.NewPlainText("FTPS diagnostic",message);
                }).Show();
            return;
        }
        await _transport.ListAsync(profile,profile.RemoteRoot,ct);
        Result("اتصال و دسترسی مسیر تأیید شد.");
    }

    private static string PublicationSummary(DirectPublicationResult result)
    {
        var reason=result.Issue switch
        {
            DirectPublicationIssue.NoEligibleFiles=>"هیچ فایل قابل مقایسه‌ای نیست.",
            DirectPublicationIssue.Timeout=>"زمان انتظار پاسخ هاست تمام شد.",
            DirectPublicationIssue.Certificate=>TlsFailureMessage(result.TlsFailureReason),
            DirectPublicationIssue.Access=>"اجازه خواندن فایل از هاست داده نشد.",
            DirectPublicationIssue.Unverifiable=>"نوع یا مسیر فایل از پاسخ هاست قابل تأیید نبود.",
            DirectPublicationIssue.ReadFailed=>"خواندن فایل از هاست ناموفق بود.",
            DirectPublicationIssue.TransferIncomplete=>"بعضی فایل‌ها انتقال موفق تأییدشده ندارند.",
            _=>""
        };
        return $"{Label(result.State)} · {result.Matched} مطابق · {result.Different} متفاوت · {result.Skipped} خارج از انتقال · {result.Uncertain} بررسی‌نشده"+(reason.Length==0?"":"\n"+reason);
    }
    private static string Label(DirectPublicationState state)=>state switch{DirectPublicationState.Published=>"منتشر شده",DirectPublicationState.Partial=>"ناقص",DirectPublicationState.NotPublished=>"منتشر نشده",_=>"نامشخص"};
    private void ConfirmCompare(DirectGitHubCommit c)
    {
        DialogBuilder().SetTitle("بررسی وضعیت هاست").SetMessage("آیا می‌خواهید فایل‌های این کامیت با سرور بررسی شوند؟")
            .SetPositiveButton("بله",(_,_)=>_=RunAsync("مقایسه فایل‌ها",async ct=>{
                var p=_project!;var progress=new Progress<(int Completed,int Total)>(x=>Progress($"بررسی فایل {x.Completed} از {x.Total}",x.Total==0?0:100*x.Completed/x.Total));
                var host=p.ResolveTarget(_servers)??throw new InvalidOperationException("ابتدا مقصد همین پروژه را تأیید و ذخیره کنید.");
                DirectPublicationResult result;
                try{result=await Deploy().CompareCommitAsync(p.Repository,p.Branch,p.PulledHead!,c.Sha,p.ProfileId,ct,progress);}
                catch(global::System.OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                catch{
                    result=new(DirectPublicationState.Unknown,0,0,0,1,ServerTargetIdentity.Fingerprint(host),DateTimeOffset.UtcNow);
                    _project=p.WithPublication(c.Sha,result);await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);throw;
                }
                _checks[c.Sha]=result;_project=p.WithPublication(c.Sha,result);await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);Result(PublicationSummary(result),result.State==DirectPublicationState.Unknown);
            })).SetNegativeButton("خیر",(_,_)=>{}).Show();
    }
    private async Task<bool> ConfirmAsync(string title,string message,CancellationToken ct)
    {
        var tcs=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg=ct.Register(()=>tcs.TrySetCanceled(ct));
        var dialog=DialogBuilder().SetTitle(title).SetMessage(message)
            .SetPositiveButton("آپلود",(_,_)=>tcs.TrySetResult(true)).SetNegativeButton("انصراف",(_,_)=>tcs.TrySetResult(false)).Create();
        dialog!.CancelEvent+=(_,_)=>tcs.TrySetResult(false);dialog.Show();return await tcs.Task;
    }
    private async Task<string[]?> SelectUploadFilesAsync(DirectDeploymentPreview plan,CancellationToken ct)
    {
        var eligible=plan.Rows.Where(row=>row.SkipReason is null).ToArray();
        var chosen=new HashSet<string>(StringComparer.Ordinal);
        var tcs=new TaskCompletionSource<string[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg=ct.Register(()=>tcs.TrySetCanceled(ct));
        var dialog=new Dialog(this);
        var shell=FileDialogShell(dialog,"انتخاب فایل‌ها",$"{eligible.Length} فایل قابل انتقال",out var rows,out var footer);
        var entries=eligible.ToDictionary(item=>item.Path,item=>(item.Change,(string?)("→ "+item.RemotePath)),StringComparer.Ordinal);
        AddFileTree(rows,entries,chosen.Contains,(path,selected)=>{if(selected)chosen.Add(path);else chosen.Remove(path);});
        var upload=Button("آپلود انتخاب‌ها",()=>{
            tcs.TrySetResult(eligible.Where(row=>chosen.Contains(row.Path)).Select(row=>row.Path).ToArray());dialog.Dismiss();
        },true,true);
        var cancel=Button("انصراف",()=>{tcs.TrySetResult(null);dialog.Dismiss();},allowWhileBusy:true);
        foreach(var control in new[]{upload,cancel})AddEqualAction(footer,control);
        dialog.DismissEvent+=(_,_)=>tcs.TrySetResult(null);ShowFileDialog(dialog,shell);
        return await tcs.Task;
    }

    private async Task UploadAsync(CancellationToken ct,bool selectFiles)
    {
        var p=_project!;var service=Deploy();var plan=await service.PreviewCommitsAsync(p.Repository,p.Branch,p.PulledHead!,_selected.ToArray(),p.ProfileId,ct);
        var allowed=plan.Rows.Where(r=>r.SkipReason is null).Select(r=>r.Path).ToArray();
        if(selectFiles)
        {
            if(allowed.Length==0){Result("هیچ فایل قابل انتقالی در این کامیت‌ها نیست.");return;}
            var selection=await SelectUploadFilesAsync(plan,ct);
            if(selection is null)return;
            allowed=selection;
            if(allowed.Length==0){Result("هیچ فایلی انتخاب نشد.");return;}
        }
        else if(p.PreviewBeforeUpload&&!await ConfirmAsync(plan.TargetLabel,string.Join("\n",plan.Rows.Select(r=>r.Path+" → "+(r.RemotePath??r.SkipReason))),ct))return;
        var complete=new HashSet<int>();
        var progress=new Progress<DeploymentTransferProgress>(x=>{
            if(x.State is DeploymentTransferState.Succeeded or DeploymentTransferState.Skipped or DeploymentTransferState.Failed or DeploymentTransferState.Stopped or DeploymentTransferState.Blocked)complete.Add(x.OperationIndex);
            var file=x.OperationIndex>=0&&x.OperationIndex<plan.Rows.Count?plan.Rows[x.OperationIndex].Path:"";
            Progress($"{complete.Count} از {plan.Rows.Count} فایل • {Math.Max(0,plan.Rows.Count-complete.Count)} باقی‌مانده\n{file}",100*complete.Count/Math.Max(1,plan.Rows.Count));
        });
        var result=await service.ExecuteAsync(plan,allowed,true,ct,progress);
        // A successful transfer recorded against a reviewed commit tree is independent of cached UI metadata.
        _project=p with {Publications=null};
        foreach(var entry in DirectDeploymentService.PublicationsFromTransfer(plan,result))
            _project=_project.WithPublication(entry.Key,entry.Value);
        await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);
        _checks.Clear();_selected.Clear();
        Result($"{result.UploadedCount} فایل منتقل شد؛ {result.SkippedCount} رد شد؛ {result.Items.Count(i=>i.Status==DeploymentItemStatus.Failed)} خطا. جزئیات در تاریخچه.");
    }
    private async Task HistoryAsync(CancellationToken ct)
    {
        var list=await _history.LoadAsync(ct);_body.RemoveAllViews();_body.AddView(Heading(_historyScope is null?"تاریخچه همه پروژه‌ها":"تاریخچه "+_historyScope.Name,19));_body.AddView(Text("سوابق انتشار و دلیل رد شدن فایل‌ها را ببینید.",12,true));
        var rows=list.Where(x=>DirectProjectHistory.Matches(x,_historyScope,_projects)).OrderByDescending(x=>x.StartedAt);
        if(!rows.Any()){var empty=Box(_body);empty.AddView(Heading("هنوز انتقالی ثبت نشده",15));empty.AddView(Text("پس از اولین آپلود، نتیجه اینجا نمایش داده می‌شود.",12,true));}
        foreach(var item in rows)
        {
            var card=Box(_body);
            var titleRow=Row();var projectName=_projects.FirstOrDefault(x=>x.Id==item.ProjectId)?.Name;
            titleRow.AddView(Heading(projectName??item.ServerDisplayName,15),new LinearLayout.LayoutParams(0,-2,1));
            titleRow.AddView(Tag(item.FailedCount>0?"خطا":item.UploadedCount>0?"منتقل":"رد شده",item.FailedCount>0?Color.ParseColor(_dark?"#FFB3B7":"#9C3038"):Accent,Surface));card.AddView(titleRow);
            card.AddView(Ltr(item.RepositoryPath?.Replace("github:","")??"",11));
            card.AddView(Text($"{item.StartedAt.ToLocalTime():yyyy/MM/dd HH:mm} · {item.Branch}",11,true));
            card.AddView(Text($"{item.UploadedCount} منتقل · {item.SkippedCount} رد · {item.FailedCount} خطا",14));
            if(item.SelectedCommitShas is not null)card.AddView(Text(string.Join(" · ",item.SelectedCommitShas.Select(Short)),12,true));
            AddButton(card,"جزئیات انتقال",()=>ShowHistoryDetails(item));
        }
    }

    private void ShowHistoryDetails(DeploymentHistoryEntry item)
    {
        var dialog=new Dialog(this);
        var shell=FileDialogShell(dialog,"جزئیات انتقال",item.ServerDisplayName,out var rows,out var footer);
        foreach(var entry in item.Items)
        {
            var status=entry.Status switch {DeploymentItemStatus.Succeeded=>"منتقل شد",DeploymentItemStatus.Skipped=>"رد شد",DeploymentItemStatus.Blocked=>"متوقف",_=>"خطا"};
            var message=entry.Error??entry.Operation.SkipReason;
            var extra=status+(entry.Operation.RemotePath.Length>0?" · "+entry.Operation.RemotePath:"")+(string.IsNullOrEmpty(message)?"":"\n"+message);
            AddFileRow(rows,entry.Operation.LocalPath,entry.Status==DeploymentItemStatus.Succeeded?"added":entry.Status==DeploymentItemStatus.Failed?"removed":"unknown",extra);
        }
        footer.AddView(Button("بستن",dialog.Dismiss,allowWhileBusy:true),new LinearLayout.LayoutParams(-1,Dp(44)));
        ShowFileDialog(dialog,shell);
    }

    private void PasteInto(EditText field)
    {
        // Read plain clipboard text only in response to this user's explicit tap.
        // Never coerce URIs, read the clipboard in the background, or show its value in messages.
        try
        {
            var clipboard=GetSystemService(ClipboardService) as global::Android.Content.ClipboardManager;
            var clip=clipboard?.PrimaryClip;
            var value=clip is not null&&clip.ItemCount>0?clip.GetItemAt(0)?.Text:null;
            if(!DirectHostFormPresentation.CanPaste(value)){Notice("متن تک‌خطی معتبری در کلیپ‌بورد نیست.",true);return;}
            field.Text=value;field.SetSelection(field.Text?.Length??0);
        }
        catch(Exception){Notice("خواندن کلیپ‌بورد ممکن نبود.",true);}
    }
    private EditText Field(LinearLayout parent,string label,string value="",bool secret=false,bool multi=false,bool paste=false,bool technical=false)
    {
        var caption=Text(label,11,true);caption.SetPadding(Dp(2),Dp(7),Dp(2),Dp(3));parent.AddView(caption);
        var field=new EditText(this){Text=value,TextSize=13,SaveEnabled=!secret,Id=View.GenerateViewId()};caption.LabelFor=field.Id;field.SetTextColor(Ink);field.SetHintTextColor(Muted);
        field.SetPadding(Dp(10),Dp(6),Dp(10),Dp(6));field.Background=Bordered(Bg,9);
        if(multi){field.InputType=InputTypes.ClassText|InputTypes.TextFlagMultiLine;field.SetMinLines(3);}
        else field.SetSingleLine(true);
        if(secret)
        {
            // SetSingleLine can replace the transformation; apply password masking LAST.
            field.InputType=InputTypes.ClassText|InputTypes.TextVariationPassword;
            field.TransformationMethod=global::Android.Text.Method.PasswordTransformationMethod.Instance;
        }
        if(secret||technical||label.Contains("GitHub")||label.Contains("پورت")||label.Contains("هاست")||label.Contains("شاخه")||label.Contains("نگاشت")||multi)
        {field.TextDirection=TextDirection.Ltr;field.TextAlignment=TextAlignment.Gravity;field.Gravity=GravityFlags.Left|GravityFlags.CenterVertical;}
        field.Typeface=Font();
        if(paste)
        {
            var row=Row();row.LayoutDirection=global::Android.Views.LayoutDirection.Ltr;
            row.AddView(field,new LinearLayout.LayoutParams(0,Dp(44),1));
            var pasteButton=IconButton(Resource.Drawable.ui_paste,"چسباندن "+label,()=>PasteInto(field));pasteButton.SetColorFilter(Accent);
            var lp=new LinearLayout.LayoutParams(Dp(44),Dp(44));lp.LeftMargin=Dp(8);row.AddView(pasteButton,lp);
            parent.AddView(row,new LinearLayout.LayoutParams(-1,-2));
        }
        else parent.AddView(field,new LinearLayout.LayoutParams(-1,multi?-2:Dp(44)));
        return field;
    }
    private void AddMappingDialog(EditText mappings,EditText root)
    {
        var dialog=new Dialog(this);
        var shell=Column();shell.Background=Bordered(Card,18);shell.SetPadding(Dp(16),Dp(13),Dp(16),Dp(13));
        var head=Row();head.AddView(Heading("افزودن مسیر انتشار",16),new LinearLayout.LayoutParams(0,-2,1));
        head.AddView(IconButton(Resource.Drawable.ui_close,"بستن پنجره",dialog.Dismiss),new LinearLayout.LayoutParams(Dp(44),Dp(44)));shell.AddView(head);
        var form=Column();var scroll=new ScrollView(this){FillViewport=false};scroll.AddView(form);
        shell.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        form.AddView(Text("پوشه مبدأ داخل مخزن و مقصد مطلق روی هاست.",12,true));
        var source=Field(form,"پوشه پروژه",technical:true);source.Hint="public";
        var target=Field(form,"مسیر هاست",technical:true);target.Hint="/public_html";
        form.AddView(Text("برای کل مخزن از . استفاده کنید. مقصد باید با / شروع شود.",11,true));
        var error=Text("",12);error.SetTextColor(Color.ParseColor(_dark?"#ffb4bc":"#a1263c"));error.Visibility=ViewStates.Gone;form.AddView(error);
        var buttons=Row();shell.AddView(buttons);
        var add=Button("افزودن",()=>{
            var row=(source.Text??"").Trim()+" => "+(target.Text??"").Trim();
            var existing=(mappings.Text??"").TrimEnd();
            var next=existing.Length==0?row:existing+"\n"+row;
            var issue=DirectHostFormPresentation.MappingError(next,root.Text??"/");
            if(issue is not null){error.Text=issue;error.Visibility=ViewStates.Visible;return;}
            mappings.Text=next;dialog.Dismiss();
        },true);
        var cancel=Button("انصراف",dialog.Dismiss);
        buttons.SetPadding(0,Dp(7),0,0);foreach(var b in new[]{add,cancel})AddEqualAction(buttons,b);
        dialog.SetContentView(shell);dialog.Show();
        if(dialog.Window is Window window)
        {
            window.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(Color.Transparent));
            window.SetSoftInputMode(SoftInput.AdjustResize);
            var metrics=Resources!.DisplayMetrics!;
            window.SetLayout(Math.Min(metrics.WidthPixels-Dp(32),Dp(440)),Math.Min(metrics.HeightPixels-Dp(72),Dp(345)));
            window.SetDimAmount(.5f);
        }
    }
    private void Settings()
    {
        _body.AddView(Heading(_project?.Name??"پروژه جدید",21));
        _body.AddView(Text("اتصال مخزن و مقصد انتشار را تنظیم کنید.",12,true));
        var tabs=Row();tabs.SetPadding(0,Dp(8),0,Dp(3));_body.AddView(tabs);
        void Tab(string title,string key,Action action)
        {
            var active=_tab==key;var b=Button(title,action);b.Background=Bordered(active?Surface:Card,11,active?Accent:Line);if(active)b.SetTextColor(Accent);b.Selected=active;
            var lp=new LinearLayout.LayoutParams(0,Dp(44),1);lp.SetMargins(Dp(3),0,Dp(3),0);tabs.AddView(b,lp);
        }
        Tab("اطلاعات پروژه","git",()=>{if(_tab!="git"){_tab="git";Render();}});
        Tab("هاست و مسیرها","host",()=>{if(_project is null){Notice("ابتدا اطلاعات پروژه را ذخیره کنید.",true);return;}if(_tab!="host"){_tab="host";Render();}});
        if(_tab=="host"&&_project is not null)HostSettings();else GitSettings();
    }
    private void OpenNewGitHubToken(string? resourceOwner)
    {
        var owner=(resourceOwner??"").Trim();
        if(owner.Length>0&&!global::System.Text.RegularExpressions.Regex.IsMatch(owner,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}\z"))
        {Notice("نام مالک را به صورت نام کاربری یا سازمان GitHub وارد کنید.",true);return;}
        var url="https://github.com/settings/personal-access-tokens/new?name=Raaya+Git+Deploy&contents=read";
        if(owner.Length>0)url+="&target_name="+Uri.EscapeDataString(owner);
        try{StartActivity(new Intent(Intent.ActionView,global::Android.Net.Uri.Parse(url)));}
        catch(ActivityNotFoundException){Notice("مرورگری برای ساخت توکن پیدا نشد.",true);}
    }

    private void OpenGitHubTokenSettings()
    {
        try{StartActivity(new Intent(Intent.ActionView,global::Android.Net.Uri.Parse("https://github.com/settings/personal-access-tokens")));}
        catch(ActivityNotFoundException){Notice("مرورگری برای بازکردن تنظیمات توکن پیدا نشد.",true);}
    }

    private string AccessMessage(DirectGitHubAccessDiagnostic diagnostic)
    {
        var stage=diagnostic.Stage switch{
            DirectGitHubAccessStage.Repository=>"مشخصات مخزن",
            DirectGitHubAccessStage.BranchCatalog=>"فهرست شاخه‌ها",
            _=>"شاخه انتخاب‌شده"
        };
        return diagnostic.Status switch{
            DirectGitHubAccessStatus.Success=>"دسترسی خواندن مخزن و شاخه تأیید شد.",
            DirectGitHubAccessStatus.AuthenticationRequired=>"توکن نامعتبر یا منقضی است (401). اتصال را دوباره برقرار کنید.",
            DirectGitHubAccessStatus.RateLimited=>"محدودیت درخواست GitHub؛ کمی بعد دوباره بررسی کنید.",
            DirectGitHubAccessStatus.NotFoundOrInaccessible when diagnostic.Stage==DirectGitHubAccessStage.Repository=>"GitHub مشخصات مخزن را با این توکن ارائه نکرد (404). برای مخزن خصوصی، Resource owner، Repository access و تأیید سازمان را بررسی کنید؛ وجود مخزن رد نشده است.",
            DirectGitHubAccessStatus.NotFoundOrInaccessible=>"مشخصات مخزن پیدا شد؛ خواندن شاخه‌ها با این توکن ممکن نیست (404). مجوز Contents: Read-only را بررسی کنید.",
            DirectGitHubAccessStatus.Forbidden=>"GitHub دسترسی به "+stage+" را نپذیرفت (403). مجوز توکن، سیاست یا تأیید سازمان را بررسی کنید.",
            DirectGitHubAccessStatus.NoBranches=>"مخزن قابل خواندن است، اما شاخه‌ای برای انتشار وجود ندارد.",
            DirectGitHubAccessStatus.BranchNotFoundOrInaccessible=>"مخزن قابل خواندن است؛ شاخه انتخاب‌شده پیدا نشد یا قابل دسترسی نیست (404). شاخه دیگری انتخاب کنید.",
            DirectGitHubAccessStatus.NetworkError=>"ارتباط با GitHub برقرار نشد؛ اینترنت را بررسی و دوباره تلاش کنید.",
            DirectGitHubAccessStatus.InvalidResponse=>"پاسخ GitHub برای "+stage+" معتبر نبود؛ تنظیمات را ذخیره نکنید و دوباره تلاش کنید.",
            _=>"بررسی "+stage+" کامل نشد. دوباره تلاش کنید."
        };
    }

    private LinearLayout PickerHeader(LinearLayout shell,Dialog dialog,string title,string? subtitle=null)
    {
        var header=Row();header.SetPadding(Dp(12),Dp(7),Dp(12),Dp(7));header.SetBackgroundColor(Card);
        var labels=Column();labels.AddView(Heading(title,18));if(subtitle is not null)labels.AddView(Text(subtitle,11,true));
        header.AddView(labels,new LinearLayout.LayoutParams(0,-2,1));
        header.AddView(IconButton(Resource.Drawable.ui_close,"بستن پنجره",dialog.Dismiss,true),new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        shell.AddView(header);var line=new View(this);line.SetBackgroundColor(Line);shell.AddView(line,new LinearLayout.LayoutParams(-1,Dp(1)));return header;
    }

    private void ShowPicker(Dialog dialog,LinearLayout shell,bool fullPage,int height=360)
    {
        dialog.SetContentView(shell);dialog.Show();
        if(dialog.Window is Window window)
        {
            window.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(fullPage?Bg:Color.Transparent));
            window.SetSoftInputMode(SoftInput.AdjustResize|SoftInput.StateAlwaysHidden);
            var metrics=Resources!.DisplayMetrics!;
            window.SetLayout(fullPage?-1:Math.Min(metrics.WidthPixels-Dp(28),Dp(480)),fullPage?-1:Math.Min(metrics.HeightPixels-Dp(80),Dp(height)));
            window.SetDimAmount(.5f);
        }
    }

    private void ChooseConnection(IReadOnlyList<DirectGitHubAccount> available,DirectGitHubAccount? selected,Action<DirectGitHubAccount> onSelected)
    {
        var dialog=new Dialog(this);
        var shell=Column();shell.Background=Bordered(Card,18);shell.ClipToOutline=true;
        PickerHeader(shell,dialog,"انتخاب اتصال GitHub","توکن همین پروژه را مشخص کنید");
        var list=Column();list.SetPadding(Dp(12),Dp(4),Dp(12),Dp(8));
        var scroll=new ScrollView(this){FillViewport=false};scroll.AddView(list);shell.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        foreach(var account in available)
        {
            var active=account.Id==selected?.Id;
            var row=Box(list);row.Background=Bordered(active?Surface:Card,12,active?Accent:Line);
            var identity=Row();row.AddView(identity);
            var icon=new ImageView(this);icon.SetImageResource(Resource.Drawable.ui_git);icon.SetColorFilter(active?Accent:Muted);icon.SetPadding(Dp(7),Dp(7),Dp(7),Dp(7));icon.Background=Shape(Surface,10);
            identity.AddView(icon,new LinearLayout.LayoutParams(Dp(40),Dp(40)));
            var labels=Column();labels.SetPadding(Dp(8),0,Dp(8),0);labels.AddView(Heading(account.DisplayName,14));
            var login=Ltr("@"+account.Login,12,true);login.Gravity=GravityFlags.Right;labels.AddView(login,new LinearLayout.LayoutParams(-1,-2));
            identity.AddView(labels,new LinearLayout.LayoutParams(0,-2,1));
            identity.AddView(Tag(active?"انتخاب‌شده":"آماده",active?Accent:Muted,Surface));
            row.Clickable=true;row.Focusable=true;row.ContentDescription=account.DisplayName+"، "+(active?"انتخاب‌شده":"انتخاب اتصال");
            row.Click+=(_,_)=>{if(_busy)return;onSelected(account);dialog.Dismiss();};
        }
        var footer=Column();footer.SetPadding(Dp(12),0,Dp(12),Dp(10));shell.AddView(footer);
        AddButton(footer,"انصراف",dialog.Dismiss);
        ShowPicker(dialog,shell,false,Math.Clamp(165+available.Count*85,240,480));
    }

    private void ChooseRepository(DirectGitHubAccount account,EditText name,EditText repository,EditText branch)
    {
        var client=ConnectionGit(account);
        var dialog=new Dialog(this);
        var shell=Column();shell.SetFitsSystemWindows(true);shell.SetBackgroundColor(Bg);
        PickerHeader(shell,dialog,"مخزن‌های GitHub","جستجو، انتخاب و بررسی دسترسی");
        var filters=Column();filters.SetPadding(Dp(13),Dp(7),Dp(13),Dp(7));shell.AddView(filters);
        var connection=Box(filters);connection.SetPadding(Dp(11),Dp(8),Dp(11),Dp(8));var connectionRow=Row();connection.AddView(connectionRow);
        var icon=new ImageView(this);icon.SetImageResource(Resource.Drawable.ui_git);icon.SetColorFilter(Accent);icon.SetPadding(Dp(6),Dp(6),Dp(6),Dp(6));icon.Background=Shape(Surface,9);
        connectionRow.AddView(icon,new LinearLayout.LayoutParams(Dp(34),Dp(34)));
        var accountLabels=Column();accountLabels.SetPadding(Dp(8),0,Dp(8),0);accountLabels.AddView(Heading(account.DisplayName,14));var login=Ltr("@"+account.Login,11,true);login.Gravity=GravityFlags.Right;accountLabels.AddView(login,new LinearLayout.LayoutParams(-1,-2));connectionRow.AddView(accountLabels,new LinearLayout.LayoutParams(0,-2,1));
        connectionRow.AddView(Tag("توکن انتخاب‌شده",Accent,Surface));
        var search=Field(filters,"نام یا آدرس مخزن",repository.Text??"",paste:true,technical:true);search.Hint="owner/repo";
        search.ImeOptions=global::Android.Views.InputMethods.ImeAction.Search;
        var count=Text("در حال دریافت فهرست…",12,true);count.SetPadding(Dp(3),Dp(5),Dp(3),0);filters.AddView(count);
        var bar=new ProgressBar(this,null,global::Android.Resource.Attribute.ProgressBarStyleHorizontal){Indeterminate=true,Visibility=ViewStates.Gone};bar.IndeterminateTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);filters.AddView(bar,new LinearLayout.LayoutParams(-1,Dp(3)));
        var scroll=new ScrollView(this){FillViewport=true};var rows=Column();rows.SetPadding(Dp(13),0,Dp(13),Dp(9));scroll.AddView(rows);shell.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        var footer=Column();footer.SetPadding(Dp(13),Dp(8),Dp(13),Dp(10));footer.SetBackgroundColor(Card);shell.AddView(footer);
        var foot=Row();footer.AddView(foot);
        DirectGitHubRepositoryCatalog catalog=new([],false);bool listLoaded=false,listUnavailable=false,working=false;
        DirectGitHubAccessDiagnostic? diagnostic=null;
        string? directQuery=null;
        int limit=40;
        Button? lookup=null,refresh=null;
        bool IsExact(string q){try{_ = DirectGitHubRepositoryIdentity.Normalize(q);return true;}catch(ArgumentException){return false;}}
        void Choose(DirectGitHubRepository repo)
        {
            if(working||_busy)return;
            repository.Text=repo.FullName;branch.Text=repo.DefaultBranch;
            if(string.IsNullOrWhiteSpace(name.Text))name.Text=repo.FullName.Split('/')[1];dialog.Dismiss();
        }
        void AddRepository(DirectGitHubRepository repo,bool verified=false)
        {
            var split=repo.FullName.Split('/',2);var item=Box(rows);item.SetPadding(Dp(11),Dp(9),Dp(11),Dp(9));item.Background=Bordered(Card,12,verified?Accent:Line);
            var main=Row();item.AddView(main);var graphic=new ImageView(this);graphic.SetImageResource(Resource.Drawable.ui_folder);graphic.SetColorFilter(Accent);graphic.Background=Shape(Surface,9);graphic.SetPadding(Dp(7),Dp(7),Dp(7),Dp(7));main.AddView(graphic,new LinearLayout.LayoutParams(Dp(36),Dp(36)));
            var identity=Column();identity.SetPadding(Dp(8),0,Dp(8),0);
            var owner=Ltr(split[0],11,true);owner.Gravity=GravityFlags.Right;identity.AddView(owner,new LinearLayout.LayoutParams(-1,-2));
            var repoName=Ltr(split.Length==2?split[1]:repo.FullName,15,false);repoName.Typeface=Font(true);repoName.Gravity=GravityFlags.Right;identity.AddView(repoName,new LinearLayout.LayoutParams(-1,-2));main.AddView(identity,new LinearLayout.LayoutParams(0,-2,1));
            var arrow=new ImageView(this);arrow.SetImageResource(Resource.Drawable.ui_forward);arrow.SetColorFilter(Muted);main.AddView(arrow,new LinearLayout.LayoutParams(Dp(18),Dp(18)));
            var info=Row();info.SetPadding(0,Dp(5),0,0);item.AddView(info);info.AddView(Tag(repo.IsPrivate?"خصوصی":"عمومی",Muted,Surface));info.AddView(new Space(this),new LinearLayout.LayoutParams(Dp(6),1));info.AddView(Ltr(repo.DefaultBranch,11,true),new LinearLayout.LayoutParams(0,-2,1));if(verified)info.AddView(Tag("دسترسی تأیید",Accent,Surface));
            item.Clickable=true;item.Focusable=true;item.ContentDescription="انتخاب "+repo.FullName;item.Click+=(_,_)=>Choose(repo);
        }
        void Filter()
        {
            if(!dialog.IsShowing)return;
            var query=search.Text??"";rows.RemoveAllViews();bar.Visibility=working?ViewStates.Visible:ViewStates.Gone;
            lookup!.Enabled=!working&&IsExact(query)&&Connected(account);refresh!.Enabled=!working&&Connected(account);
            var matches=catalog.Filter(query).ToList();
            var tested=directQuery==query?diagnostic:null;
            if(tested?.Status==DirectGitHubAccessStatus.Success&&tested.Repository is DirectGitHubRepository verified)
            {
                matches.RemoveAll(r=>r.FullName.Equals(verified.FullName,StringComparison.OrdinalIgnoreCase));
                matches.Insert(0,verified);
            }
            else if(tested is not null&&IsExact(query))
            {
                var failedRepo=DirectGitHubRepositoryIdentity.Normalize(query);
                matches.RemoveAll(r=>r.FullName.Equals(failedRepo,StringComparison.OrdinalIgnoreCase));
            }
            count.Text=working?"در حال ارتباط با GitHub…":listUnavailable?"فهرست GitHub در دسترس نیست":!listLoaded?"فهرست هنوز دریافت نشده":$"{matches.Count} نتیجه از {catalog.Repositories.Count} مخزن"+(catalog.IsComplete?"":" · فهرست محدود");
            if(tested is not null)
            {
                var outcome=Box(rows);var success=tested.Status==DirectGitHubAccessStatus.Success;
                outcome.Background=Bordered(success?Surface:Card,13,success?Accent:Color.ParseColor(_dark?"#8b4e56":"#dba6ad"));
                outcome.AddView(Heading(success?"دسترسی مخزن تأیید شد":"نتیجه بررسی دسترسی",14));outcome.AddView(Text(AccessMessage(tested),12,true));
                if(!success)
                {
                    if(tested.HttpStatus is global::System.Net.HttpStatusCode httpStatus)outcome.AddView(Ltr("HTTP "+(int)httpStatus,11,true));
                    if(IsExact(query))
                    {
                        var owner=DirectGitHubRepositoryIdentity.Normalize(query).Split('/')[0];
                        AddButton(outcome,"ساخت توکن خواندنی برای "+owner,()=>OpenNewGitHubToken(owner),true);
                    }
                    AddButton(outcome,"باز کردن تنظیمات توکن در GitHub",OpenGitHubTokenSettings);
                }
            }
            if(matches.Count==0&&!working&&tested is null)
            {
                var empty=Box(rows);empty.SetPadding(Dp(14),Dp(16),Dp(14),Dp(16));empty.SetGravity(GravityFlags.Center);
                var art=new ImageView(this);art.SetImageResource(Resource.Drawable.ui_folder);art.SetColorFilter(Muted);empty.AddView(art,new LinearLayout.LayoutParams(Dp(48),Dp(48)));
                var title=Heading(listUnavailable?"فهرست قابل دریافت نیست":string.IsNullOrWhiteSpace(query)?"مخزنی در دسترس نیست":"نتیجه‌ای مطابق جستجو نیست",15);title.Gravity=GravityFlags.Center;empty.AddView(title);
                var hint=Text("با نام مالک یا مخزن جستجو کنید. برای مخزن سازمانی که در فهرست نیست، آدرس کامل owner/repo را وارد و دسترسی را مستقیماً بررسی کنید.",12,true);hint.Gravity=GravityFlags.Center;empty.AddView(hint);
                AddButton(empty,"تنظیمات توکن GitHub",OpenGitHubTokenSettings);
            }
            int rendered=0;
            foreach(var repo in matches.Take(limit)){AddRepository(repo,tested?.Status==DirectGitHubAccessStatus.Success&&tested.Repository?.FullName.Equals(repo.FullName,StringComparison.OrdinalIgnoreCase)==true);rendered++;}
            if(rendered<matches.Count)AddButton(rows,$"نمایش {Math.Min(40,matches.Count-rendered)} مخزن دیگر",()=>{limit+=40;Filter();});
            if(!Connected(account)){var disconnected=Box(rows);disconnected.AddView(Text("توکن این اتصال معتبر نیست. به مدیریت اتصال برگردید و آن را دوباره برقرار کنید.",12));}
        }
        void LoadCatalog()=>_=RunAsync("خواندن فهرست مخزن‌ها",async ct=>{
            working=true;diagnostic=null;directQuery=null;Filter();
            try{catalog=await client.GetRepositoryCatalogAsync(ct);listLoaded=true;listUnavailable=false;}
            catch(DirectGitHubAuthenticationException){catalog=new([],false);listUnavailable=true;await RefreshAccountLocalAsync(ct);}
            catch(HttpRequestException){catalog=new([],false);listUnavailable=true;}
            catch(InvalidOperationException){catalog=new([],false);listUnavailable=true;}
            catch(global::System.Text.Json.JsonException){catalog=new([],false);listUnavailable=true;}
            catch(global::System.OperationCanceledException)when(!ct.IsCancellationRequested){catalog=new([],false);listUnavailable=true;}
            finally{working=false;Filter();}
        },false);
        void Lookup()=>_=RunAsync("بررسی دسترسی مخزن",async ct=>{
            string query=search.Text??"";if(!IsExact(query))return;working=true;diagnostic=null;directQuery=null;Filter();
            try{
                var tested=await client.DiagnoseRepositoryAccessAsync(query,null,ct);
                if(tested.Status==DirectGitHubAccessStatus.AuthenticationRequired)await RefreshAccountLocalAsync(ct);
                if(dialog.IsShowing&&search.Text==query){diagnostic=tested;directQuery=query;}
            }finally{working=false;Filter();}
        },false);
        refresh=Button("بازخوانی فهرست",LoadCatalog);lookup=Button("بررسی مستقیم دسترسی",Lookup,true);
        AddEqualAction(foot,lookup,46);AddEqualAction(foot,refresh,46);
        search.TextChanged+=(_,_)=>{diagnostic=null;directQuery=null;limit=40;Filter();scroll.ScrollTo(0,0);};
        search.EditorAction+=(_,e)=>{if(e.ActionId==global::Android.Views.InputMethods.ImeAction.Search){if(lookup.Enabled)Lookup();e.Handled=true;}};
        ShowPicker(dialog,shell,true);Filter();LoadCatalog();
    }

    private void ChooseProjectBranch(IReadOnlyList<DirectGitHubBranch> branches,EditText field)
    {
        var dialog=new Dialog(this);var shell=Column();shell.Background=Bordered(Card,18);shell.ClipToOutline=true;
        PickerHeader(shell,dialog,"انتخاب شاخه","شاخه مورد استفاده برای دریافت فایل‌ها");
        var top=Column();top.SetPadding(Dp(12),0,Dp(12),0);shell.AddView(top);var search=Field(top,"جستجوی شاخه",technical:true);search.Hint="main";
        var scroll=new ScrollView(this){FillViewport=false};var list=Column();list.SetPadding(Dp(12),Dp(3),Dp(12),Dp(8));scroll.AddView(list);shell.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        void RenderBranches()
        {
            list.RemoveAllViews();var hits=branches.Where(b=>b.Name.Contains(search.Text??"",StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach(var branch in hits.Take(80))
            {
                var selected=string.Equals(branch.Name,field.Text,StringComparison.Ordinal);var row=Box(list);row.Background=Bordered(selected?Surface:Card,11,selected?Accent:Line);
                var content=Row();row.AddView(content);content.AddView(Ltr(branch.Name,14,false),new LinearLayout.LayoutParams(0,-2,1));
                if(selected)content.AddView(Tag("انتخاب‌شده",Accent,Surface));
                row.Clickable=true;row.Focusable=true;row.ContentDescription="انتخاب شاخه "+branch.Name;
                row.Click+=(_,_)=>{field.Text=branch.Name;dialog.Dismiss();};
            }
            if(hits.Length==0)list.AddView(Text("شاخه‌ای مطابق جستجو نیست.",12,true));
            if(hits.Length>80)list.AddView(Text("برای مشاهده سایر شاخه‌ها، جستجو را دقیق‌تر کنید.",12,true));
        }
        search.TextChanged+=(_,_)=>RenderBranches();RenderBranches();
        var foot=Column();foot.SetPadding(Dp(12),0,Dp(12),Dp(8));shell.AddView(foot);AddButton(foot,"انصراف",dialog.Dismiss);
        ShowPicker(dialog,shell,false,Math.Clamp(250+branches.Count*56,300,540));
    }

    private void GitSettings()
    {
        var p=_project;
        var available=_connections.Where(Connected).ToArray();
        var chosen=Connection(_settingsConnectionId??p?.GitHubAccountId);
        if(!Connected(chosen)&&p is null&&available.Length==1)chosen=available[0];
        var accountCard=Box(_body);var heading=Row();accountCard.AddView(heading);
        heading.AddView(Heading("اتصال GitHub پروژه",14),new LinearLayout.LayoutParams(0,-2,1));
        heading.AddView(Button("مدیریت",()=>OpenAccount("settings")),new LinearLayout.LayoutParams(Dp(80),Dp(44)));
        if(available.Length==0){accountCard.AddView(Text("ابتدا یک اتصال GitHub ذخیره کنید.",12,true));return;}
        var selectedRow=Row();selectedRow.SetPadding(Dp(1),Dp(6),Dp(1),Dp(2));accountCard.AddView(selectedRow);
        var identity=Column();var selectedTitle=Heading(chosen?.DisplayName??"انتخاب اتصال",14);identity.AddView(selectedTitle);
        var selectedLogin=Ltr(chosen is null?"":("@"+chosen.Login),11,true);selectedLogin.Gravity=GravityFlags.Right;identity.AddView(selectedLogin,new LinearLayout.LayoutParams(-1,-2));
        var selectedState=Text("نیاز به اتصال مجدد",11,true);selectedState.Visibility=chosen is not null&&!Connected(chosen)?ViewStates.Visible:ViewStates.Gone;identity.AddView(selectedState);
        selectedRow.AddView(identity,new LinearLayout.LayoutParams(0,-2,1));
        selectedRow.AddView(Button("تغییر اتصال",()=>ChooseConnection(available,chosen,account=>{
            chosen=account;_settingsConnectionId=account.Id;selectedTitle.Text=account.DisplayName;selectedLogin.Text="@"+account.Login;selectedState.Visibility=ViewStates.Gone;
        })),new LinearLayout.LayoutParams(Dp(106),Dp(44)));
        accountCard.AddView(Text("انتخاب این اتصال فقط پس از ذخیره و تأیید دسترسی مخزن، روی همین پروژه اعمال می‌شود.",11,true));
        DirectGitHubAccount RequireConnection()=>Connected(chosen)?chosen!:throw new InvalidOperationException("اتصال GitHub این پروژه را انتخاب کنید.");
        var c=Box(_body);c.AddView(Heading("مشخصات پروژه",15));
        var name=Field(c,"نام پروژه *",p?.Name??"");name.Hint="مثلاً بهار ادب";
        var repo=Field(c,"مخزن GitHub *",p?.Repository??"",paste:true,technical:true);repo.Hint="owner/repo";
        repo.FocusChange+=(_,e)=>{if(!e.HasFocus&&repo.Text is string input&&!string.IsNullOrWhiteSpace(input))try{repo.Text=DirectGitHubRepositoryIdentity.Normalize(input);}catch(ArgumentException){}};
        var branch=Field(c,"شاخه پیش‌فرض *",p?.Branch??"main");
        var pickers=Row();c.AddView(pickers);
        var repoButton=Button("انتخاب مخزن",()=>{if(!Connected(chosen)){Notice("ابتدا اتصال GitHub پروژه را انتخاب کنید.",true);return;}ChooseRepository(RequireConnection(),name,repo,branch);});
        var branchButton=Button("انتخاب شاخه",()=>_=RunAsync("خواندن شاخه‌ها",async ct=>{
            var canonical=DirectGitHubRepositoryIdentity.Normalize(repo.Text??"");
            var list=await ConnectionGit(RequireConnection()).GetBranchesAsync(canonical,ct);
            if(list.Count==0)throw new InvalidOperationException("شاخه‌ای در مخزن پیدا نشد.");
            ChooseProjectBranch(list,branch);
        },false));
        pickers.SetPadding(0,Dp(7),0,Dp(2));foreach(var control in new[]{repoButton,branchButton})AddEqualAction(pickers,control);
        var check=Button("بررسی دسترسی مخزن و شاخه",()=>_=RunAsync("بررسی دسترسی",async ct=>{
            var account=RequireConnection();var result=await ConnectionGit(account).DiagnoseRepositoryAccessAsync(repo.Text??"",branch.Text??"",ct);
            if(result.Status==DirectGitHubAccessStatus.AuthenticationRequired)await RefreshAccountLocalAsync(ct);
            if(result.Status!=DirectGitHubAccessStatus.Success)throw new InvalidOperationException(AccessMessage(result));
            Result(AccessMessage(result));
        },false));c.AddView(check,new LinearLayout.LayoutParams(-1,Dp(44)));
        c.AddView(Text("نام مخزن یا لینک کامل GitHub پذیرفته می‌شود. بررسی فقط خواندنی است؛ اتصال پس از ذخیره اعمال می‌شود.",11,true));
        var options=Box(_body);options.AddView(Heading("تنظیمات انتشار",15));
        var preview=new Switch(this){Text="پیش‌نمایش پیش از آپلود",Checked=p?.PreviewBeforeUpload??false,ShowText=false,SwitchMinWidth=Dp(46),SwitchPadding=Dp(8),SplitTrack=false};preview.SetTextColor(Ink);preview.Typeface=Font();
        var track=new global::Android.Graphics.Drawables.StateListDrawable();
        var checkedTrack=Bordered(Color.ParseColor(_dark?"#245748":"#B4E3D3"),12,Color.ParseColor(_dark?"#4E9F85":"#70B9A1"));checkedTrack.SetSize(Dp(44),Dp(24));
        var uncheckedTrack=Bordered(Color.ParseColor(_dark?"#314155":"#DCE4ED"),12,Color.ParseColor(_dark?"#566A80":"#B5C4D3"));uncheckedTrack.SetSize(Dp(44),Dp(24));
        track.AddState(new[]{global::Android.Resource.Attribute.StateChecked},checkedTrack);track.AddState(Array.Empty<int>(),uncheckedTrack);
        preview.TrackDrawable=track;preview.TrackTintList=null;
        var thumb=new global::Android.Graphics.Drawables.StateListDrawable();
        var onThumb=Shape(Accent,11);onThumb.SetSize(Dp(20),Dp(20));var offThumb=Shape(Color.ParseColor(_dark?"#C1CEDD":"#FFFFFF"),11);offThumb.SetSize(Dp(20),Dp(20));
        thumb.AddState(new[]{global::Android.Resource.Attribute.StateChecked},onThumb);thumb.AddState(Array.Empty<int>(),offThumb);preview.ThumbDrawable=thumb;preview.ThumbTintList=null;
        preview.SetMinHeight(Dp(48));options.AddView(preview);
        Rule(options);
        var exclusions=Field(options,"مسیرهای مستثنا • هر خط یک فایل یا پوشه",string.Join("\n",p?.ExcludedPaths??[]),multi:true);
        exclusions.Hint="tests\ndocs";
        options.AddView(Text("مسیرهای مستثنا منتقل نمی‌شوند؛ در وضعیت انتشار هم محاسبه نمی‌شوند.",11,true));
        options.AddView(Text("فایل‌های .env و .git همیشه محافظت می‌شوند.",11,true));
        AddButton(_bottom,"ذخیره پروژه",()=>_=RunAsync("بررسی مخزن و ذخیره پروژه",async ct=>{
            var account=RequireConnection();
            var repository=DirectGitHubRepositoryIdentity.Normalize(repo.Text??"");var selectedBranch=(branch.Text??"").Trim();
            var initial=p is null?DirectProject.Create(name.Text??"",repository,selectedBranch,"unconfigured",account.Login):(p with{Name=(name.Text??"").Trim()});
            var next=initial.LinkGitHub(account,repository,selectedBranch);
            next=(next with{PreviewBeforeUpload=preview.Checked}).WithExcludedPaths((exclusions.Text??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
            var client=ConnectionGit(account);var diagnosis=await client.DiagnoseRepositoryAccessAsync(repository,selectedBranch,ct);
            if(diagnosis.Status!=DirectGitHubAccessStatus.Success||diagnosis.Repository is null)
            {
                if(diagnosis.Status==DirectGitHubAccessStatus.AuthenticationRequired)await RefreshAccountLocalAsync(ct);
                throw new InvalidOperationException(AccessMessage(diagnosis));
            }
            next=next.LinkGitHub(account,diagnosis.Repository.FullName,selectedBranch);
            await _workspace.SaveAsync(next,ct);_project=next;_settingsConnectionId=account.Id;await ReloadAsync(ct);ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();_tab="host";
            Result("پروژه به اتصال «"+account.DisplayName+"» متصل شد؛ مقصد هاست را بررسی کنید.");
        }),true);
    }
    private void OpenHosts(string returnPage){_hostsReturnPage=returnPage;_editingHost=null;Show("hosts");}
    private void HostConnections()
    {
        _body.AddView(Heading("اتصال‌های مشترک هاست",18));
        _body.AddView(Text("هر اتصال می‌تواند برای چند پروژه استفاده شود؛ مسیر انتشار در تنظیمات هر پروژه است.",12,true));
        foreach(var host in _servers)
        {
            var card=Box(_body);card.AddView(Heading(host.DisplayName,15));
            card.AddView(Ltr($"{host.Transport} · {host.Host}:{host.Port} · {host.Username}"));
            AddButton(card,"ویرایش اتصال",()=>{_editingHost=host;Show("host-editor");});
        }
        AddButton(_bottom,"+ افزودن اتصال هاست",()=>{_editingHost=null;Show("host-editor");},true);
    }
    private void ChooseHostConnection(IReadOnlyList<ServerProfile> hosts,ServerProfile? selected,Action<ServerProfile> onSelected)
    {
        var dialog=new Dialog(this);var shell=Column();shell.Background=Bordered(Card,18);shell.ClipToOutline=true;
        PickerHeader(shell,dialog,"انتخاب هاست","اتصال مشترک مورد استفاده این پروژه");
        var list=Column();list.SetPadding(Dp(12),Dp(4),Dp(12),Dp(8));
        var scroll=new ScrollView(this){FillViewport=false};scroll.AddView(list);shell.AddView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        foreach(var host in hosts)
        {
            var active=host.Id==selected?.Id;var row=Box(list);row.Background=Bordered(active?Surface:Card,12,active?Accent:Line);
            var identity=Row();row.AddView(identity);
            var labels=Column();labels.AddView(Heading(host.DisplayName,14));
            var details=Ltr(DirectHostFormPresentation.ConnectionSummary(host),12,true);details.Gravity=GravityFlags.Right;labels.AddView(details,new LinearLayout.LayoutParams(-1,-2));
            identity.AddView(labels,new LinearLayout.LayoutParams(0,-2,1));
            identity.AddView(Tag(active?"انتخاب‌شده":"انتخاب",active?Accent:Muted,Surface));
            row.Clickable=true;row.Focusable=true;row.ContentDescription=host.DisplayName+"، "+DirectHostFormPresentation.ConnectionSummary(host)+"، "+(active?"انتخاب‌شده":"انتخاب هاست");
            row.Click+=(_,_)=>{if(_busy)return;onSelected(host);dialog.Dismiss();};
        }
        var footer=Column();footer.SetPadding(Dp(12),0,Dp(12),Dp(10));shell.AddView(footer);AddButton(footer,"انصراف",dialog.Dismiss);
        ShowPicker(dialog,shell,false,Math.Clamp(165+hosts.Count*95,260,540));
    }
    private void HostSettings()
    {
        var project=_project!;var card=Box(_body);card.AddView(Heading("اتصال مشترک هاست",15));
        var hosts=_servers.Where(h=>!h.UsesProjectDestination).ToArray();
        var chosen=DirectHostFormPresentation.FindSelectedHost(hosts,project.ProfileId);
        var prior=chosen;
        var currentBox=Box(card);currentBox.Background=Bordered(Surface,12);
        var selectedTitle=Heading("هاست انتخاب نشده",14);currentBox.AddView(selectedTitle);
        var selectedDetails=Ltr("",12,true);selectedDetails.Gravity=GravityFlags.Right;currentBox.AddView(selectedDetails,new LinearLayout.LayoutParams(-1,-2));
        var selectedState=Text("",11,true);currentBox.AddView(selectedState);
        Button? saveButton=null;Button? savedTest=null;Button? selectButton=null;
        void UpdateSelection()
        {
            selectedTitle.Text=chosen?.DisplayName??(hosts.Length==0?"هیچ اتصال هاستی ثبت نشده":"هاست انتخاب نشده");
            selectedDetails.Text=chosen is null?"":DirectHostFormPresentation.ConnectionSummary(chosen);
            selectedDetails.Visibility=chosen is null?ViewStates.Gone:ViewStates.Visible;
            selectedState.Text=chosen is null?(hosts.Length==0?"ابتدا یک اتصال هاست اضافه کنید.":"از فهرست اتصال‌های ذخیره‌شده، هاست پروژه را انتخاب کنید."):chosen.Id!=project.ProfileId?"هاست جدید انتخاب شد؛ مسیرهای انتشار را بررسی و ذخیره کنید.":"اتصال فعلی پروژه";
            if(selectButton is not null)selectButton.Text=chosen is null?"انتخاب هاست":"تغییر هاست";
            if(saveButton is not null)saveButton.Enabled=chosen is not null;
            if(savedTest is not null)savedTest.Visibility=chosen?.Id==project.ProfileId?ViewStates.Visible:ViewStates.Gone;
        }
        if(hosts.Length>0)
        {
            selectButton=Button("انتخاب هاست",()=>ChooseHostConnection(hosts,chosen,host=>{chosen=host;UpdateSelection();}));
            var selectLayout=new LinearLayout.LayoutParams(-1,Dp(46));selectLayout.SetMargins(0,Dp(3),0,Dp(3));card.AddView(selectButton,selectLayout);
            AddButton(card,"مدیریت اتصال‌های هاست",()=>OpenHosts("settings"));
        }
        else AddButton(card,"+ افزودن اتصال هاست",()=>{_hostsReturnPage="settings";_editingHost=null;Show("host-editor");});
        var mappingCard=Box(_body);mappingCard.AddView(Heading("مسیرهای انتشار این پروژه",15));
        if(project.Destination is null&&prior is not null)
            mappingCard.AddView(Text("مسیرهای قبلی فقط به عنوان پیش‌نویس نمایش داده شده‌اند. قبل از انتشار، آنها را برای همین پروژه بررسی و ذخیره کنید.",12,true));
        if(project.Destination is not null&&project.ResolveTarget(hosts) is null)
            mappingCard.AddView(Text("اتصال ذخیره‌شده تغییر کرده؛ مقصد را دوباره بررسی و تأیید کنید.",12,true));
        var rootValue=project.Destination?.RemoteRoot??prior?.RemoteRoot??"/";
        var oldMappings=project.Destination?.Mappings??prior?.PathMappings??[];
        var root=Field(mappingCard,"ریشه مقصد پروژه",rootValue,technical:true);
        var mappings=Field(mappingCard,"نگاشت‌ها؛ هر خط پوشه => مقصد",string.Join("\n",oldMappings.Select(m=>$"{m.LocalPrefix} => {m.RemoteDirectory}")),multi:true);
        mappings.Hint="app => /core/app\npublic => /public_html";
        mappingCard.AddView(Text("نگاشت‌ها فقط برای همین پروژه ذخیره می‌شوند. اگر خالی باشند، ریشه مقصد اعمال می‌شود؛ برای نگاشت صریح کل مخزن از . استفاده کنید.",11,true));
        AddButton(mappingCard,"+ افزودن مسیر",()=>AddMappingDialog(mappings,root));
        if(project.ResolveTarget(hosts) is { } savedTarget)
        {
            savedTest=Button("تست مقصد ذخیره‌شده",()=>_=RunAsync("در حال تست مقصد",ct=>TestSavedHostAsync(savedTarget,ct),false));
            var testLayout=new LinearLayout.LayoutParams(-1,Dp(46));testLayout.SetMargins(0,Dp(3),0,Dp(3));mappingCard.AddView(savedTest,testLayout);
        }
        saveButton=Button("تأیید و ذخیره مقصد پروژه",()=>_=RunAsync("ذخیره مقصد پروژه",async ct=>{
            if(chosen is null)throw new InvalidOperationException("ابتدا اتصال مشترک هاست را انتخاب کنید.");
            var latest=(await _profiles.LoadAsync(ct)).SingleOrDefault(h=>h.Id==chosen.Id);
            if(latest is null||latest.KeyReference!=chosen.KeyReference||!ServerProfilePolicy.HasSameConnection(latest,chosen.Host,chosen.Port,chosen.Username,chosen.Transport))
                throw new InvalidOperationException("اتصال هاست تغییر کرده؛ تنظیمات را دوباره باز کنید.");
            if(DirectHostFormPresentation.MappingError(mappings.Text??"",root.Text??"/") is string issue)throw new ArgumentException(issue);
            var rules=DeploymentPathMappings.Parse(mappings.Text??"",root.Text??"/");
            var next=project.WithDestination(latest,root.Text??"/",rules);
            await _workspace.SaveAsync(next,ct);_project=next;await ReloadAsync(ct);_checks.Clear();
            if(_settingsReturnPage=="home"){_page="home";_project=null;}else{_page="project";if(_project is not null&&RestoreHistory(_project))RestoreFiles(_project);}
            Result("مقصد همین پروژه ذخیره شد؛ اتصال و مسیر پروژه‌های دیگر تغییر نکرد.");
        }),true);
        var saveLayout=new LinearLayout.LayoutParams(-1,Dp(46));saveLayout.SetMargins(0,Dp(3),0,Dp(3));_bottom.AddView(saveButton,saveLayout);UpdateSelection();
    }

    private void HostConnectionEditor()
    {
        var profile=_editingHost;var c=Box(_body);c.AddView(Heading("اتصال به هاست",15));
        var name=Field(c,"عنوان سرور",profile?.DisplayName??"");var host=Field(c,"آدرس هاست",profile?.Host??"");
        c.AddView(Text("پروتکل",13,true));string[] protocols=["FTPS","FTP","SFTP / SSH"];
        int selectedProtocol=profile?.Transport switch{ServerTransportKind.Ftp=>1,ServerTransportKind.Sftp=>2,_=>0};
        Button? protocolButton=null;EditText? port=null;Action? updateProtocolUi=null;
        protocolButton=Button(protocols[selectedProtocol],()=>DialogBuilder().SetTitle("پروتکل اتصال").SetItems(protocols,(_,e)=>{
            selectedProtocol=e.Which;protocolButton!.Text=protocols[selectedProtocol];if(port is not null)port.Text=selectedProtocol==2?"22":"21";updateProtocolUi?.Invoke();
        }).Show());
        c.AddView(protocolButton,new LinearLayout.LayoutParams(-1,Dp(44)));
        port=Field(c,"پورت",(profile?.Port??21).ToString());var user=Field(c,"نام کاربری هاست",profile?.Username??"",paste:true,technical:true);
        var password=Field(c,"رمز عبور / رمز کلید SSH",secret:true,paste:true);password.Hint="خالی: حفظ رمز ذخیره‌شده در همان حساب";
        var sshFields=Column();c.AddView(sshFields);var fingerprint=Field(sshFields,"اثر انگشت SHA256 میزبان SSH (از مدیر سرور)");
        fingerprint.Hint="SHA256:…";
        _keyLabel=Text(_pendingKey is null?"کلید خصوصی: انتخاب نشده / قبلی":"کلید انتخاب شد",12,true);sshFields.AddView(_keyLabel);
        AddButton(sshFields,"انتخاب فایل PPK / OpenSSH",PickKey);
        var plain=new CheckBox(this){Text="اتصال FTP بدون رمزگذاری را آگاهانه می‌پذیرم"};plain.SetTextColor(Ink);plain.Typeface=Font();plain.ButtonTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);c.AddView(plain);
        updateProtocolUi=()=>{sshFields.Visibility=selectedProtocol==2?ViewStates.Visible:ViewStates.Gone;plain.Visibility=selectedProtocol==1?ViewStates.Visible:ViewStates.Gone;plain.Checked=false;};updateProtocolUi();
        
        c.AddView(Text("مسیرهای انتشار در تنظیمات هر پروژه ذخیره می‌شوند. تغییر اتصال مشترک، مقصدهای پروژه‌ها را تغییر نمی‌دهد.",12,true));
        if(profile is not null)AddButton(c,"تست اتصال ذخیره‌شده",()=>_=RunAsync("در حال تست اتصال",ct=>TestSavedHostAsync(profile,ct),false));
        AddButton(_bottom,"ذخیره اتصال هاست",()=>_=RunAsync("ذخیره اتصال",async ct=>{
            var transport=selectedProtocol switch{1=>ServerTransportKind.Ftp,2=>ServerTransportKind.Sftp,_=>ServerTransportKind.Ftps};
            if(!int.TryParse(port.Text,out var number))throw new ArgumentException("پورت معتبر نیست.");
            var draft=new DirectServerDraft(profile?.Id,name.Text??"",host.Text??"",number,user.Text??"",profile?.RemoteRoot??"/",string.Join("\n",(profile?.PathMappings??[]).Select(m=>$"{m.LocalPrefix} => {m.RemoteDirectory}")),transport);
            if(profile is not null&&!ServerProfilePolicy.HasSameConnection(profile,draft.Host,number,draft.Username,transport)&&_projects.Any(p=>p.ProfileId==profile.Id))
            {
                if(!await ConfirmAsync("تغییر اتصال مشترک","تغییر میزبان، حساب یا پروتکل ممکن است مقصدهای پروژه‌های متصل را نامعتبر کند. تا تأیید مجدد مسیرهای پروژه، انتقال انجام نخواهد شد.",ct))return;
            }
            var pwd=password.Text;ServerProfile saved;
            if(transport==ServerTransportKind.Sftp)
            {
                var same=profile is not null&&ServerProfilePolicy.HasSameConnection(profile,draft.Host,number,draft.Username,transport);
                bool hasNew=_pendingKey is not null||!string.IsNullOrEmpty(pwd)||!string.IsNullOrWhiteSpace(fingerprint.Text);
                DirectSshCredentials creds;
                if(!hasNew&&same)creds=await _sshSecrets.ReadAsync(profile!.KeyReference,ct);
                else {
                    if(string.IsNullOrWhiteSpace(fingerprint.Text))throw new ArgumentException("اثر انگشت معتبر میزبان SSH لازم است.");
                    creds=new DirectSshCredentials(_pendingKey is null?pwd:null,_pendingKey is null?null:Convert.ToBase64String(_pendingKey),_pendingKey is null?null:pwd,fingerprint.Text!).Validate();
                    if(creds.KeyBase64 is not null){using var verifiedKey=AndroidSftpRemoteTransport.ParseKey(creds);}
                }
                var reference=!hasNew&&same?profile!.KeyReference:"android-ssh:"+Guid.NewGuid().ToString("N");
                bool newReference=reference!=profile?.KeyReference;if(newReference)await _sshSecrets.SaveAsync(reference,creds,ct);
                try{
                    saved=ServerProfilePolicy.Create(profile?.Transport==ServerTransportKind.Sftp?profile!.Id:Guid.NewGuid().ToString("N"),draft.DisplayName,draft.Host,number,draft.Username,profile?.Transport==ServerTransportKind.Sftp?profile!.RemoteRoot:"/",reference,transport,profile?.Transport==ServerTransportKind.Sftp?profile!.PathMappings:null);
                    if(profile?.Transport==ServerTransportKind.Sftp)saved=saved with{RemoteRoot=profile.RemoteRoot,PathMappings=profile.PathMappings};
                    await _profiles.UpsertAsync(saved,ct);
                }catch{if(newReference)await _sshSecrets.ClearAsync(reference,CancellationToken.None);throw;}
                if(newReference&&profile?.Transport==ServerTransportKind.Sftp)await _sshSecrets.ClearAsync(profile.KeyReference,CancellationToken.None);
            }
            else {
                // A protocol change receives a new profile and secret to avoid treating an SSH reference as an FTP password.
                if(profile is not null&&profile.Transport==ServerTransportKind.Sftp)draft=draft with{Id=null};
                saved=await new DirectServerProfiles(_profiles,_ftpSecrets,_transport).SaveConnectionAsync(draft,pwd,plain.Checked,ct);
            }
            if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;}
            password.Text="";await ReloadAsync(ct);_checks.Clear();_editingHost=null;_page="hosts";Result("اتصال «"+saved.DisplayName+"» ذخیره شد؛ مقصد هر پروژه جداگانه تنظیم می‌شود.");
        }),true);
    }
    private void PickKey()
    {
        var intent=new Intent(Intent.ActionOpenDocument);intent.AddCategory(Intent.CategoryOpenable);intent.SetType("*/*");StartActivityForResult(intent,KeyPicker);
    }
    protected override void OnActivityResult(int requestCode,global::Android.App.Result resultCode,Intent? data)
    {
        base.OnActivityResult(requestCode,resultCode,data);if(requestCode!=KeyPicker||resultCode!=global::Android.App.Result.Ok||data?.Data is null)return;
        try{
            using var stream=ContentResolver!.OpenInputStream(data.Data)??throw new IOException();
            using var bytes=new MemoryStream();var buffer=new byte[4096];int n;
            while((n=stream.Read(buffer,0,buffer.Length))>0){bytes.Write(buffer,0,n);if(bytes.Length>256000)throw new IOException();}
            if(_pendingKey is not null)Array.Clear(_pendingKey);_pendingKey=bytes.ToArray();
            if(_keyLabel is not null)_keyLabel.Text="کلید انتخاب شد؛ هنگام ذخیره رمزگذاری می‌شود.";
        }catch{Notice("فایل کلید معتبر یا قابل خواندن نیست.",true);}
    }

    protected override void OnDestroy()
    {
        _life.Cancel();_http?.Dispose();if(_pendingKey is not null)Array.Clear(_pendingKey);_handler?.RemoveCallbacksAndMessages(null);base.OnDestroy();
    }
}

