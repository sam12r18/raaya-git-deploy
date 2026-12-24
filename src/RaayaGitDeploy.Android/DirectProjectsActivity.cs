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
    private const int KeyPicker=201;
    private string PrivatePath=>FilesDir?.AbsolutePath??throw new InvalidOperationException("Private storage unavailable.");
    private string CachePath=>CacheDir?.AbsolutePath??throw new InvalidOperationException("Cache unavailable.");
    private ISharedPreferences Preferences=>GetSharedPreferences("raaya_projects_ui",FileCreationMode.Private)!;
    private Color Bg=>Color.ParseColor(_dark?"#0d1421":"#edf2f7");
    private Color Card=>Color.ParseColor(_dark?"#152237":"#ffffff");
    private Color Ink=>Color.ParseColor(_dark?"#e9f1fb":"#172437");
    private Color Muted=>Color.ParseColor(_dark?"#9cacc4":"#52647a");
    private Color Accent=>Color.ParseColor(_dark?"#72e2cd":"#066b59");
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
        Window?.SetStatusBarColor(Bg);Window?.SetNavigationBarColor(Bg);
    }
    private LinearLayout Column()=>new(this){Orientation=Orientation.Vertical,LayoutDirection=global::Android.Views.LayoutDirection.Rtl};
    private LinearLayout Row(){var row=new LinearLayout(this){Orientation=Orientation.Horizontal,LayoutDirection=global::Android.Views.LayoutDirection.Rtl};row.SetGravity(GravityFlags.CenterVertical);return row;}
    private TextView Text(string text,float size=14,bool muted=false)
    {
        var v=new TextView(this){Text=text,TextSize=size};v.SetTextColor(muted?Muted:Ink);v.SetPadding(Dp(3),Dp(3),Dp(3),Dp(3));return v;
    }
    private global::Android.Graphics.Drawables.GradientDrawable Shape(Color fill,int radius=14)
    {
        var shape=new global::Android.Graphics.Drawables.GradientDrawable();shape.SetColor(fill);shape.SetCornerRadius(Dp(radius));return shape;
    }
    private global::Android.Graphics.Drawables.GradientDrawable CommitCardShape(bool selected)
    {
        var fill=Shape(Card);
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
        var card=Column();card.Background=Shape(Card);card.SetPadding(Dp(12),Dp(11),Dp(12),Dp(11));
        var lp=new LinearLayout.LayoutParams(-1,-2);lp.SetMargins(0,Dp(5),0,Dp(7));parent.AddView(card,lp);return card;
    }
    private Button Button(string label,Action action,bool primary=false)
    {
        var b=new Button(this){Text=label,TextSize=13};b.SetMinHeight(Dp(44));b.SetAllCaps(false);
        b.SetTextColor(primary?(_dark?Color.ParseColor("#072c25"):Color.White):Ink);
        b.Background=Shape(primary?Accent:Card,12);b.SetPadding(Dp(7),Dp(6),Dp(7),Dp(6));
        b.Click+=(_,_)=>{if(!_busy)action();};return b;
    }
    private void AddButton(LinearLayout layout,string label,Action action,bool primary=false)
    {
        var b=Button(label,action,primary);var lp=new LinearLayout.LayoutParams(-1,Dp(49));lp.SetMargins(0,Dp(5),0,Dp(5));layout.AddView(b,lp);
    }

    private void Render()
    {
        if(_life.IsCancellationRequested)return;
        _root=Column();_root.SetFitsSystemWindows(true);_root.SetBackgroundColor(Bg);_header=Row();_header.SetPadding(Dp(12),Dp(7),Dp(12),Dp(7));_root.AddView(_header,new LinearLayout.LayoutParams(-1,Dp(62)));
        if(_page!="home")_header.AddView(Button("‹",Back),new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        else
        {
            var brand=new ImageView(this); brand.SetImageResource(Resource.Drawable.brand_mark);
            brand.ContentDescription="رایا گیت دیپلوی";
            _header.AddView(brand,new LinearLayout.LayoutParams(Dp(40),Dp(40)));
        }
        var title=Text(_page switch{"home"=>"رایا گیت دیپلوی","settings"=>"تنظیمات پروژه","history"=>"تاریخچه انتقال‌ها",_=>_project?.Name??"پروژه"},19);
        _header.AddView(title,new LinearLayout.LayoutParams(0,-2,1));
        _header.AddView(Button("☰",Menu),new LinearLayout.LayoutParams(Dp(44),Dp(44)));
        _progress=new ProgressBar(this,null,global::Android.Resource.Attribute.ProgressBarStyleHorizontal){Max=100,Indeterminate=true,Visibility=ViewStates.Gone};
        _progress.ProgressTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
        _progress.IndeterminateTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
        _root.AddView(_progress,new LinearLayout.LayoutParams(-1,Dp(4)));
        _progressCaption=Text("",12,true);_progressCaption.Visibility=ViewStates.Gone;_root.AddView(_progressCaption);
        _notice=Row();_notice.SetPadding(Dp(10),0,Dp(10),0);_notice.Visibility=ViewStates.Gone;_root.AddView(_notice);
        _scroll=new ScrollView(this){FillViewport=true};_body=Column();_body.SetPadding(Dp(15),Dp(8),Dp(15),Dp(12));_scroll.AddView(_body);
        _root.AddView(_scroll,new LinearLayout.LayoutParams(-1,0,1));
        _bottom=Column();_bottom.SetPadding(Dp(15),Dp(5),Dp(15),Dp(10));_root.AddView(_bottom);
        SetContentView(_root);
        if(_page=="home")Home();else if(_page=="project")Project();else if(_page=="settings")Settings();else _body.AddView(Text("در حال خواندن تاریخچه…",14,true));
        if(_restoreScrollY is int position){_restoreScrollY=null;var scroll=_scroll;scroll.Post(()=>scroll.ScrollTo(0,position));}
    }
    private void Show(string page){_page=page;if(page=="home")_project=null;Render();}
    private void Back(){if(_busy)return;if(_pendingKey is not null){Array.Clear(_pendingKey);_pendingKey=null;} Show(_page=="settings"&&_project is not null?"project":"home");}
    public override void OnBackPressed(){if(!_busy){if(_page=="home")base.OnBackPressed();else Back();}}
    private void Menu()
    {
        var options=_project is null?new[]{"پروژه‌ها","تاریخچه انتقال‌ها","تم برنامه"}:
            new[]{"پروژه‌ها","تاریخچه انتقال‌ها","تنظیمات همین پروژه","تم برنامه"};
        new AlertDialog.Builder(this).SetItems(options,(_,e)=>{
            var choice=options[e.Which];
            if(choice=="پروژه‌ها")Show("home");
            else if(choice=="تنظیمات همین پروژه"){_tab="git";Show("settings");}
            else if(choice=="تم برنامه")ThemeDialog();
            else {_page="history";Render();_=RunAsync("دریافت تاریخچه",HistoryAsync,false);}
        }).Show();
    }
    private void ThemeDialog()
    {
        string[] labels=["مطابق گوشی","روشن","تیره"], values=["system","light","dark"];
        new AlertDialog.Builder(this).SetTitle("تم برنامه").SetSingleChoiceItems(labels,Array.IndexOf(values,_theme),(_,e)=>{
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
        catch(ArgumentException ex){failure=ex.Message;}
        catch(InvalidOperationException ex){failure=ex.Message;}
        catch(Exception){failure="عملیات انجام نشد. اتصال، دسترسی و تنظیمات پروژه را بررسی کنید.";}
        finally{_busy=false;if(!_life.IsCancellationRequested){if(rerender)Render();_progress.Visibility=ViewStates.Gone;_progressCaption.Visibility=ViewStates.Gone;if(failure is not null){_queuedNotice=null;Notice(failure,true);}else if(_queuedNotice is not null){var message=_queuedNotice;_queuedNotice=null;Notice(message);}}}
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
        var message=Text(text,13); if(error)message.SetTextColor(Color.White);
        _notice.AddView(message,new LinearLayout.LayoutParams(0,-2,1));var close=Button("×",()=>_notice.Visibility=ViewStates.Gone);
        // Dismiss also while a different operation is running.
        close.Click+=(_,_)=>_notice.Visibility=ViewStates.Gone;
        _notice.AddView(close,new LinearLayout.LayoutParams(Dp(40),Dp(40)));_notice.Visibility=ViewStates.Visible;
        var id=++_noticeId;_handler.PostDelayed(()=>{if(id==_noticeId&&!_life.IsCancellationRequested)_notice.Visibility=ViewStates.Gone;},10000);
    }
    private async Task ReloadAsync(CancellationToken ct)
    {
        _projects=await _workspace.LoadAsync(ct);_servers=await _profiles.LoadAsync(ct);
    }
    private void Home()
    {
        _body.AddView(Text("پروژه‌های من",25));
        _body.AddView(Text("پروژه را انتخاب کنید و تغییرات جدید را منتشر کنید.",13,true));
        foreach(var project in _projects)
        {
            var c=Box(_body);
            c.AddView(Text(project.Name,19));c.AddView(Text(project.Repository,12,true));
            var host=_servers.FirstOrDefault(x=>x.Id==project.ProfileId);
            c.AddView(Text($"شاخه: {project.Branch}   •   {(host is null?"هاست تنظیم نشده":host.DisplayName+" · "+host.Transport)}",12,true));
            c.AddView(Text(project.FetchedAheadCount is int ahead && ahead>0?$"{ahead} کامیت جدید":project.FetchedHead is not null&&project.FetchedHead!=project.PulledHead?"تغییرات دریافت‌نشده":project.PulledHead is null?"هنوز دریافت نشده":"گیت: "+Short(project.PulledHead),12,true));
            c.Clickable=true;c.Click+=(_,_)=>{if(!_busy)Open(project);};AddButton(c,"ورود به پروژه",()=>Open(project));
        }
        if(_projects.Count==0)_body.AddView(Text("هنوز پروژه‌ای ندارید.",15,true));
        AddButton(_bottom,"+ افزودن پروژه",()=>{_project=null;_tab="git";Show("settings");},true);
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
        var context=Box(_body);context.AddView(Text(p.Repository,13,true));
        context.AddView(Text($"{p.Branch}   •   HEAD {Short(p.PulledHead)}",15));
        context.AddView(Text(host is null?"مقصد تنظیم نشده":$"مقصد ذخیره شده • {host.DisplayName} · {host.Transport}",12,true));
        var toolbar=Row();_body.AddView(toolbar);
        foreach(var (label,action) in new (string,Action)[]{("Fetch",()=>_=RunAsync("دریافت شاخه‌ها و کامیت‌های جدید",FetchAsync)),("Pull",()=>_=RunAsync("دریافت نسخه انتخابی گیت",PullAsync)),("Switch",()=>_=RunAsync("خواندن شاخه‌ها",SwitchAsync,false))})
        {var lp=new LinearLayout.LayoutParams(0,Dp(48),1);lp.SetMargins(Dp(2),0,Dp(2),0);toolbar.AddView(Button(label,action),lp);}
        _body.AddView(Text(_aheadCount is int count?$"تاریخچه کامیت‌ها · {count} کامیت جدید":"تاریخچه کامیت‌ها",20));
        if(p.FetchedHead is not null&&p.FetchedHead!=p.PulledHead)_body.AddView(Text("نسخه جدید دریافت شده؛ Pull را بزنید.",12,true));
        if(_commits.Count==0)_body.AddView(Text("برای مشاهده کامیت‌ها Fetch و سپس Pull را بزنید.",14,true));
        else AddButton(_body,_selected.Count>0?"لغو انتخاب کامیت‌ها":_commits.Count<=DirectCommitHistory.MaxSelected?"انتخاب همه کامیت‌های نمایش‌داده‌شده":"انتخاب ۳۰ کامیت آخر",()=>{
            if(_selected.Count>0)_selected.Clear();else foreach(var c in _commits.Take(DirectCommitHistory.MaxSelected))_selected.Add(c.Sha);Render();});
        foreach(var c in _commits)
        {
            var card=Box(_body);card.Background=CommitCardShape(_selected.Contains(c.Sha));var top=Row();card.AddView(top);var check=new CheckBox(this){Checked=_selected.Contains(c.Sha)};check.ButtonTintList=global::Android.Content.Res.ColorStateList.ValueOf(Accent);
            top.AddView(check);var caption=Text("●  "+c.Subject,15);top.AddView(caption,new LinearLayout.LayoutParams(0,-2,1));
            check.CheckedChange+=(_,_)=>{
                if(check.Checked&&_selected.Count>=DirectCommitHistory.MaxSelected&&!_selected.Contains(c.Sha))
                {check.Checked=false;Notice("در هر آپلود حداکثر ۳۰ کامیت قابل انتخاب است.",true);return;}
                if(check.Checked)_selected.Add(c.Sha);else _selected.Remove(c.Sha);card.Background=CommitCardShape(check.Checked);ProjectFooter();};
            card.AddView(Text($"{Short(c.Sha)}  ·  {c.Author}  ·  {c.AuthoredAt?.ToLocalTime():MM/dd HH:mm}",11,true));
            var details=Row();card.AddView(details);
            var evidence=host is null?null:p.PublicationFor(c.Sha,ServerTargetIdentity.Fingerprint(host));
            var status=evidence is null?"نامشخص":Label(evidence.State);
            var statusButton=Button(status,()=>ConfirmCompare(c));
            statusButton.Background=Shape(PublicationColor(evidence?.State??DirectPublicationState.Unknown),12);
            statusButton.SetTextColor(Color.White);
            details.AddView(statusButton,new LinearLayout.LayoutParams(0,Dp(42),1));
            var countLabel=_files.TryGetValue(c.Sha,out var list)?$"نمایش {list.Files.Count} فایل":"نمایش فایل‌ها";
            details.AddView(Button(countLabel,()=>_=RunAsync("خواندن فایل‌های کامیت",ct=>FilesAsync(c,ct),false)),new LinearLayout.LayoutParams(0,Dp(42),1));
        }
        if(_historyHasMore)AddButton(_body,$"کامیت‌های قدیمی‌تر ({_commits.Count} دریافت شده)",()=>_=RunAsync("خواندن صفحه بعدی تاریخچه گیت",LoadOlderHistoryAsync));
        else if(_historyPage>=DirectCommitHistory.MaxPages)_body.AddView(Text("حداکثر ۶۰۰ کامیت از نسخه دریافت‌شده نمایش داده شده‌اند.",12,true));
        else if(_commits.Count>0)_body.AddView(Text($"پایان تاریخچه · {_commits.Count} کامیت",12,true));
        ProjectFooter();
    }
    private void ProjectFooter()
    {
        _bottom.RemoveAllViews();_bottom.AddView(Text($"{_selected.Count} کامیت انتخاب‌شده",12,true));
        bool can=_selected.Count is >0 and <=DirectCommitHistory.MaxSelected&&_servers.Any(x=>x.Id==_project?.ProfileId)&&_project?.PulledHead is not null;
        var actions=Row();_bottom.AddView(actions);
        var choose=Button("انتخاب فایل‌ها",()=>_=RunAsync("آماده‌سازی فایل‌های انتخابی",ct=>UploadAsync(ct,true)));
        choose.Enabled=can;actions.AddView(choose,new LinearLayout.LayoutParams(0,Dp(50),1));
        var button=Button("↑  آپلود همه",()=>_=RunAsync("آماده‌سازی فایل‌های انتخابی",ct=>UploadAsync(ct,false)),true);
        button.Enabled=can;actions.AddView(button,new LinearLayout.LayoutParams(0,Dp(50),1));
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
        new AlertDialog.Builder(this).SetTitle("انتخاب شاخه").SetItems(names,(_,e)=>_=RunAsync("تغییر شاخه",async token=>{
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
        new AlertDialog.Builder(this).SetTitle("بررسی وضعیت هاست").SetMessage("آیا می‌خواهید فایل‌های این کامیت با سرور بررسی شوند؟")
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
        var dialog=new AlertDialog.Builder(this).SetTitle(title).SetMessage(message)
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
        var list=await _history.LoadAsync(ct);_body.RemoveAllViews();_body.AddView(Text("تاریخچه انتقال‌ها",22));
        var rows=list.Where(x=>_project is null||x.RepositoryPath=="github:"+_project.Repository&&x.ServerProfileId==_project.ProfileId).OrderByDescending(x=>x.StartedAt);
        foreach(var item in rows)
        {
            var card=Box(_body);card.AddView(Text(item.ServerDisplayName,18));card.AddView(Text($"{item.StartedAt.ToLocalTime():yyyy/MM/dd HH:mm} · {item.Branch}",12,true));
            card.AddView(Text($"{item.UploadedCount} منتقل · {item.SkippedCount} رد · {item.FailedCount} خطا",14));
            if(item.SelectedCommitShas is not null)card.AddView(Text(string.Join(" · ",item.SelectedCommitShas.Select(Short)),12,true));
            AddButton(card,"جزئیات انتقال",()=>new AlertDialog.Builder(this).SetTitle("جزئیات انتقال").SetMessage(string.Join("\n\n",item.Items.Select(i=>$"{i.Operation.LocalPath}\n{i.Status} · {i.Operation.RemotePath} {i.Error??i.Operation.SkipReason}"))).SetPositiveButton("بستن",(_,_)=>{}).Show());
        }
    }

    private EditText Field(LinearLayout parent,string label,string value="",bool secret=false,bool multi=false)
    {
        parent.AddView(Text(label,13,true));var field=new EditText(this){Text=value,TextSize=14,SaveEnabled=!secret};field.SetTextColor(Ink);field.SetHintTextColor(Muted);
        field.SetPadding(Dp(10),Dp(8),Dp(10),Dp(8));field.Background=Shape(Bg,9);
        if(secret){field.InputType=InputTypes.ClassText|InputTypes.TextVariationPassword;field.SetSingleLine(true);}else if(multi){field.InputType=InputTypes.ClassText|InputTypes.TextFlagMultiLine;field.SetMinLines(3);}else field.SetSingleLine(true);
        parent.AddView(field,new LinearLayout.LayoutParams(-1,multi?-2:Dp(47)));return field;
    }
    private void Settings()
    {
        _body.AddView(Text(_project?.Name??"پروژه جدید",24));var tabs=Row();_body.AddView(tabs);
        tabs.AddView(Button("GitHub",()=>{_tab="git";Render();}),new LinearLayout.LayoutParams(0,Dp(46),1));
        tabs.AddView(Button("هاست و مسیرها",()=>{if(_project is null){Notice("ابتدا اطلاعات پروژه را ذخیره کنید.",true);return;}_tab="host";Render();}),new LinearLayout.LayoutParams(0,Dp(46),1));
        if(_tab=="host"&&_project is not null)HostSettings();else GitSettings();
    }
    private void GitSettings()
    {
        var p=_project;var c=Box(_body);var name=Field(c,"نام پروژه",p?.Name??"");var repo=Field(c,"مخزن GitHub (owner/repo)",p?.Repository??"");
        var user=Field(c,"نام کاربری GitHub",p?.GitHubUser??"");var branch=Field(c,"شاخه پیش‌فرض",p?.Branch??"main");var token=Field(c,"توکن شخصی (PAT)",secret:true);
        token.Hint=p is null?"توکن فقط‌خواندنی":"خالی: حفظ توکن ذخیره‌شده";
        c.AddView(Text("توکن در Android Keystore رمزگذاری می‌شود؛ دسترسی Contents: Read-only کافی است.",12,true));
        var preview=new CheckBox(this){Text="پیش‌نمایش پیش از آپلود",Checked=p?.PreviewBeforeUpload??false};preview.SetTextColor(Ink);c.AddView(preview);
        var exclusions=Field(c,"مسیرهای مستثنا • هر خط یک فایل یا پوشه",string.Join("\n",p?.ExcludedPaths??[]),multi:true);
        exclusions.Hint="tests\ndocs";
        c.AddView(Text("مسیرهای مستثنا ارسال و در بررسی وضعیت انتشار محسوب نمی‌شوند؛ دلیل در تاریخچه ثبت می‌شود.",12,true));
        c.AddView(Text("فایل‌های .env و .git همیشه محافظت می‌شوند.",12,true));
        AddButton(_bottom,"ذخیره تنظیمات",()=>_=RunAsync("ذخیره پروژه",async ct=>{
            var next=p is null?DirectProject.Create(name.Text??"",repo.Text??"",branch.Text??"","unconfigured",user.Text??""):
                (p with{Name=(name.Text??"").Trim(),Repository=(repo.Text??"").Trim(),GitHubUser=(user.Text??"").Trim(),PreviewBeforeUpload=preview.Checked}).SwitchBranch(branch.Text??"");
            if(p is not null&&next.Repository!=p.Repository)next=next with{FetchedHead=null,PulledHead=null,FetchedAheadCount=null,Publications=null};
            next=(next with{PreviewBeforeUpload=preview.Checked}).WithExcludedPaths((exclusions.Text??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
            var store=AndroidAccessTokenStoreFactory.CreateForProjectGitHub(this,next.Id);var secret=token.Text;token.Text="";
            if(!string.IsNullOrEmpty(secret))await store.SaveAccessTokenAsync(secret,ct);
            else if(await store.GetAccessTokenAsync(ct) is null)throw new ArgumentException("توکن گیت‌هاب را وارد کنید.");
            await _workspace.SaveAsync(next,ct);_project=next;await ReloadAsync(ct);ResetCommitHistory();_selected.Clear();_files.Clear();_checks.Clear();_tab="host";
            Result("تنظیمات GitHub ذخیره شد؛ مقصد هاست را تنظیم کنید.");
        }),true);
    }
    private void HostSettings()
    {
        var project=_project!;var profile=_servers.FirstOrDefault(x=>x.Id==project.ProfileId);var c=Box(_body);
        var name=Field(c,"عنوان سرور",profile?.DisplayName??project.Name);var host=Field(c,"آدرس هاست",profile?.Host??"");
        c.AddView(Text("پروتکل",13,true));string[] protocols=["FTPS","FTP","SFTP / SSH"];
        int selectedProtocol=profile?.Transport switch{ServerTransportKind.Ftp=>1,ServerTransportKind.Sftp=>2,_=>0};
        Button? protocolButton=null;EditText? port=null;
        protocolButton=Button(protocols[selectedProtocol],()=>new AlertDialog.Builder(this).SetTitle("پروتکل اتصال").SetItems(protocols,(_,e)=>{
            selectedProtocol=e.Which;protocolButton!.Text=protocols[selectedProtocol];if(port is not null)port.Text=selectedProtocol==2?"22":"21";
        }).Show());
        c.AddView(protocolButton,new LinearLayout.LayoutParams(-1,Dp(44)));
        port=Field(c,"پورت",(profile?.Port??21).ToString());var user=Field(c,"نام کاربری",profile?.Username??"");
        var password=Field(c,"رمز عبور / رمز کلید SSH",secret:true);password.Hint="خالی: حفظ رمز ذخیره‌شده در همان حساب";
        var fingerprint=Field(c,"اثر انگشت SHA256 میزبان SSH (از مدیر سرور)");
        fingerprint.Hint="SHA256:…";
        _keyLabel=Text(_pendingKey is null?"کلید خصوصی: انتخاب نشده / قبلی":"کلید انتخاب شد",12,true);c.AddView(_keyLabel);
        AddButton(c,"انتخاب فایل PPK / OpenSSH",PickKey);
        var plain=new CheckBox(this){Text="FTP بدون TLS را آگاهانه می‌پذیرم"};plain.SetTextColor(Ink);c.AddView(plain);
        
        var root=Field(c,"ریشه اتصال",profile?.RemoteRoot??"/");
        var mappings=Field(c,"نگاشت‌ها؛ هر خط پوشه => مقصد",profile?.PathMappings is null?"":string.Join("\n",profile.PathMappings.Select(m=>$"{m.LocalPrefix} => {m.RemoteDirectory}")),multi:true);
        mappings.Hint="app => /core/app\npublic => /public_html";
        AddButton(c,"+ افزودن مسیر",()=>{
            var form=Column();var source=Field(form,"پوشه پروژه");var target=Field(form,"مسیر هاست");
            new AlertDialog.Builder(this).SetTitle("نگاشت پوشه").SetView(form).SetPositiveButton("افزودن",(_,_)=>mappings.Text=(mappings.Text??"").TrimEnd()+"\n"+source.Text+" => "+target.Text).SetNegativeButton("انصراف",(_,_)=>{}).Show();
        });
        if(profile is not null)AddButton(c,"تست اتصال ذخیره‌شده",()=>_=RunAsync("در حال تست اتصال",async ct=>{await _transport.ListAsync(profile,profile.RemoteRoot,ct);Result("اتصال و دسترسی مسیر تأیید شد.");},false));
        AddButton(_bottom,"ذخیره تنظیمات هاست",()=>_=RunAsync("ذخیره مقصد",async ct=>{
            var transport=selectedProtocol switch{1=>ServerTransportKind.Ftp,2=>ServerTransportKind.Sftp,_=>ServerTransportKind.Ftps};
            if(!int.TryParse(port.Text,out var number))throw new ArgumentException("پورت معتبر نیست.");
            if(string.IsNullOrWhiteSpace(mappings.Text))throw new ArgumentException("حداقل یک نگاشت مسیر تعریف کنید. برای کل مخزن از . استفاده کنید.");
            var draft=new DirectServerDraft(profile?.Id,name.Text??"",host.Text??"",number,user.Text??"",root.Text??"/",mappings.Text??"",transport);
            var pwd=password.Text;password.Text="";ServerProfile saved;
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
            _project=project with{ProfileId=saved.Id,Publications=null};await _workspace.SaveAsync(_project,ct);await ReloadAsync(ct);_checks.Clear();_page="project";Result("هاست و مسیرها ذخیره شدند.");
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

