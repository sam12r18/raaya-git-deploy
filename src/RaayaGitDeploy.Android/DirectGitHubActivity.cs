using global::Android.App;
using global::Android.OS;
using global::Android.Views;
using global::Android.Widget;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Core.Security;
using RaayaGitDeploy.Android.Security;

namespace RaayaGitDeploy.Android;

/// <summary>Standalone Android launcher. GitHub history opens a distinct, explicitly reviewed deployment flow.</summary>
[Activity(Label = "Raaya Git Deploy", MainLauncher = false, Exported = false)]
public sealed class DirectGitHubActivity : Activity
{
    private enum Screen { Repositories, Branches, Commits, Files, Patch }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Button> _actions = [];
    private HttpClient _http = null!;
    private IAccessTokenStore _tokens = null!;
    private DirectGitHubClient _github = null!;
    private LinearLayout _login = null!;
    private LinearLayout _rows = null!;
    private EditText _token = null!;
    private TextView _title = null!;
    private TextView _status = null!;
    private Button _connect = null!;
    private Button _disconnect = null!;
    private Button _back = null!;
    private Button _refresh = null!;
    private ScrollView _scroll = null!;
    private IReadOnlyList<DirectGitHubRepository> _repositories = [];
    private IReadOnlyList<DirectGitHubBranch> _branches = [];
    private IReadOnlyList<DirectGitHubCommit> _commits = [];
    private DirectGitHubRepository? _repository;
    private DirectGitHubBranch? _branch;
    private DirectGitHubCommit? _commit;
    private DirectGitHubCommitFiles? _files;
    private DirectGitHubFile? _file;
    private DirectGitHubFileDiff? _diff;
    private Screen _screen;
    private bool _connected;
    private bool _busy;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _tokens = AndroidAccessTokenStoreFactory.CreateForGitHub(this);
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        _github = new DirectGitHubClient(_http, _tokens);

