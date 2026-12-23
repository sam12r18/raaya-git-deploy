using global::Android.App;
using global::Android.OS;
using global::Android.Views;
using global::Android.Widget;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Android.Security;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Android;

[Activity(Label = "سرورهای رایا گیت دیپلوی", Exported = false)]
public sealed class DirectServersActivity : Activity
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Button> _savedActions = [];
    private DirectServerProfiles _service = null!;
    private LinearLayout _rows = null!;
    private TextView _status = null!;
    private EditText _name = null!;
    private EditText _host = null!;
    private EditText _port = null!;
    private EditText _username = null!;
    private EditText _password = null!;
    private EditText _root = null!;
    private EditText _mappings = null!;
    private CheckBox _ftps = null!;
    private CheckBox _allowPlain = null!;
    private Button _save = null!;
    private Button _new = null!;
    private TextView _formTitle = null!;
    private string? _selectedId;
    private bool _busy;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var directory = FilesDir?.AbsolutePath ?? throw new InvalidOperationException("Private files directory is unavailable.");
        var store = new JsonServerProfileStore(Path.Combine(directory, "direct-server-profiles.json"));
        var secrets = new AndroidFtpSecretStore(this);
        var transport = new FtpRemoteTransport(profile => new FluentFtpClientAdapter(
            profile.FtpsCertificateSha256, profile.FtpsCertificateAutoPinned), secrets, store);
        _service = new DirectServerProfiles(store, secrets, transport);

        var scroll = new ScrollView(this);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical, LayoutDirection = global::Android.Views.LayoutDirection.Rtl };
        var pad = (int)(16 * (Resources?.DisplayMetrics?.Density ?? 1f));
        root.SetPadding(pad, pad, pad, pad);
        scroll.AddView(root);
        root.AddView(new TextView(this) { Text = "سرورها | FTP / FTPS", TextSize = 24 });
        root.AddView(new TextView(this) { Text = "تست اتصال فقط پوشهٔ تعیین‌شده را می‌خواند. انتقال از تاریخچه GitHub و صف بازبینی انجام می‌شود." });
        _status = new TextView(this) { TextSize = 15 };
        root.AddView(_status);
        _rows = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.AddView(_rows);
        _new = new Button(this) { Text = "سرور جدید" };
        _new.Click += (_, _) => { if (!_busy) Edit(null); };
        root.AddView(_new);

        _formTitle = new TextView(this) { TextSize = 19 };
        root.AddView(_formTitle);
        _name = Field(root, "عنوان پروفایل");
        _host = Field(root, "Host / IP");
        _port = Field(root, "Port", global::Android.Text.InputTypes.ClassNumber);
        _username = Field(root, "Username");
        _password = Field(root, "Password (برای تغییر یا ثبت)", global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationPassword);
        _password.SaveEnabled = false;
        _root = Field(root, "ریشهٔ مقصد (مثلاً /)");
        _mappings = Field(root, "مسیرها؛ هر خط: پوشه محلی => مسیر مقصد", multiline: true);
        _mappings.Hint = "app => /core/app\npublic => /public_html";
        _ftps = new CheckBox(this) { Text = "FTPS صریح (پیشنهادی)، TLS فعال" };
        _allowPlain = new CheckBox(this) { Text = "می‌دانم FTP معمولی رمز و فایل‌ها را بدون رمزنگاری ارسال می‌کند." };
        _ftps.CheckedChange += (_, _) => {
            if (_ftps.Checked) _allowPlain.Checked = false;
            _allowPlain.Visibility = _ftps.Checked ? ViewStates.Gone : ViewStates.Visible;
        };
        root.AddView(_ftps);
        root.AddView(_allowPlain);
        _save = new Button(this) { Text = "ذخیره پروفایل" };
        _save.Click += async (_, _) => await RunAsync(SaveAsync);
        root.AddView(_save);
        var close = new Button(this) { Text = "بازگشت به GitHub" };
        close.Click += (_, _) => { if (!_busy) Finish(); };
        root.AddView(close);
        SetContentView(scroll);
        Edit(null);
        _ = RunAsync(LoadAsync);
    }

    private EditText Field(LinearLayout parent, string label,
        global::Android.Text.InputTypes input = global::Android.Text.InputTypes.ClassText, bool multiline = false)
    {
        parent.AddView(new TextView(this) { Text = label });
        var field = new EditText(this) { InputType = input };
        if (multiline) {
            field.InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextFlagMultiLine;
            field.SetMinLines(3);
        } else field.SetSingleLine(true);
        parent.AddView(field);
        return field;
    }

    private void Edit(ServerProfile? profile)
    {
        _selectedId = profile?.Id;
        _formTitle.Text = profile is null ? "پروفایل جدید" : "ویرایش " + profile.DisplayName;
        _name.Text = profile?.DisplayName ?? "";
        _host.Text = profile?.Host ?? "";
        _port.Text = (profile?.Port ?? 21).ToString();
        _username.Text = profile?.Username ?? "";
        _password.Text = "";
        _root.Text = profile?.RemoteRoot ?? "/";
        _mappings.Text = profile?.PathMappings is { } mappings
            ? string.Join("\n", mappings.Select(rule => $"{rule.LocalPrefix} => {rule.RemoteDirectory}")) : "";
        _ftps.Checked = profile?.Transport != ServerTransportKind.Ftp;
        _allowPlain.Checked = false;
        _allowPlain.Visibility = _ftps.Checked ? ViewStates.Gone : ViewStates.Visible;
        _password.Hint = profile is null ? "رمز FTP" : "خالی: حفظ رمز قبلی فقط برای همان میزبان و حساب";
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if (!int.TryParse(_port.Text, out var port)) throw new ArgumentException("شماره پورت معتبر نیست.");
        var draft = new DirectServerDraft(_selectedId, _name.Text ?? "", _host.Text ?? "", port, _username.Text ?? "",
            _root.Text ?? "", _mappings.Text ?? "", _ftps.Checked ? ServerTransportKind.Ftps : ServerTransportKind.Ftp);
        var password = _password.Text;
        _password.Text = "";
        var saved = await _service.SaveAsync(draft, password, _allowPlain.Checked, ct);
        Edit(saved);
        await LoadAsync(ct);
        _status.Text = "پروفایل ذخیره شد؛ برای تست از دکمهٔ همان سرور استفاده کنید.";
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var profiles = await _service.LoadAsync(ct);
        _rows.RemoveAllViews();
        _savedActions.Clear();
        foreach (var profile in profiles)
        {
            _rows.AddView(new TextView(this) {
                Text = $"{profile.DisplayName}\n{profile.Transport} • {profile.Host}:{profile.Port}\n{profile.RemoteRoot}",
                TextSize = 16
            });
            var edit = new Button(this) { Text = "ویرایش" };
            edit.Click += (_, _) => { if (!_busy) Edit(profile); };
            var test = new Button(this) { Text = "تست اتصال پروفایل ذخیره‌شده" };
            test.Click += async (_, _) => await RunAsync(async token => {
                _status.Text = "در حال بررسی اتصال و پوشه مقصد...";
                // A plain FTP test must also be an explicit conscious action.
                if (profile.Transport == ServerTransportKind.Ftp && !await ConfirmPlainAsync())
                {
                    _status.Text = "تست اتصال لغو شد.";
                    return;
                }
                var count = await _service.TestAsync(profile.Id, token);
                _status.Text = $"اتصال برقرار شد؛ {count} مورد در پوشه مقصد خوانده شد.";
                await LoadAsync(token);
            });
            _rows.AddView(edit);
            _rows.AddView(test);
            _savedActions.Add(edit);
            _savedActions.Add(test);
        }
        if (profiles.Count == 0) _rows.AddView(new TextView(this) { Text = "هنوز سروری ثبت نشده است." });
    }

    private async Task<bool> ConfirmPlainAsync()
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = new AlertDialog.Builder(this);
        builder.SetTitle("FTP بدون رمزنگاری");
        builder.SetMessage("برای تست اتصال، رمز FTP روی اتصال بدون TLS ارسال می‌شود. ادامه می‌دهید؟");
        builder.SetPositiveButton("ادامه", (_, _) => result.TrySetResult(true));
        builder.SetNegativeButton("انصراف", (_, _) => result.TrySetResult(false));
        builder.SetOnCancelListener(new CancelListener(result));
        using var registration = _lifetime.Token.Register(() => result.TrySetCanceled(_lifetime.Token));
        builder.Show();
        return await result.Task;
    }

    private sealed class CancelListener(TaskCompletionSource<bool> result) : Java.Lang.Object, global::Android.Content.IDialogInterfaceOnCancelListener
    {
        public void OnCancel(global::Android.Content.IDialogInterface? dialog) => result.TrySetResult(false);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true;
        Controls();
        try { await action(_lifetime.Token); }
        catch (global::System.OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (ArgumentException) { _status.Text = "اطلاعات میزبان، مسیرها، رمز و انتخاب پروتکل را بررسی کنید."; }
        catch (FtpsCertificateRejectedException) { _status.Text = "اعتبار گواهی TLS تأیید نشد؛ اتصال مسدود شد."; }
        catch (Exception) { if (!_lifetime.IsCancellationRequested) _status.Text = "عملیات ناموفق بود؛ اتصال، اعتبار حساب و مسیر مقصد را بررسی کنید."; }
        finally { _busy = false; if (!_lifetime.IsCancellationRequested) Controls(); }
    }

    private void Controls()
    {
        foreach (var control in new View[] { _save, _new, _name, _host, _port, _username, _password, _root, _mappings, _ftps, _allowPlain })
            control.Enabled = !_busy;
        foreach (var action in _savedActions) action.Enabled = !_busy;
    }

    protected override void OnDestroy()
    {
        _lifetime.Cancel();
        base.OnDestroy();
    }
}
