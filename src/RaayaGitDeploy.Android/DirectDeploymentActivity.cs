using global::Android.App;
using global::Android.OS;
using global::Android.Views;
using global::Android.Widget;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Security;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Android;

[Activity(Label = "صف انتقال رایا", Exported = false,
    ConfigurationChanges = global::Android.Content.PM.ConfigChanges.Orientation | global::Android.Content.PM.ConfigChanges.ScreenSize)]
public sealed class DirectDeploymentActivity : Activity
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<View> _controls = [];
    private readonly Dictionary<string, CheckBox> _selected = new(StringComparer.Ordinal);
    private string _repository = "", _branch = "", _base = "", _head = "";
    private HttpClient _http = null!;
    private IServerProfileStore _profiles = null!;
    private IDeploymentHistoryStore _history = null!;
    private DirectDeploymentService _service = null!;
    private DirectDeploymentPreview? _preview;
    private LinearLayout _body = null!;
    private TextView _status = null!;
    private Button _targets = null!, _historyButton = null!;
    private bool _busy;
    private bool _transferring;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        _repository = Intent?.GetStringExtra("repository") ?? "";
        _branch = Intent?.GetStringExtra("branch") ?? "";
        _base = Intent?.GetStringExtra("base") ?? "";
        _head = Intent?.GetStringExtra("head") ?? "";
        if (new[] { _repository, _branch, _base, _head }.Any(string.IsNullOrWhiteSpace)) { Finish(); return; }

        var path = FilesDir?.AbsolutePath ?? throw new InvalidOperationException("App private storage unavailable.");
        var cache = CacheDir?.AbsolutePath ?? throw new InvalidOperationException("App private cache unavailable.");
        _profiles = new JsonServerProfileStore(Path.Combine(path, "direct-server-profiles.json"));
        _history = new JsonDeploymentHistoryStore(Path.Combine(path, "direct-deployment-history.json"));
        var secrets = new AndroidFtpSecretStore(this);
        var transport = new FtpRemoteTransport(profile => new FluentFtpClientAdapter(
            profile.FtpsCertificateSha256, profile.FtpsCertificateAutoPinned), secrets, _profiles);
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
        var github = new DirectGitHubClient(_http, AndroidAccessTokenStoreFactory.CreateForGitHub(this));
        _service = new(github, _profiles, transport, _history, Path.Combine(cache, "direct-deploy-stage"));

        var scroll = new ScrollView(this);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical, LayoutDirection = global::Android.Views.LayoutDirection.Rtl };
        var pad = (int)(16 * (Resources?.DisplayMetrics?.Density ?? 1f));
        root.SetPadding(pad, pad, pad, pad);
        scroll.AddView(root);
        root.AddView(new TextView(this) { Text = "بررسی و انتقال فایل‌ها", TextSize = 23 });
        root.AddView(new TextView(this) { Text = $"{_repository} • {_branch}\nمبنای انتخابی {Short(_base)} ← HEAD {Short(_head)}" });
        _status = new TextView(this) { TextSize = 15 };
        root.AddView(_status);
        _targets = new Button(this) { Text = "انتخاب سرور / پیش‌نمایش جدید" };
        _targets.Click += async (_, _) => await RunAsync(ShowTargetsAsync);
        root.AddView(_targets);
        _historyButton = new Button(this) { Text = "سابقه انتقال این پروژه" };
        _historyButton.Click += async (_, _) => await RunAsync(ShowHistoryAsync);
        root.AddView(_historyButton);
        _body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.AddView(_body);
        SetContentView(scroll);
        _ = RunAsync(ShowTargetsAsync);
    }

    private static string Short(string sha) => sha[..Math.Min(8, sha.Length)];

    private void ClearBody()
    {
        _body.RemoveAllViews();
        _controls.Clear();
        _selected.Clear();
        _preview = null;
    }

    private void AddText(string text, float size = 14)
    {
        var label = new TextView(this) { Text = text, TextSize = size };
        label.SetTextIsSelectable(true);
        _body.AddView(label);
    }

    private void AddButton(string label, Func<CancellationToken, Task> action)
    {
        var button = new Button(this) { Text = label };
        button.SetAllCaps(false);
        button.Click += async (_, _) => await RunAsync(action);
        _body.AddView(button);
        _controls.Add(button);
    }

    private async Task ShowTargetsAsync(CancellationToken ct)
    {
        var profiles = await _profiles.LoadAsync(ct);
        var runs = await _history.LoadAsync(ct);
        ClearBody();
        _status.Text = "ابتدا سرور مقصد را انتخاب کنید. هنوز فایلی ارسال نمی‌شود.";
        foreach (var profile in profiles)
        {
            var baseline = runs.FirstOrDefault(run => run.BaselineAdvanced && run.Succeeded && run.ServerProfileId == profile.Id
                && run.ServerTargetFingerprint == ServerTargetIdentity.Fingerprint(profile)
                && run.RepositoryPath == "github:" + _repository && run.Branch == _branch && run.ToHead is not null);
            AddButton($"{profile.DisplayName}\n{profile.Transport} • {profile.Host}:{profile.Port} • {profile.RemoteRoot}\nبا مبنای انتخابی {Short(_base)}",
                ct2 => PrepareAsync(profile.Id, _base, ct2));
            if (baseline?.ToHead is { } deployedHead && deployedHead != _base)
                AddButton($"همین سرور از آخرین انتقال کامل ({Short(deployedHead)})", ct2 => PrepareAsync(profile.Id, deployedHead, ct2));
        }
        if (profiles.Count == 0) AddText("ابتدا در مدیریت سرورها یک مقصد FTP/FTPS تعریف کنید.");
    }

    private async Task PrepareAsync(string profileId, string baseSha, CancellationToken ct)
    {
        _status.Text = "در حال خواندن محدوده تغییرات و بررسی نگاشت...";
        var preview = await _service.PreviewAsync(_repository, _branch, baseSha, _head, profileId, ct);
        ClearBody();
        _preview = preview;
        AddText(preview.TargetLabel, 17);
        if (!preview.CanAdvanceBaseline) AddText("این مبنا با آخرین انتقال کامل متفاوت است؛ حتی در صورت موفقیت، مبنای ثبت‌شده تغییر نمی‌کند.");
        AddText($"محدوده: {Short(preview.BaseSha)} ← {Short(preview.HeadSha)}\nفایل‌های حذف‌شده و محافظت‌شده منتقل نمی‌شوند.");
        foreach (var row in preview.Rows)
        {
            if (row.SkipReason is not null) { AddText($"رد شد: {row.Path}\n{row.SkipReason}"); continue; }
            var check = new CheckBox(this) { Text = $"{row.Change} • {row.Path}\n→ {row.RemotePath}\n{row.Size:N0} bytes", Checked = true };
            _selected.Add(row.Path, check);
            _body.AddView(check);
            _controls.Add(check);
        }
        if (_selected.Count > 0) {
            AddButton("انتخاب همه فایل‌های قابل انتقال", _ => {
                foreach (var checkbox in _selected.Values) checkbox.Checked = true;
                return Task.CompletedTask;
            });
            AddButton("لغو انتخاب همه", _ => {
                foreach (var checkbox in _selected.Values) checkbox.Checked = false;
                return Task.CompletedTask;
            });
            AddButton("تأیید نهایی و انتقال فایل‌های انتخابی", ConfirmAndDeployAsync);
        }
        _status.Text = $"{preview.Rows.Count} تغییر • {_selected.Count} قابل بارگذاری";
    }

    private async Task ConfirmAndDeployAsync(CancellationToken ct)
    {
        var preview = _preview ?? throw new InvalidOperationException("Preview required.");
        var selected = _selected.Where(item => item.Value.Checked).Select(item => item.Key).ToArray();
        if (selected.Length == 0) { _status.Text = "ابتدا فایل‌های موردنظر را انتخاب کنید."; return; }
        if (selected.Length > DirectDeploymentService.MaxSelectedFiles) { _status.Text = "حداکثر ۵۰۰ فایل در هر انتقال."; return; }
        var warning = preview.Transport == ServerTransportKind.Ftp ? "\nهشدار: اتصال FTP بدون TLS است؛ رمز و فایل‌ها رمزنگاری نمی‌شوند." : "";
        var text = $"{selected.Length} فایل به این سرور ارسال می‌شود. فایل موجود ممکن است جایگزین شود. فایل حذف نمی‌شود.\n{preview.TargetLabel}\n{Short(preview.BaseSha)} تا {Short(preview.HeadSha)}{warning}";
        if (!await ConfirmAsync(text, ct)) { _status.Text = "انتقال لغو شد."; return; }

        _status.Text = "در حال دریافت و اعتبارسنجی فایل‌ها از GitHub؛ برنامه را باز نگه دارید.";
        _transferring = true;
        var progress = new Progress<DeploymentTransferProgress>(update => {
            if (_transferring && !_lifetime.IsCancellationRequested)
                _status.Text = $"انتقال: {update.OperationIndex + 1}/{preview.Rows.Count} • {update.State}";
        });
        DeploymentResult result;
        try { result = await _service.ExecuteAsync(preview, selected, true, ct, progress); }
        finally { _transferring = false; }
        ClearBody();
        AddText(result.Succeeded ? "انتقال کامل شد" : "انتقال جزئی / نیازمند بررسی", 20);
        foreach (var item in result.Items)
            AddText($"{item.Status} • {item.Operation.LocalPath}\n{item.Operation.RemotePath} {item.Error}");
        _status.Text = $"{result.UploadedCount} ارسال‌شده • {result.SkippedCount} رد‌شده";
    }

    private async Task<bool> ConfirmAsync(string message, CancellationToken ct)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = ct.Register(() => decision.TrySetCanceled(ct));
        var builder = new AlertDialog.Builder(this);
        builder.SetTitle("انتقال واقعی به هاست");
        builder.SetMessage(message);
        builder.SetPositiveButton("انتقال", (_, _) => decision.TrySetResult(true));
        builder.SetNegativeButton("انصراف", (_, _) => decision.TrySetResult(false));
        builder.SetOnCancelListener(new CancelListener(decision));
        builder.Show();
        return await decision.Task;
    }

    private sealed class CancelListener(TaskCompletionSource<bool> decision) : Java.Lang.Object, global::Android.Content.IDialogInterfaceOnCancelListener
    {
        public void OnCancel(global::Android.Content.IDialogInterface? dialog) => decision.TrySetResult(false);
    }

    private async Task ShowHistoryAsync(CancellationToken ct)
    {
        var runs = (await _history.LoadAsync(ct)).Where(run => run.RepositoryPath == "github:" + _repository && run.Branch == _branch).Take(20).ToArray();
        ClearBody();
        foreach (var run in runs)
            AddText($"{run.ServerDisplayName} • {run.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm}\n{Short(run.FromHead ?? "")} تا {Short(run.ToHead ?? "")}\n{run.Summary}" + (run.BaselineAdvanced ? "\nمبنای انتقال کامل ثبت شد." : "\nمبنا تغییر نکرد."));
        _status.Text = runs.Length == 0 ? "سابقه‌ای برای این پروژه نیست." : $"{runs.Length} انتقال اخیر";
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true;
        Controls();
        try { await action(_lifetime.Token); }
        catch (global::System.OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (DirectGitHubAuthenticationException) { _status.Text = "توکن GitHub معتبر نیست؛ از صفحه اصلی دوباره متصل شوید."; ClearBody(); }
        catch (Exception) {
            if (!_lifetime.IsCancellationRequested) {
                ClearBody();
                _status.Text = "عملیات کامل نشد. اگر انتقال آغاز شده بود، سابقه و وضعیت واقعی هاست را بررسی کنید؛ پیش‌نمایش تازه لازم است.";
            }
        }
        finally { _busy = false; if (!_lifetime.IsCancellationRequested) Controls(); }
    }

    private void Controls()
    {
        _targets.Enabled = !_busy;
        _historyButton.Enabled = !_busy;
        foreach (var control in _controls) control.Enabled = !_busy;
    }

    protected override void OnDestroy()
    {
        _lifetime.Cancel();
        _http?.Dispose();
        base.OnDestroy();
    }
}