        _scroll = new ScrollView(this);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical, LayoutDirection = global::Android.Views.LayoutDirection.Rtl };
        var padding = Dp(16);
        root.SetPadding(padding, padding, padding, padding);
        _scroll.AddView(root);
        root.AddView(new TextView(this) { Text = "رایا گیت دیپلوی | مستقل", TextSize = 24 });
        root.AddView(new TextView(this) { Text = "GitHub مستقیم • بررسی فایل‌ها و کامیت‌ها", TextSize = 14 });
        _status = new TextView(this) { TextSize = 15, Text = "برای اتصال، توکن فقط‌خواندنی GitHub را وارد کنید." };
        root.AddView(_status);
        _login = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _token = new EditText(this) {
            Hint = "GitHub personal access token",
            InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationPassword,
            SaveEnabled = false,
        };
        _token.SetSingleLine(true);
        _login.AddView(_token);
        _login.AddView(new TextView(this) { Text = "توکن Fine-grained با دسترسی Metadata و Contents فقط‌خواندنی؛ توکن در حافظه محافظت‌شده گوشی ذخیره می‌شود." });
        _connect = new Button(this) { Text = "اتصال / تلاش مجدد" };
        _connect.Click += async (_, _) => await RunAsync(SignInAsync);
        _login.AddView(_connect);
        root.AddView(_login);

        _disconnect = new Button(this) { Text = "قطع اتصال و پاک‌کردن توکن" };
        _disconnect.Click += async (_, _) => await RunAsync(async ct => {
            await _tokens.ClearAsync(ct);
            Reset();
            _status.Text = "اتصال قطع شد.";
        });
        root.AddView(_disconnect);
        var servers = new Button(this) { Text = "مدیریت سرورها | FTP/FTPS" };
        servers.Click += (_, _) => { if (!_busy) StartActivity(new global::Android.Content.Intent(this, typeof(DirectServersActivity))); };
        root.AddView(servers);
        var nav = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _back = new Button(this) { Text = "بازگشت" };
        _back.Click += (_, _) => Back();
        _refresh = new Button(this) { Text = "به‌روزرسانی" };
        _refresh.Click += async (_, _) => await RunAsync(RefreshAsync);
        nav.AddView(_back, new LinearLayout.LayoutParams(0, -2, 1));
        nav.AddView(_refresh, new LinearLayout.LayoutParams(0, -2, 1));
        root.AddView(nav);
        _title = new TextView(this) { TextSize = 20 };
        root.AddView(_title);
        _rows = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.AddView(_rows);
        SetContentView(_scroll);
        Render();
        _ = RunAsync(async ct => {
            if (await _tokens.GetAccessTokenAsync(ct) is not null) await OpenRepositoriesAsync(ct);
        });
    }

    private int Dp(int value) => (int)(value * (Resources?.DisplayMetrics?.Density ?? 1f) + .5f);

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true;
        Controls();
        try { await action(_lifetime.Token); }
        catch (global::System.OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (DirectGitHubAuthenticationException) {
            Reset();
            _status.Text = "توکن معتبر نیست یا منقضی شده. دوباره وصل شوید.";
        }
        catch (HttpRequestException ex) {
            if (!_lifetime.IsCancellationRequested)
                _status.Text = ex.StatusCode switch {
                    System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests => "دسترسی یا محدودیت درخواست GitHub را بررسی کنید.",
                    System.Net.HttpStatusCode.Conflict => "مخزن هنوز کامیتی ندارد.",
                    _ => "دریافت اطلاعات ناموفق بود. اتصال را بررسی و دوباره تلاش کنید."
                };
        }
        catch (Exception) {
            if (!_lifetime.IsCancellationRequested) _status.Text = "عملیات ناموفق بود. مجدداً تلاش کنید.";
        }
        finally {
            _busy = false;
            if (!_lifetime.IsCancellationRequested) Render();
        }
    }

    private async Task SignInAsync(CancellationToken ct)
    {
        var value = _token.Text?.Trim() ?? "";
        _token.Text = "";
        if (!string.IsNullOrEmpty(value)) await _tokens.SaveAccessTokenAsync(value, ct);
        await OpenRepositoriesAsync(ct);
    }

    private async Task OpenRepositoriesAsync(CancellationToken ct)
    {
        _status.Text = "در حال دریافت مخزن‌های مجاز...";
        var rows = await _github.GetRepositoriesAsync(ct);
        _repositories = rows;
        _connected = true;
        _screen = Screen.Repositories;
        _repository = null; _branch = null; _commit = null; _files = null; _file = null; _diff = null;
        _status.Text = $"{rows.Count} مخزن مجاز";
    }

    private async Task OpenBranchesAsync(DirectGitHubRepository repository, CancellationToken ct)
    {
        _status.Text = "در حال دریافت شاخه‌ها...";
        var rows = await _github.GetBranchesAsync(repository.FullName, ct);
        _repository = repository; _branch = null; _commit = null; _files = null; _file = null; _diff = null;
        _branches = rows;
        _screen = Screen.Branches;
        _status.Text = $"{rows.Count} شاخه";
    }

    private async Task OpenCommitsAsync(DirectGitHubBranch branch, CancellationToken ct)
    {
        if (_repository is null) return;
        _status.Text = "در حال دریافت تاریخچه...";
        var rows = await _github.GetCommitsAsync(_repository.FullName, branch.HeadSha, ct);
        _branch = branch; _commit = null; _files = null; _file = null; _diff = null;
        _commits = rows;
        _screen = Screen.Commits;
        _status.Text = $"{rows.Count} کامیت اخیر • HEAD: {Short(branch.HeadSha)}";
    }

    private async Task OpenFilesAsync(DirectGitHubCommit commit, CancellationToken ct)
    {
        if (_repository is null) return;
        _status.Text = "در حال دریافت فایل‌های کامیت...";
        var files = await _github.GetCommitFilesAsync(_repository.FullName, commit.Sha, ct);
        _commit = commit; _files = files; _file = null; _diff = null;
        _screen = Screen.Files;
        _status.Text = files.IsComplete ? $"{files.Files.Count} فایل تغییرکرده" : "فهرست به سقف GitHub رسید و ممکن است ناقص باشد.";
    }

    private async Task OpenPatchAsync(DirectGitHubFile file,CancellationToken ct)
    {
        if(_repository is null||_commit is null)return;
        _status.Text="در حال دریافت تغییرات دقیق فایل...";
        var result=await _github.GetCommitFileDiffAsync(_repository.FullName,_commit.Sha,file.Path,ct);
        _file=file;_diff=result;_screen=Screen.Patch;
        _status.Text=result.Status switch{
            DirectGitHubFileDiffStatus.Available=>"تغییرات متنی",
            DirectGitHubFileDiffStatus.PatchUnavailable=>"متن تغییرات ارائه نشده است.",
            DirectGitHubFileDiffStatus.PartialPatch=>"Diff کامل ارائه نشده است.",
            DirectGitHubFileDiffStatus.DisplayTruncated=>"نمایش Diff بزرگ محدود شده است.",
            _=>"فایل در پاسخ GitHub تأیید نشد."
        };
    }

    private Task RefreshAsync(CancellationToken ct) => _screen switch {
        Screen.Repositories => OpenRepositoriesAsync(ct),
        Screen.Branches when _repository is { } repository => OpenBranchesAsync(repository, ct),
        Screen.Commits when _repository is not null && _branch is not null => RefreshCommitsAsync(ct),
        Screen.Files when _commit is { } commit => OpenFilesAsync(commit, ct),
        Screen.Patch when _file is { } file => OpenPatchAsync(file, ct),
        _ => Task.CompletedTask,
    };

    private async Task RefreshCommitsAsync(CancellationToken ct)
    {
        if (_repository is null || _branch is null) return;
        var branches = await _github.GetBranchesAsync(_repository.FullName, ct);
        var selected = branches.FirstOrDefault(b => b.Name == _branch.Name);
        _branches = branches;
        if (selected is null)
        {
            _branch = null;
            _commits = [];
            _screen = Screen.Branches;
            _status.Text = "شاخه قبلی دیگر در مخزن موجود نیست.";
            return;
        }
        await OpenCommitsAsync(selected, ct);
    }

    private static string Short(string sha) => sha[..Math.Min(8, sha.Length)];

    private void Reset()
    {
        _connected = false;
        _repositories = []; _branches = []; _commits = [];
        _repository = null; _branch = null; _commit = null; _files = null; _file = null; _diff = null;
        _screen = Screen.Repositories;
    }

    private void Back()
    {
        if (_busy) return;
        _screen = _screen switch {
            Screen.Patch => Screen.Files,
            Screen.Files => Screen.Commits,
            Screen.Commits => Screen.Branches,
            _ => Screen.Repositories,
        };
        _diff = null;
        _status.Text = "";
        Render();
    }

    private void Controls()
    {
        _connect.Enabled = !_busy;
        _token.Enabled = !_busy;
        _disconnect.Enabled = !_busy;
        _login.Visibility = _connected ? ViewStates.Gone : ViewStates.Visible;
        _back.Visibility = _connected && _screen != Screen.Repositories ? ViewStates.Visible : ViewStates.Gone;
        _back.Enabled = !_busy;
        _refresh.Visibility = _connected ? ViewStates.Visible : ViewStates.Gone;
        _refresh.Enabled = !_busy;
        foreach (var action in _actions) action.Enabled = !_busy;
    }

    private void AddRow(string text, Action action)
    {
        var button = new Button(this) { Text = text, Gravity = GravityFlags.CenterVertical | GravityFlags.Start };
        button.SetAllCaps(false);
        button.Click += (_, _) => { if (!_busy) action(); };
        _actions.Add(button);
        _rows.AddView(button);
    }

    private void StartDeployment(DirectGitHubCommit baseline)
    {
        if (_repository is null || _branch is null) return;
        var intent = new global::Android.Content.Intent(this, typeof(DirectDeploymentActivity));
        intent.PutExtra("repository", _repository.FullName);
        intent.PutExtra("branch", _branch.Name);
        intent.PutExtra("base", baseline.Sha);
        intent.PutExtra("head", _branch.HeadSha);
        StartActivity(intent);
    }

    private void Render()
    {
        _rows.RemoveAllViews();
        _actions.Clear();
        _title.Text = "";
        if (_connected)
        {
            switch (_screen)
            {
                case Screen.Repositories:
                    _title.Text = "مخزن‌ها";
                    foreach (var repo in _repositories)
                        AddRow($"{repo.FullName}\n{(repo.IsPrivate ? "خصوصی" : "عمومی")} • {repo.DefaultBranch}", () => _ = RunAsync(ct => OpenBranchesAsync(repo, ct)));
                    if (_repositories.Count == 0) _rows.AddView(new TextView(this) { Text = "مخزن مجازی برای این توکن وجود ندارد." });
                    break;
                case Screen.Branches:
                    _title.Text = _repository?.FullName + " | شاخه‌ها";
                    foreach (var branch in _branches)
                        AddRow($"{branch.Name}\n{Short(branch.HeadSha)}", () => _ = RunAsync(ct => OpenCommitsAsync(branch, ct)));
                    if (_branches.Count == 0) _rows.AddView(new TextView(this) { Text = "شاخه‌ای برای نمایش نیست." });
                    break;
                case Screen.Commits:
                    _title.Text = _branch?.Name + " | تاریخچه";
                    _rows.AddView(new TextView(this) { Text = "برای ارسال تغییرات، کامیت قبلیِ مستقرشده روی هاست را به عنوان مبنا انتخاب کنید." });
                    foreach (var commit in _commits)
                    {
                        AddRow($"{commit.Subject}\n{Short(commit.Sha)} • {commit.Author} • {commit.AuthoredAt?.ToLocalTime():yyyy-MM-dd HH:mm}", () => _ = RunAsync(ct => OpenFilesAsync(commit, ct)));
                        if (_branch is { } head && commit.Sha != head.HeadSha)
                            AddRow("مبنا برای انتقال تا HEAD: " + Short(commit.Sha), () => StartDeployment(commit));
                    }
                    if (_commits.Count == 0) _rows.AddView(new TextView(this) { Text = "کامیتی برای نمایش نیست." });
                    break;
                case Screen.Files:
                    _title.Text = "فایل‌های " + Short(_commit!.Sha);
                    foreach (var file in _files!.Files)
                        AddRow($"{file.Path}\n{file.Status} • +{file.Additions} / -{file.Deletions}" + (file.PreviousPath is null ? "" : $"\nاز: {file.PreviousPath}"),
                            () => _ = RunAsync(ct => OpenPatchAsync(file,ct)));
                    if (_files.Files.Count == 0) _rows.AddView(new TextView(this) { Text = "فایل تغییرکرده‌ای در این کامیت نیست." });
                    break;
                case Screen.Patch:
                    _title.Text = _file?.Path ?? "";
                    var body = new TextView(this) {
                        Text = _diff is not null && _diff.Lines.Count>0 ? string.Join("\n",_diff.Lines.Select(line=>line.Text)) : "GitHub متن diff را برای این فایل ارائه نکرده است.",
                        TextSize = 12,
                        TextDirection = global::Android.Views.TextDirection.Ltr,
                        Typeface = global::Android.Graphics.Typeface.Monospace
                    };
                    body.SetTextIsSelectable(true);
                    _rows.AddView(body);
                    break;
            }
        }
        Controls();
        _scroll.ScrollTo(0, 0);
    }

    protected override void OnDestroy()
    {
        _lifetime.Cancel();
        _http?.Dispose();
        base.OnDestroy();
    }
}

