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
public sealed class DirectProjectsActivity:Activity
{
    private readonly CancellationTokenSource _life=new();
    private DirectProjectWorkspace _workspace=null!;
    private JsonServerProfileStore _profiles=null!;
    private JsonDeploymentHistoryStore _history=null!;
    private AndroidFtpSecretStore _ftpSecrets=null!;
    private AndroidSshSecretStore _sshSecrets=null!;
    private RemoteTransportRouter _transport=null!;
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
        var ftp=new FtpRemoteTransport(p=>new FluentFtpClientAdapter(p.FtpsCertificateSha256,p.FtpsCertificateAutoPinned),_ftpSecrets,_profiles);
        _transport=new RemoteTransportRouter(new Dictionary<ServerTransportKind,IRemoteTransport>{
            [ServerTransportKind.Ftp]=ftp,[ServerTransportKind.Ftps]=ftp,[ServerTransportKind.Sftp]=new AndroidSftpRemoteTransport(_sshSecrets)});
        _http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(60)};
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
        var v=new TextView(this){Text=text,TextSize=size,Typeface=Font()};v.SetTextColor(muted?Muted:Ink);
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
        var label=Text(text,size,muted);label.TextDirection=TextDirection.Ltr;label.Gravity=GravityFlags.Left;return label;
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
    private static Color PublicationColor(DirectPublicationState state)=>Color.ParseColor(state switch
    {
        DirectPublicationState.Published=>"#24734c",
        DirectPublicationState.Partial=>"#946000",
        DirectPublicationState.NotPublished=>"#a13639",
        _=>"#596577"
    });
    private LinearLayout Box(LinearLayout parent)
    {
        var card=Column();card.Background=Bordered(Card,15);card.SetPadding(Dp(13),Dp(11),Dp(13),Dp(11));
        var lp=new LinearLayout.LayoutParams(-1,-2);lp.SetMargins(0,Dp(5),0,Dp(5));parent.AddView(card,lp);return card;
    }
    private Button Button(string label,Action action,bool primary=false)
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
        b.Click+=(_,_)=>{if(!_busy)action();};return b;
    }
    private void AddButton(LinearLayout layout,string label,Action action,bool primary=false)
    {
        var b=Button(label,action,primary);var lp=new LinearLayout.LayoutParams(-1,Dp(46));lp.SetMargins(0,Dp(3),0,Dp(3));layout.AddView(b,lp);
    }

    private void Render()
    {
        if(_life.IsCancellationRequested)return;
        _root=Column();_root.SetFitsSystemWindows(true);_root.SetBackgroundColor(Bg);_header=Row();_header.SetBackgroundColor(Card);
        _header.SetPadding(Dp(13),Dp(6),Dp(13),Dp(6));_root.AddView(_header,new LinearLayout.LayoutParams(-1,Dp(62)));
        if(_page!="home")
        {
            var back=Button("‹",Back);back.TextSize=22;back.ContentDescription="بازگشت";_header.AddView(back,new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        }
        else
        {
            var brand=new ImageView(this); brand.SetImageResource(Resource.Drawable.brand_mark);
            brand.ContentDescription="رایا گیت دیپلوی";
            _header.AddView(brand,new LinearLayout.LayoutParams(Dp(38),Dp(38)));
        }
        var brandText=Column();brandText.SetPadding(Dp(9),0,Dp(9),0);
        brandText.AddView(Heading(_page switch{"home"=>"رایا گیت دیپلوی","settings"=>"تنظیمات پروژه","history"=>"تاریخچه انتقال‌ها",_=>_project?.Name??"پروژه"},15));
        var subtitle=_page switch{"home"=>"RAAYA GIT DEPLOY • MOBILE","settings"=>_project?.Name??"پروژه جدید","history"=>_project?.Name??"همه پروژه‌ها",_=>_project?.Repository??""};
        brandText.AddView(Text(subtitle,10,true));_header.AddView(brandText,new LinearLayout.LayoutParams(0,-2,1));
        var menu=Button("☰",Menu);menu.ContentDescription="منو";menu.TextSize=19;_header.AddView(menu,new LinearLayout.LayoutParams(Dp(44),Dp(44)));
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
        if(_page=="home")Home();else if(_page=="project")Project();else if(_page=="settings")Settings();else _body.AddView(Text("در حال خواندن تاریخچه…",14,true));
        if(_restoreScrollY is int position){_restoreScrollY=null;var scroll=_scroll;scroll.Post(()=>scroll.ScrollTo(0,position));}
    }
    private void Show(string page){_page=page;if(page=="home")_project=null;Render();}
    private void Back(){if(_busy)return;if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;} Show(_page=="settings"&&_project is not null?"project":"home");}
    public override void OnBackPressed(){if(!_busy){if(_page=="home")base.OnBackPressed();else Back();}}
    private void Menu()
    {
        if(_busy)return;
        var dialog=new Dialog(this);
        var sheet=Column();sheet.Background=Bordered(Card,20);sheet.SetPadding(Dp(16),Dp(13),Dp(16),Dp(18));
        var head=Row();head.AddView(Heading("منو",18),new LinearLayout.LayoutParams(0,-2,1));
        var close=Button("×",()=>dialog.Dismiss());close.ContentDescription="بستن منو";head.AddView(close,new LinearLayout.LayoutParams(Dp(44),Dp(44)));sheet.AddView(head);
        void Item(string icon,string title,Action action)
        {
            var row=Row();row.SetPadding(Dp(8),Dp(8),Dp(8),Dp(8));row.AddView(Tag(icon,Accent,Surface),new LinearLayout.LayoutParams(Dp(36),-2));
            var label=Text(title,14);label.SetPadding(Dp(12),Dp(4),Dp(3),Dp(4));row.AddView(label,new LinearLayout.LayoutParams(0,-2,1));row.AddView(Text("‹",20,true));
            row.Clickable=true;row.Focusable=true;row.ContentDescription=title;row.Click+=(_,_)=>{dialog.Dismiss();action();};sheet.AddView(row,new LinearLayout.LayoutParams(-1,Dp(54)));Rule(sheet);
        }
        Item("▤","پروژه‌ها",()=>Show("home"));
        Item("◷","تاریخچه انتقال‌ها",()=>{_page="history";Render();_=RunAsync("دریافت تاریخچه",HistoryAsync,false);});
        if(_project is not null)Item("⚙","تنظیمات همین پروژه",()=>{_tab="git";Show("settings");});
        Item("◐","تم برنامه",ThemeDialog);
        dialog.SetContentView(sheet);dialog.Show();
        if(dialog.Window is Window window)
        {
            window.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(Color.Transparent));
            window.SetGravity(GravityFlags.Bottom);window.SetLayout(-1,-2);window.SetDimAmount(.5f);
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
        catch(DirectGitHubAuthenticationException){failure="توکن گیت‌هاب معتبر نیست؛ تنظیمات پروژه را بررسی کنید.";}
        catch(ArgumentException ex){failure=ex.ParamName switch{
            "name"=>"نام پروژه را وارد کنید (حداکثر ۱۲۰ نویسه).",
            "repository"=>"مخزن را به شکل owner/repo وارد کنید، نه لینک کامل.",
            "branch"=>"نام شاخه را وارد کنید.",
            "githubUser"=>"نام کاربری معتبر GitHub را وارد کنید.",
            _=>ex.Message};}
        catch(InvalidOperationException ex){failure=ex.Message;}
        catch(Exception){failure="عملیات انجام نشد. اتصال، دسترسی و تنظیمات پروژه را بررسی کنید.";}
        finally{_busy=false;if(!_life.IsCancellationRequested){if(rerender&&(failure is null||_page!="settings"))Render();_progress.Visibility=ViewStates.Gone;_progressCaption.Visibility=ViewStates.Gone;if(failure is not null){_queuedNotice=null;Notice(failure,true);}else if(_queuedNotice is not null){var message=_queuedNotice;_queuedNotice=null;Notice(message);}}}
    }
    private string? _queuedNotice;
    private void Result(string text){_queuedNotice=text;}
    private void Progress(string caption,int? percent)
    {
        if(!_busy||_life.IsCancellationRequested)return;
        _progress.Visibility=ViewStates.Visible;_progressCaption.Visibility=ViewStates.Visible;_progressCaption.Text=caption;
        _progress.Indeterminate=percent is null;if(percent is int n)_progress.Progress=Math.Clamp(n,0,100);
    }
    private void Notice(string text,bool error=false)
    {
        _notice.RemoveAllViews();_notice.Background=Shape(error?Color.ParseColor("#a13a47"):(_dark?Color.ParseColor("#18483d"):Color.ParseColor("#d1f4e7")));
        var message=Text(text,13); if(error)message.SetTextColor(Color.White);message.SetPadding(Dp(9),Dp(7),Dp(7),Dp(7));
        _notice.AddView(message,new LinearLayout.LayoutParams(0,-2,1));var close=Button("×",()=>_notice.Visibility=ViewStates.Gone);close.ContentDescription="بستن پیام";close.Background=Shape(Color.Transparent,8);close.SetTextColor(error?Color.White:Ink);
        // Dismiss also while a different operation is running.
        close.Click+=(_,_)=>_notice.Visibility=ViewStates.Gone;
        _notice.AddView(close,new LinearLayout.LayoutParams(Dp(44),Dp(44)));_notice.Visibility=ViewStates.Visible;
        var id=++_noticeId;_handler.PostDelayed(()=>{if(id==_noticeId&&!_life.IsCancellationRequested)_notice.Visibility=ViewStates.Gone;},10000);
    }
    private async Task ReloadAsync(CancellationToken ct)
    {
        _projects=await _workspace.LoadAsync(ct);_servers=await _profiles.LoadAsync(ct);
    }
    private void Home()
    {
        _body.AddView(Heading("پروژه‌های من",22));
        _body.AddView(Text("پروژه را انتخاب کنید و تغییرات جدید را منتشر کنید.",12,true));
        var list=Column();
        if(_projects.Count>0)
        {
            var search=new EditText(this){TextSize=13,Hint="جستجوی پروژه یا مخزن"};search.SetSingleLine(true);search.Typeface=Font();
            search.SetTextColor(Ink);search.SetHintTextColor(Muted);search.SetPadding(Dp(12),Dp(6),Dp(12),Dp(6));search.Background=Bordered(Card,11);
            var lp=new LinearLayout.LayoutParams(-1,Dp(46));lp.SetMargins(0,Dp(11),0,Dp(8));_body.AddView(search,lp);
            search.TextChanged+=(_,_)=>RenderProjects(list,search.Text??"");
        }
        _body.AddView(list);RenderProjects(list,"");
        AddButton(_bottom,"+  افزودن پروژه",()=>{_project=null;_tab="git";Show("settings");},true);
    }
    private void RenderProjects(LinearLayout list,string query)
    {
        list.RemoveAllViews();
        if(_projects.Count==0)
        {
            var empty=Box(list);empty.SetGravity(GravityFlags.Center);empty.SetPadding(Dp(18),Dp(25),Dp(18),Dp(25));
            var icon=new ImageView(this);icon.SetImageResource(Resource.Drawable.brand_mark);empty.AddView(icon,new LinearLayout.LayoutParams(Dp(58),Dp(58)));
            var heading=Heading("اولین پروژه خود را اضافه کنید",16);heading.Gravity=GravityFlags.Center;empty.AddView(heading);
            var lead=Text("مخزن GitHub و مقصد هاست را یک‌بار تنظیم کنید؛ سپس فایل‌ها را با چند لمس منتشر کنید.",12,true);lead.Gravity=GravityFlags.Center;empty.AddView(lead);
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
            var identity=Column();identity.SetPadding(Dp(10),0,Dp(10),0);identity.AddView(Heading(project.Name,15));identity.AddView(Ltr(project.Repository));top.AddView(identity,new LinearLayout.LayoutParams(0,-2,1));
            top.AddView(Text("‹",20,true));Rule(c);
            var host=_servers.FirstOrDefault(x=>x.Id==project.ProfileId);var info=Row();c.AddView(info);
            info.AddView(Tag(project.Branch,Blue,Surface));info.AddView(Text(host is null?"هاست تنظیم نشده":host.DisplayName+" · "+host.Transport,11,true),new LinearLayout.LayoutParams(0,-2,1));
            var status=project.FetchedAheadCount is int ahead&&ahead>0?$"{ahead} کامیت جدید":project.FetchedHead is not null&&project.FetchedHead!=project.PulledHead?"تغییرات دریافت‌نشده":project.PulledHead is null?"هنوز دریافت نشده":"گیت: "+Short(project.PulledHead);
            c.AddView(Text(status,12,true));
            c.Clickable=true;c.Focusable=true;c.ContentDescription=project.Name+"، ورود به پروژه";c.Click+=(_,_)=>{if(!_busy)Open(project);};
        }
    }
    private DirectGitHubClient Git()=>new(_http,AndroidAccessTokenStoreFactory.CreateForProjectGitHub(this,_project!.Id));
    private DirectDeploymentService Deploy()=>new(Git(),_profiles,_transport,_history,Path.Combine(CachePath,"direct-deploy-stage"),_project?.ExcludedPaths);
    private void Open(DirectProject project)
    {
        _project=project;_branches=[];ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();_aheadCount=project.FetchedAheadCount;Show("project");
        if(project.PulledHead is not null)_=RunAsync("خواندن تاریخچه گیت",async ct=>{await LoadFirstHistoryAsync(project,ct);await LoadFileCountsAsync(ct);});
    }
    private void Project()
    {
        var p=_project!;var host=_servers.FirstOrDefault(x=>x.Id==p.ProfileId);
        var context=Box(_body);context.AddView(Ltr(p.Repository,12));
        var gitContext=Row();gitContext.AddView(Tag(p.Branch,Blue,Surface));gitContext.AddView(Ltr($"HEAD {Short(p.PulledHead)}"),new LinearLayout.LayoutParams(0,-2,1));context.AddView(gitContext);
        Rule(context);context.AddView(Text(host is null?"مقصد تنظیم نشده":$"▤  {host.DisplayName} · {host.Transport}",12,true));
        if(_aheadCount is >0)context.AddView(Tag($"{_aheadCount} کامیت جدید",Accent,Surface));
        var toolbar=Row();_body.AddView(toolbar);
        foreach(var (label,action) in new (string,Action)[]{("↻  Fetch",()=>_=RunAsync("دریافت شاخه‌ها و کامیت‌های جدید",FetchAsync)),("↓  Pull",()=>_=RunAsync("دریافت نسخه انتخابی گیت",PullAsync)),("⇄  Switch",()=>_=RunAsync("خواندن شاخه‌ها",SwitchAsync,false))})
        {var lp=new LinearLayout.LayoutParams(0,Dp(44),1);lp.SetMargins(Dp(2),0,Dp(2),0);toolbar.AddView(Button(label,action),lp);}
        _body.AddView(Heading("تاریخچه کامیت‌ها",18));
        if(p.FetchedHead is not null&&p.FetchedHead!=p.PulledHead)_body.AddView(Text("نسخه جدید دریافت شده؛ Pull را بزنید.",12,true));
        if(_commits.Count==0)_body.AddView(Text("برای مشاهده کامیت‌ها Fetch و سپس Pull را بزنید.",14,true));
        else AddButton(_body,_selected.Count>0?"لغو انتخاب کامیت‌ها":_commits.Count<=DirectCommitHistory.MaxSelected?"انتخاب همه کامیت‌های نمایش‌داده‌شده":"انتخاب ۳۰ کامیت آخر",()=>{
            if(_selected.Count>0)_selected.Clear();else foreach(var c in _commits.Take(DirectCommitHistory.MaxSelected))_selected.Add(c.Sha);Render();});
        foreach(var c in _commits)
        {
            var row=Row();row.SetGravity(GravityFlags.Top);_body.AddView(row,new LinearLayout.LayoutParams(-1,-2));
            var rail=new FrameLayout(this);var line=new View(this);line.SetBackgroundColor(Line);rail.AddView(line,new FrameLayout.LayoutParams(Dp(2),-1,GravityFlags.CenterHorizontal));
            var dot=new View(this);dot.Background=Bordered(_selected.Contains(c.Sha)?Accent:Card,9,Blue);var dotParams=new FrameLayout.LayoutParams(Dp(12),Dp(12),GravityFlags.Top|GravityFlags.CenterHorizontal);dotParams.TopMargin=Dp(24);rail.AddView(dot,dotParams);row.AddView(rail,new LinearLayout.LayoutParams(Dp(22),-1));
            var column=Column();row.AddView(column,new LinearLayout.LayoutParams(0,-2,1));var card=Box(column);card.Background=CommitCardShape(_selected.Contains(c.Sha));
            var top=Row();card.AddView(top);var check=new CheckBox(this){Checked=_selected.Contains(c.Sha),ContentDescription="انتخاب کامیت "+Short(c.Sha)};check.ButtonTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
            top.AddView(check);var caption=Heading(c.Subject,13);top.AddView(caption,new LinearLayout.LayoutParams(0,-2,1));
            check.CheckedChange+=(_,_)=>{
                if(check.Checked&&_selected.Count>=DirectCommitHistory.MaxSelected&&!_selected.Contains(c.Sha))
                {check.Checked=false;Notice("در هر آپلود حداکثر ۳۰ کامیت قابل انتخاب است.",true);return;}
                if(check.Checked)_selected.Add(c.Sha);else _selected.Remove(c.Sha);card.Background=CommitCardShape(check.Checked);dot.Background=Bordered(check.Checked?Accent:Card,9,Blue);ProjectFooter();};
            card.AddView(Ltr($"{Short(c.Sha)}  ·  {c.Author}  ·  {c.AuthoredAt?.ToLocalTime():MM/dd HH:mm}",11));Rule(card);
            var details=Row();card.AddView(details);
            var evidence=host is null?null:p.PublicationFor(c.Sha,ServerTargetIdentity.Fingerprint(host));
            var status=evidence is null?"نامشخص":Label(evidence.State);
            var statusButton=Button(status,()=>ConfirmCompare(c));
            statusButton.Background=Shape(PublicationColor(evidence?.State??DirectPublicationState.Unknown),12);
            statusButton.SetTextColor(Color.White);
            var statusParams=new LinearLayout.LayoutParams(0,Dp(44),1);statusParams.SetMargins(Dp(3),0,Dp(3),0);details.AddView(statusButton,statusParams);
            var countLabel=_files.TryGetValue(c.Sha,out var list)?$"نمایش {list.Files.Count} فایل":"نمایش فایل‌ها";
            var filesParams=new LinearLayout.LayoutParams(0,Dp(44),1);filesParams.SetMargins(Dp(3),0,Dp(3),0);details.AddView(Button(countLabel,()=>_=RunAsync("خواندن فایل‌های کامیت",ct=>FilesAsync(c,ct),false)),filesParams);
        }
        if(_historyHasMore)AddButton(_body,$"کامیت‌های قدیمی‌تر ({_commits.Count} دریافت شده)",()=>_=RunAsync("خواندن صفحه بعدی تاریخچه گیت",LoadOlderHistoryAsync));
        else if(_historyPage>=DirectCommitHistory.MaxPages)_body.AddView(Text("حداکثر ۶۰۰ کامیت از نسخه دریافت‌شده نمایش داده شده‌اند.",12,true));
        else if(_commits.Count>0)_body.AddView(Text($"پایان تاریخچه · {_commits.Count} کامیت",12,true));
        ProjectFooter();
    }
    private void ProjectFooter()
    {
        _bottom.RemoveAllViews();_bottom.AddView(Heading($"{_selected.Count} کامیت انتخاب‌شده",12));
        bool can=_selected.Count is >0 and <=DirectCommitHistory.MaxSelected&&_servers.Any(x=>x.Id==_project?.ProfileId)&&_project?.PulledHead is not null;
        var actions=Row();_bottom.AddView(actions);
        var choose=Button("انتخاب فایل‌ها",()=>_=RunAsync("آماده‌سازی فایل‌های انتخابی",ct=>UploadAsync(ct,true)));
        choose.Enabled=can;actions.AddView(choose,new LinearLayout.LayoutParams(0,Dp(46),1));
        var button=Button("↑  آپلود همه",()=>_=RunAsync("آماده‌سازی فایل‌های انتخابی",ct=>UploadAsync(ct,false)),true);
        button.Enabled=can;actions.AddView(button,new LinearLayout.LayoutParams(0,Dp(46),1));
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
        var p=_project!;var page=await Git().GetCommitPageAsync(p.Repository,p.FetchedHead!,1,ct);
        var commits=DirectCommitHistory.Append(p.FetchedHead!,[],page);
        _project=p.WithPulled();await _workspace.SaveAsync(_project,ct);_commits=commits;_historyPage=1;_historyHasMore=page.HasMore;_selected.Clear();_files.Clear();_checks.Clear();_aheadCount=0;await ReloadAsync(ct);await LoadFileCountsAsync(ct);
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
    private async Task LoadFirstHistoryAsync(DirectProject project,CancellationToken ct)
    {
        if(project.PulledHead is null)return;
        var page=await Git().GetCommitPageAsync(project.Repository,project.PulledHead,1,ct);
        _commits=DirectCommitHistory.Append(project.PulledHead,[],page);_historyPage=1;_historyHasMore=page.HasMore;
    }
    private async Task LoadOlderHistoryAsync(CancellationToken ct)
    {
        var p=_project!;
        if(!_historyHasMore||p.PulledHead is null||_historyPage>=DirectCommitHistory.MaxPages)return;
        _restoreScrollY=_scroll.ScrollY;
        var page=await Git().GetCommitPageAsync(p.Repository,p.PulledHead,_historyPage+1,ct);
        if(page.Number!=_historyPage+1)throw new InvalidOperationException("صفحه تاریخچه نامعتبر است.");
        _commits=DirectCommitHistory.Append(p.PulledHead,_commits,page);_historyPage=page.Number;_historyHasMore=page.HasMore;
        await LoadFileCountsAsync(ct,page.Commits);
    }
    private async Task LoadFileCountsAsync(CancellationToken ct,IReadOnlyList<DirectGitHubCommit>? batch=null)
    {
        var p=_project!;var git=Git();
        var rows=(batch??_commits).Where(c=>!_files.ContainsKey(c.Sha)).Take(10).ToArray();
        for(int i=0;i<rows.Length;i++)
        {
            ct.ThrowIfCancellationRequested();
            Progress($"خواندن فهرست فایل‌ها {i+1} از {rows.Length}",100*i/Math.Max(1,rows.Length));
            try{var commit=rows[i];_files[commit.Sha]=await git.GetCommitFilesAsync(p.Repository,commit.Sha,ct);}
            catch(global::System.OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch{break;} // file details can be retried on demand
        }
    }
    private async Task FilesAsync(DirectGitHubCommit c,CancellationToken ct)
    {
        if(!_files.TryGetValue(c.Sha,out var details))_files[c.Sha]=details=await Git().GetCommitFilesAsync(_project!.Repository,c.Sha,ct);
        using var message=new SpannableStringBuilder();
        foreach(var file in details.Files)
        {
            var line=FileLine(file.Path,file.Status,file.PreviousPath is null?null:"← "+file.PreviousPath);
            message.Append(line);message.Append("\n\n");
        }
        if(!details.IsComplete)message.Append("فهرست کامل نیست.");
        new AlertDialog.Builder(this,_dark?global::Android.Resource.Style.ThemeMaterialDialogAlert:global::Android.Resource.Style.ThemeMaterialLightDialogAlert).SetTitle($"{details.Files.Count} فایل · {Short(c.Sha)}").SetMessage(message).SetPositiveButton("بستن",(_,_)=>{}).Show();
    }
    private SpannableString FileLine(string path,string change,string? extra=null)
    {
        var visual=DirectFilePresentation.Describe(path,change);
        var badge=" "+visual.TypeBadge+" ";
        var prefix=badge+"  \u2066";
        var text=prefix+path+"\u2069  · "+visual.ChangeLabel+(extra is null?"":"\n"+extra);
        var span=new SpannableString(text);
        const SpanTypes flags=SpanTypes.ExclusiveExclusive;
        span.SetSpan(new global::Android.Text.Style.BackgroundColorSpan(Color.ParseColor(visual.TypeColor)),0,badge.Length,flags);
        span.SetSpan(new global::Android.Text.Style.ForegroundColorSpan(Color.White),0,badge.Length,flags);
        span.SetSpan(new global::Android.Text.Style.StyleSpan(global::Android.Graphics.TypefaceStyle.Bold),0,badge.Length,flags);
        span.SetSpan(new global::Android.Text.Style.ForegroundColorSpan(Color.ParseColor(_dark?visual.DarkChangeColor:visual.LightChangeColor)),prefix.Length,prefix.Length+path.Length,flags);
        return span;
    }
    private static string Label(DirectPublicationState state)=>state switch{DirectPublicationState.Published=>"منتشر شده",DirectPublicationState.Partial=>"ناقص",DirectPublicationState.NotPublished=>"منتشر نشده",_=>"نامشخص"};
    private void ConfirmCompare(DirectGitHubCommit c)
    {
        DialogBuilder().SetTitle("بررسی وضعیت هاست").SetMessage("آیا می‌خواهید فایل‌های این کامیت با سرور بررسی شوند؟")
            .SetPositiveButton("بله",(_,_)=>_=RunAsync("مقایسه فایل‌ها",async ct=>{
                var p=_project!;var progress=new Progress<(int Completed,int Total)>(x=>Progress($"بررسی فایل {x.Completed} از {x.Total}",x.Total==0?0:100*x.Completed/x.Total));
                var host=_servers.FirstOrDefault(x=>x.Id==p.ProfileId)??throw new InvalidOperationException("ابتدا هاست پروژه را تنظیم کنید.");
                DirectPublicationResult result;
                try{result=await Deploy().CompareCommitAsync(p.Repository,p.Branch,p.PulledHead!,c.Sha,p.ProfileId,ct,progress);}
                catch(global::System.OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                catch{
                    result=new(DirectPublicationState.Unknown,0,0,0,1,ServerTargetIdentity.Fingerprint(host),DateTimeOffset.UtcNow);
                    _project=p.WithPublication(c.Sha,result);await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);throw;
                }
                _checks[c.Sha]=result;_project=p.WithPublication(c.Sha,result);await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);Result($"{Label(result.State)} · {result.Matched} مطابق · {result.Different} متفاوت · {result.Skipped} خارج از انتقال");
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
        var chosen=new bool[eligible.Length];
        var labels=eligible.Select(row=>(Java.Lang.ICharSequence)FileLine(row.Path,row.Change,"→ "+row.RemotePath)).ToArray();
        var tcs=new TaskCompletionSource<string[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg=ct.Register(()=>tcs.TrySetCanceled(ct));
        var dialog=new AlertDialog.Builder(this,_dark?global::Android.Resource.Style.ThemeMaterialDialogAlert:global::Android.Resource.Style.ThemeMaterialLightDialogAlert).SetTitle($"انتخاب فایل • {plan.TargetLabel}")
            .SetMultiChoiceItems(labels,chosen,(_,e)=>chosen[e.Which]=e.IsChecked)
            .SetPositiveButton("آپلود انتخاب‌ها",(_,_)=>tcs.TrySetResult(eligible.Where((_,index)=>chosen[index]).Select(row=>row.Path).ToArray()))
            .SetNegativeButton("انصراف",(_,_)=>tcs.TrySetResult(null)).Create();
        dialog!.CancelEvent+=(_,_)=>tcs.TrySetResult(null);dialog.Show();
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
        // Successful files are exact, verified immutable blobs; derive evidence only for covered paths.
        // Old comparison evidence may be stale after uploads, even for an unselected commit.
        _project=p with {Publications=null};
        var rows=plan.Rows.ToDictionary(r=>r.Path,StringComparer.Ordinal);
        var successful=result.Items.Where(i=>i.Status==DeploymentItemStatus.Succeeded&&i.Operation.Kind==DeploymentOperationKind.Upload)
            .Select(i=>i.Operation.LocalPath).ToHashSet(StringComparer.Ordinal);
        foreach(var sha in _selected)
        {
            if(!_files.TryGetValue(sha,out var details)||!details.IsComplete)continue;
            int match=0,different=0,skip=0,unknown=0;
            foreach(var file in details.Files)
            {
                if(file.Status=="removed"){skip++;continue;}
                if(!rows.TryGetValue(file.Path,out var row)){unknown++;continue;}
                if(row.SkipReason is not null){if(row.Change=="removed"||row.Change=="renamed")unknown++;else skip++;continue;}
                if(!successful.Contains(file.Path)||string.IsNullOrEmpty(file.BlobSha)){unknown++;continue;}
                if(string.Equals(file.BlobSha,row.BlobSha,StringComparison.OrdinalIgnoreCase))match++;else different++;
            }
            var evidence=unknown>0||match+different==0?DirectPublicationState.Unknown:match==0?DirectPublicationState.NotPublished:different==0?DirectPublicationState.Published:DirectPublicationState.Partial;
            _project=_project.WithPublication(sha,new(evidence,match,different,skip,unknown,plan.TargetFingerprint,DateTimeOffset.UtcNow));
        }
        await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);
        _checks.Clear();_selected.Clear();
        Result($"{result.UploadedCount} فایل منتقل شد؛ {result.SkippedCount} رد شد؛ {result.Items.Count(i=>i.Status==DeploymentItemStatus.Failed)} خطا. جزئیات در تاریخچه.");
    }
    private async Task HistoryAsync(CancellationToken ct)
    {
        var list=await _history.LoadAsync(ct);_body.RemoveAllViews();_body.AddView(Heading("تاریخچه انتقال‌ها",20));_body.AddView(Text("سوابق انتشار و دلیل رد شدن فایل‌ها را ببینید.",12,true));
        var rows=list.Where(x=>_project is null||x.RepositoryPath=="github:"+_project.Repository&&x.ServerProfileId==_project.ProfileId).OrderByDescending(x=>x.StartedAt);
        if(!rows.Any()){var empty=Box(_body);empty.AddView(Heading("هنوز انتقالی ثبت نشده",15));empty.AddView(Text("پس از اولین آپلود، نتیجه اینجا نمایش داده می‌شود.",12,true));}
        foreach(var item in rows)
        {
            var card=Box(_body);card.AddView(Heading(item.ServerDisplayName,16));card.AddView(Text($"{item.StartedAt.ToLocalTime():yyyy/MM/dd HH:mm} · {item.Branch}",12,true));
            card.AddView(Text($"{item.UploadedCount} منتقل · {item.SkippedCount} رد · {item.FailedCount} خطا",14));
            if(item.SelectedCommitShas is not null)card.AddView(Text(string.Join(" · ",item.SelectedCommitShas.Select(Short)),12,true));
            AddButton(card,"جزئیات انتقال",()=>DialogBuilder().SetTitle("جزئیات انتقال").SetMessage(string.Join("\n\n",item.Items.Select(i=>$"{i.Operation.LocalPath}\n{i.Status} · {i.Operation.RemotePath} {i.Error??i.Operation.SkipReason}"))).SetPositiveButton("بستن",(_,_)=>{}).Show());
        }
    }

    private EditText Field(LinearLayout parent,string label,string value="",bool secret=false,bool multi=false)
    {
        var caption=Text(label,12,true);caption.SetPadding(Dp(2),Dp(8),Dp(2),Dp(4));parent.AddView(caption);
        var field=new EditText(this){Text=value,TextSize=13,SaveEnabled=!secret,Id=View.GenerateViewId()};caption.LabelFor=field.Id;field.SetTextColor(Ink);field.SetHintTextColor(Muted);
        field.SetPadding(Dp(9),Dp(6),Dp(9),Dp(6));field.Background=Bordered(Bg,9);
        if(secret){field.InputType=InputTypes.ClassText|InputTypes.TextVariationPassword;field.SetSingleLine(true);}else if(multi){field.InputType=InputTypes.ClassText|InputTypes.TextFlagMultiLine;field.SetMinLines(3);}else field.SetSingleLine(true);
        if(secret||label.Contains("GitHub")||label.Contains("پورت")||label.Contains("هاست")||label.Contains("شاخه")||label.Contains("نگاشت")||multi)
        {field.TextDirection=TextDirection.Ltr;field.Gravity=GravityFlags.Left|GravityFlags.CenterVertical;}
        field.Typeface=Font();
        parent.AddView(field,new LinearLayout.LayoutParams(-1,multi?-2:Dp(44)));return field;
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
        Tab("GitHub","git",()=>{if(_tab!="git"){_tab="git";Render();}});
        Tab("هاست و مسیرها","host",()=>{if(_project is null){Notice("ابتدا اطلاعات پروژه را ذخیره کنید.",true);return;}if(_tab!="host"){_tab="host";Render();}});
        if(_tab=="host"&&_project is not null)HostSettings();else GitSettings();
    }
    private void GitSettings()
    {
        var p=_project;var c=Box(_body);c.AddView(Heading("اتصال به GitHub",15));var name=Field(c,"نام پروژه *",p?.Name??"");name.Hint="مثلاً بهار ادب";var repo=Field(c,"مخزن GitHub (owner/repo) *",p?.Repository??"");repo.Hint="owner/repo";
        var user=Field(c,"نام کاربری GitHub *",p?.GitHubUser??"");user.Hint="username";var branch=Field(c,"شاخه پیش‌فرض *",p?.Branch??"main");var token=Field(c,"توکن شخصی (PAT)",secret:true);
        token.Hint=p is null?"توکن فقط‌خواندنی":"خالی: حفظ توکن ذخیره‌شده";
        c.AddView(Text("توکن در Android Keystore رمزگذاری می‌شود؛ دسترسی Contents: Read-only کافی است.",12,true));
        var options=Box(_body);options.AddView(Heading("تنظیمات انتشار",15));
        var preview=new Switch(this){Text="پیش‌نمایش پیش از آپلود",Checked=p?.PreviewBeforeUpload??false};preview.SetTextColor(Ink);preview.Typeface=Font();preview.ThumbTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);preview.SetMinHeight(Dp(44));options.AddView(preview);
        Rule(options);
        var exclusions=Field(options,"مسیرهای مستثنا • هر خط یک فایل یا پوشه",string.Join("\n",p?.ExcludedPaths??[]),multi:true);
        exclusions.Hint="tests\ndocs";
        options.AddView(Text("مسیرهای مستثنا منتقل نمی‌شوند؛ در وضعیت انتشار هم محاسبه نمی‌شوند.",11,true));
        options.AddView(Text("فایل‌های .env و .git همیشه محافظت می‌شوند.",11,true));
        AddButton(_bottom,"ذخیره تنظیمات",()=>_=RunAsync("ذخیره پروژه",async ct=>{
            var next=p is null?DirectProject.Create(name.Text??"",repo.Text??"",branch.Text??"","unconfigured",user.Text??""):
                (p with{Name=(name.Text??"").Trim(),Repository=(repo.Text??"").Trim(),GitHubUser=(user.Text??"").Trim(),PreviewBeforeUpload=preview.Checked}).SwitchBranch(branch.Text??"");
            if(p is not null&&next.Repository!=p.Repository)next=next with{FetchedHead=null,PulledHead=null,FetchedAheadCount=null,Publications=null};
            next=(next with{PreviewBeforeUpload=preview.Checked}).WithExcludedPaths((exclusions.Text??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
            var store=AndroidAccessTokenStoreFactory.CreateForProjectGitHub(this,next.Id);var secret=token.Text;
            if(!string.IsNullOrEmpty(secret))await store.SaveAccessTokenAsync(secret,ct);
            else if(await store.GetAccessTokenAsync(ct) is null)throw new ArgumentException("توکن گیت‌هاب را وارد کنید.");
            await _workspace.SaveAsync(next,ct);token.Text="";_project=next;await ReloadAsync(ct);ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();_tab="host";
            Result("تنظیمات GitHub ذخیره شد؛ مقصد هاست را تنظیم کنید.");
        }),true);
    }
    private void HostSettings()
    {
        var project=_project!;var profile=_servers.FirstOrDefault(x=>x.Id==project.ProfileId);var c=Box(_body);c.AddView(Heading("اتصال به هاست",15));
        var name=Field(c,"عنوان سرور",profile?.DisplayName??project.Name);var host=Field(c,"آدرس هاست",profile?.Host??"");
        c.AddView(Text("پروتکل",13,true));string[] protocols=["FTPS","FTP","SFTP / SSH"];
        int selectedProtocol=profile?.Transport switch{ServerTransportKind.Ftp=>1,ServerTransportKind.Sftp=>2,_=>0};
        Button? protocolButton=null;EditText? port=null;
        protocolButton=Button(protocols[selectedProtocol],()=>DialogBuilder().SetTitle("پروتکل اتصال").SetItems(protocols,(_,e)=>{
            selectedProtocol=e.Which;protocolButton!.Text=protocols[selectedProtocol];if(port is not null)port.Text=selectedProtocol==2?"22":"21";
        }).Show());
        c.AddView(protocolButton,new LinearLayout.LayoutParams(-1,Dp(44)));
        port=Field(c,"پورت",(profile?.Port??21).ToString());var user=Field(c,"نام کاربری",profile?.Username??"");
        var password=Field(c,"رمز عبور / رمز کلید SSH",secret:true);password.Hint="خالی: حفظ رمز ذخیره‌شده در همان حساب";
        var fingerprint=Field(c,"اثر انگشت SHA256 میزبان SSH (از مدیر سرور)");
        fingerprint.Hint="SHA256:…";
        _keyLabel=Text(_pendingKey is null?"کلید خصوصی: انتخاب نشده / قبلی":"کلید انتخاب شد",12,true);c.AddView(_keyLabel);
        AddButton(c,"انتخاب فایل PPK / OpenSSH",PickKey);
        var plain=new CheckBox(this){Text="FTP بدون TLS را آگاهانه می‌پذیرم"};plain.SetTextColor(Ink);plain.Typeface=Font();plain.ButtonTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);c.AddView(plain);
        
        var mappingCard=Box(_body);mappingCard.AddView(Heading("مسیرهای انتشار",15));var root=Field(mappingCard,"ریشه اتصال",profile?.RemoteRoot??"/");
        var mappings=Field(mappingCard,"نگاشت‌ها؛ هر خط پوشه => مقصد",profile?.PathMappings is null?"":string.Join("\n",profile.PathMappings.Select(m=>$"{m.LocalPrefix} => {m.RemoteDirectory}")),multi:true);
        mappings.Hint="app => /core/app\npublic => /public_html";
        AddButton(mappingCard,"+ افزودن مسیر",()=>{
            var form=Column();var source=Field(form,"پوشه پروژه");var target=Field(form,"مسیر هاست");
            DialogBuilder().SetTitle("نگاشت پوشه").SetView(form).SetPositiveButton("افزودن",(_,_)=>mappings.Text=(mappings.Text??"").TrimEnd()+"\n"+source.Text+" => "+target.Text).SetNegativeButton("انصراف",(_,_)=>{}).Show();
        });
        if(profile is not null)AddButton(c,"تست اتصال ذخیره‌شده",()=>_=RunAsync("در حال تست اتصال",async ct=>{await _transport.ListAsync(profile,profile.RemoteRoot,ct);Result("اتصال و دسترسی مسیر تأیید شد.");},false));
        AddButton(_bottom,"ذخیره تنظیمات هاست",()=>_=RunAsync("ذخیره مقصد",async ct=>{
            var transport=selectedProtocol switch{1=>ServerTransportKind.Ftp,2=>ServerTransportKind.Sftp,_=>ServerTransportKind.Ftps};
            if(!int.TryParse(port.Text,out var number))throw new ArgumentException("پورت معتبر نیست.");
            if(string.IsNullOrWhiteSpace(mappings.Text))throw new ArgumentException("حداقل یک نگاشت مسیر تعریف کنید. برای کل مخزن از . استفاده کنید.");
            var draft=new DirectServerDraft(profile?.Id,name.Text??"",host.Text??"",number,user.Text??"",root.Text??"/",mappings.Text??"",transport);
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
                var reference="android-ssh:"+Guid.NewGuid().ToString("N");await _sshSecrets.SaveAsync(reference,creds,ct);
                try{
                    saved=ServerProfilePolicy.Create(profile?.Id??Guid.NewGuid().ToString("N"),draft.DisplayName,draft.Host,number,draft.Username,draft.RemoteRoot,reference,transport,DeploymentPathMappings.Parse(draft.Mappings,draft.RemoteRoot));
                    await _profiles.UpsertAsync(saved,ct);
                }catch{await _sshSecrets.ClearAsync(reference,CancellationToken.None);throw;}
                if(profile?.Transport==ServerTransportKind.Sftp)await _sshSecrets.ClearAsync(profile.KeyReference,CancellationToken.None);
            }
            else {
                // A protocol change receives a new profile and secret to avoid treating an SSH reference as an FTP password.
                if(profile is not null&&profile.Transport==ServerTransportKind.Sftp)draft=draft with{Id=null};
                saved=await new DirectServerProfiles(_profiles,_ftpSecrets,_transport).SaveAsync(draft,pwd,plain.Checked,ct);
            }
            if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;}
            _project=project with{ProfileId=saved.Id,Publications=null};await _workspace.SaveAsync(_project,ct);password.Text="";await ReloadAsync(ct);_checks.Clear();_page="project";Result("هاست و مسیرها ذخیره شدند.");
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

