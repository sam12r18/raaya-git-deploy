# راه‌اندازی محلی Raaya Git Deploy

این راهنما برای اجرای شاخه توسعه فعلی پروژه روی Windows نوشته شده است.

## پیش‌نیازها

- Windows 10 نسخه 1809 یا جدیدتر؛ Windows 11 پیشنهاد می‌شود.
- Git for Windows و در دسترس بودن دستور `git` از PowerShell.
- .NET SDK مطابق `global.json`. در وضعیت فعلی پروژه SDK پایه `10.0.301` است و `latestFeature` مجاز است.
- برای توسعه UI، Visual Studio 2022/نسخه‌ای که .NET 10 و WinUI 3 / Windows App SDK را پشتیبانی کند پیشنهاد می‌شود.
- معماری اجرای فعلی برنامه `x64` است.

## 1. دریافت سورس و انتخاب شاخه

```powershell
git clone https://github.com/sam12r18/raaya-git-deploy.git
cd raaya-git-deploy
git fetch --all --prune
git switch feat/foundation-git-review
git pull --ff-only
```

اگر repository از قبل روی سیستم وجود دارد:

```powershell
cd <path-to-raaya-git-deploy>
git fetch origin
git switch feat/foundation-git-review
git pull --ff-only origin feat/foundation-git-review
```

وضعیت را کنترل کنید:

```powershell
git status
git branch --show-current
git log -1 --oneline
```

## 2. کنترل ابزارها

```powershell
git --version
dotnet --version
dotnet --info
```

`dotnet --version` باید SDK سازگار با `global.json` را نشان دهد. اگر خطای SDK دریافت شد، .NET 10 SDK موردنیاز پروژه را نصب/به‌روزرسانی کنید.

## 3. Restore و Build

از ریشه repository اجرا کنید:

```powershell
dotnet restore RaayaGitDeploy.slnx
dotnet build RaayaGitDeploy.slnx -c Debug --no-restore
```

Build باید بدون error تمام شود. پروژه warnings را به‌عنوان errors در نظر می‌گیرد، بنابراین warningهای کامپایل را نادیده نگیرید.

## 4. اجرای تست‌ها

برای نزدیک بودن به CI، پروژه‌های تست را جداگانه اجرا کنید:

```powershell
dotnet test tests/RaayaGitDeploy.Core.Tests/RaayaGitDeploy.Core.Tests.csproj -c Debug --no-build
dotnet test tests/RaayaGitDeploy.Infrastructure.Tests/RaayaGitDeploy.Infrastructure.Tests.csproj -c Debug --no-build
dotnet test tests/RaayaGitDeploy.Presentation.Tests/RaayaGitDeploy.Presentation.Tests.csproj -c Debug --no-build
```

فقط تستی را موفق در نظر بگیرید که واقعاً اجرا شده و نتیجه Passed داشته باشد.

## 5. اجرای برنامه

برنامه WinUI از پروژه زیر اجرا می‌شود:

```powershell
dotnet run --project src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj -c Debug
```

پروژه App یک WinUI 3 unpackaged application با target فعلی `net10.0-windows10.0.26100.0` و `x64` است.

در Visual Studio نیز می‌توانید `RaayaGitDeploy.slnx` را باز کنید، `RaayaGitDeploy.App` را Startup Project قرار دهید و با Debug/x64 اجرا کنید.

## 6. Smoke Test دستی پس از اجرا

بعد از باز شدن برنامه این موارد را دستی بررسی کنید:

1. پنجره اصلی بدون crash باز شود.
2. `Open Repository` را بزنید و یک Git repository واقعی را انتخاب کنید.
3. نام branch و HEAD نمایش داده شود.
4. Working Tree / Changes نمایش داده شود.
5. یک فایل تغییرکرده را انتخاب و Diff را بررسی کنید.
6. Compare را با یک ref معتبر مثل `HEAD~1` امتحان کنید.
7. Review state و انتخاب فایل برای deploy مستقل از هم رفتار کنند.
8. repository دیگری را باز کنید و بررسی کنید اطلاعات repository قبلی در UI باقی نماند.

این موارد تست تعاملی هستند و CI جایگزین آن‌ها نیست.

## 7. دستور سریع برای بروزرسانی روزهای بعد

```powershell
git switch feat/foundation-git-review
git pull --ff-only origin feat/foundation-git-review
dotnet restore RaayaGitDeploy.slnx
dotnet build RaayaGitDeploy.slnx -c Debug --no-restore
dotnet test tests/RaayaGitDeploy.Core.Tests/RaayaGitDeploy.Core.Tests.csproj -c Debug --no-build
dotnet test tests/RaayaGitDeploy.Infrastructure.Tests/RaayaGitDeploy.Infrastructure.Tests.csproj -c Debug --no-build
dotnet test tests/RaayaGitDeploy.Presentation.Tests/RaayaGitDeploy.Presentation.Tests.csproj -c Debug --no-build
dotnet run --project src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj -c Debug
```

## خطاهای متداول

### .NET SDK پیدا نمی‌شود

ابتدا اجرا کنید:

```powershell
dotnet --list-sdks
```

و مطمئن شوید SDK سازگار با `global.json` نصب است.

### `git` شناخته نمی‌شود

Git for Windows را نصب کنید و PowerShell/Terminal را دوباره باز کنید. سپس `git --version` را اجرا کنید.

### Build مربوط به Windows/WinUI خطا می‌دهد

پروژه UI فقط برای Windows ساخته شده است. Windows SDK و workload/componentهای لازم برای WinUI/Windows App SDK را در Visual Studio Installer کنترل کنید.

### برنامه build می‌شود ولی باز نمی‌شود

برنامه را یک بار از PowerShell با `dotnet run` اجرا کنید تا exception یا startup error در خروجی قابل مشاهده باشد و همان خروجی کامل را برای بررسی نگه دارید.

## 8. پذیرش نسخه اصلاحی Desktop و Android

نسخه اجرایی Windows همان `src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj` است. در صورت قطع CI، از ریشه repository:

```powershell
dotnet restore RaayaGitDeploy.slnx
dotnet build RaayaGitDeploy.slnx -c Release --no-restore
dotnet test RaayaGitDeploy.slnx -c Release --no-build
dotnet run --project .\src\RaayaGitDeploy.App\RaayaGitDeploy.App.csproj -c Release
```

برای Android، جدا از solution اصلی:

```powershell
dotnet workload restore .\src\RaayaGitDeploy.Android\RaayaGitDeploy.Android.csproj
dotnet build .\src\RaayaGitDeploy.Android\RaayaGitDeploy.Android.csproj -c Release -p:AndroidPackageFormats=apk
Get-ChildItem .\src\RaayaGitDeploy.Android\bin\Release -Recurse -Filter *-Signed.apk | Select-Object FullName
```

APK امضاشده را روی دستگاه آزمایشی نصب کنید. ورود Android به HTTPS agent فعال و توکن مجاز نیاز دارد؛ بدون Agent واقعی، صرف ساخت APK تأیید عملکرد شبکه نیست.

### cPanel

در FTP Accounts / Configure FTP Client هاست، نام کامل کاربری و پورت واقعی را بررسی کنید. در برنامه New را بزنید، FTPS (explicit TLS، معمولاً 21) را انتخاب کنید، نام هاست بدون http/https، نام کاربری کامل FTP، رمز و Remote root را وارد کنید. برای FTP account محدودشده به public_html ممکن است root برابر / باشد؛ برای حسابی که public_html را در فهرست می‌بیند ممکن است /public_html صحیح باشد. Test Connection قبل از Save نیز قابل اجرا است؛ سپس پروفایل را Save کنید. اطلاعات FTP قبلی که به اشتباه به‌عنوان reference خام ثبت شده‌اند باید با رمز جدید و ذخیره امن جایگزین شوند. اعتبار TLS را غیرفعال نکنید و رمز را در گزارش خطا منتشر نکنید.

**گواهی FTPS (بدون وارد کردن SHA):** نام دامنه، پورت (معمولاً ۲۱)، حساب FTP و رمز را وارد کنید و Test Connection را بزنید. TLS با نام و زنجیره معتبر به‌طور معمول کار می‌کند. اگر فقط نام گواهی با نام میزبان متفاوت باشد، اما اعتبار زنجیره، تاریخ اعتبار و وضعیت ابطال توسط سیستم تأیید شده باشد، برنامه ابتدا اتصال را رد و سپس همان گواهی دقیق را بدون وارد کردن SHA و بدون پرسش دوباره امتحان می‌کند. پس از ورود و فهرست موفق رمزنگاری‌شده، اثرانگشت در مقصد موجود ثبت می‌شود؛ برای مقصد تازه، در فرم ثبت و با Save target ذخیره می‌شود. در Deploy مستقیم روی مقصد ذخیره‌شده نیز ثبت گواهی قبل از اولین انتقال انجام می‌شود. نخستین اتصال نام‌نامنطبق به‌اندازهٔ نام رسمی گواهی مطمئن نیست؛ در صورت امکان نام میزبان معرفی‌شده توسط هاست را ترجیح دهید.

اثر انگشت خودکار برای همان مقصد، میزبان، پورت و حساب است و در اتصال‌های بعدی دقیقاً همان گواهی با زنجیره سالم لازم است. گواهی عوض‌شده، منقضی، ابطال‌شده، زنجیره نامعتبر/ناشناخته یا سایر خطاهای سخت خودکار پذیرفته نمی‌شود. پس از تأیید مستقل تغییر گواهی با ارائه‌دهندهٔ هاست، می‌توان در Advanced certificate settings اثرانگشت قبلی را عمداً پاک و Save target کرد، یا اثرانگشت مستقلِ تأیید‌شده را جایگزین کرد. این تنظیم پیشرفته برای گواهی خصوصی است و هیچ پذیرش خودکارِ زنجیره نامعتبر ندارد. برنامه هرگز به FTP ساده برنمی‌گردد؛ انتخاب FTP بدون TLS فقط دستی و با هشدار است.

**رمز ذخیره‌شده:** بعد از Save target، رمز عمداً از فیلد پاک می‌شود و وضعیت «Saved password — leave blank to keep» نمایش داده می‌شود. رمز در فضای محافظت‌شده DPAPI همان کاربر Windows باقی می‌ماند و پس از بازکردن مجدد برنامه، Test Connection و Deploy برای همان میزبان، پورت، حساب و پروتکل بدون ورود مجدد رمز انجام می‌شوند. تغییر مشخصات اتصال نیاز به وارد کردن رمز دارد و اثرانگشت قبلی منتقل نمی‌شود. برای تغییر رمز، فقط رمز جدید را وارد کنید و Save target را بزنید.

ابتدا فقط روی هاست یا مسیر آزمایشی، یک فایل کوچک اضافه/ویرایش کنید و Dry Run، Deploy، History و سناریوی حذف را بررسی کنید. هیچ استقرار production قبل از پذیرش انجام نشود.

### ترمینال

آداپتور native ConPTY اکنون جایگزین stdio تعاملی شده است. سطح فعلی یک transcript محدود و قابل خواندن با ورودی خطی است؛ برای برنامه‌های تمام‌صفحه، رنگ/رندر کامل VT، حالت مخفی ورودی رمز و ویرایش خط در خود terminal هنوز emulator کامل لازم است. روی Windows اجرای git status، echo متن فارسی، Ctrl+C روی دستور طولانی، resize، توقف/راه‌اندازی مجدد و تغییر repository را آزمایش کنید.


## 9. مرور تغییرات پس از Pull نسبت به نسخهٔ مستقر

در فضای Review changes، ابتدا **Git Fetch** را بزنید؛ تعداد کامیت‌های ورودی/خروجی و اختلاف فایل‌های ورودی را می‌بینید، اما فایل محلی یا مقصد تغییر نمی‌کند. **Git Pull** فقط به‌صورت fast-forward اجرا می‌شود و اختلاف دقیق HEAD قبل و بعد را نشان می‌دهد. تغییرات tracked و تعارض مانع Pull هستند؛ فایل‌های untracked مثل تنظیمات محلی IDE در گزارش ورودی/دریافتی نمایش داده نمی‌شوند. هیچ stash، reset یا upload خودکاری انجام نمی‌شود.

برای ارسال تمام تغییرات انباشته از آخرین استقرار، مقصد را انتخاب کنید و **Load deployed SHA** یا SHA کامل واقعی را وارد کرده، **Compare deployed** را بزنید. **Register deployed SHA** فقط با تأیید شما ثبت می‌شود. در گزارش Pull صرف، مبنای مقصد خودکار جلو نمی‌رود؛ HEAD قبل از Pull الزاماً نسخهٔ مستقر نیست. در مقایسهٔ مبنای ثبت‌شده، فقط انتقال کامل و موفق تمام تغییرات می‌تواند مبنا را جلو ببرد.

**Local changes** نمای جداگانهٔ Stage/Unstage/Commit است و به صف ارسال مستقیم اضافه نمی‌شود. گزارش Fetch نیز فقط پیش‌نمایش است. برای ارسال، در گزارش Pull یا Compare deployed فایل‌ها را انتخاب کنید، Queue selected و Dry Run را بزنید و مسیر مقصد هر عملیات را بررسی کنید. خروجی‌های build را صریحاً از بخش Deploy Queue انتخاب کنید. انتقال واقعی فقط پس از تأیید جداگانه اجرا می‌شود.

آزمون محلی با دو clone و یک remote آزمایشی: Fetch بدون تغییر HEAD/فایل، Pull با حفظ فایل untracked، تشخیص اختلاف committed، توقف در تغییر tracked و توقف در برخورد فایل untracked با ورودی بررسی شده است. اجرای بصری روی ویندوز و انتقال آزمایشی جداگانه لازم است.

Dry Run اثرانگشت SHA-256 فایل‌های انتخاب‌شده را می‌گیرد. فایل مفقود در پیش‌نمایش قابل مشاهده است اما Deploy را مسدود می‌کند. پیش از اولین انتقال، همهٔ فایل‌ها مجدداً بررسی و با دسترسی فقط‌خواندنی روی ویندوز باز نگه داشته می‌شوند؛ هر تغییر، حذف یا خطای خواندن نیاز به Dry Run جدید دارد. سازگاری قفل خواندن با FTPS واقعی هنوز نیاز به تست ویندوز دارد.

### انتخاب چند کامیت یا فایل در Commit history

- با Ctrl/Shift چند کامیت یا چند فایل یک کامیت را انتخاب کنید و دکمهٔ Collect selected commits یا Collect selected files را بزنید؛ مجموعهٔ انتخاب‌ها هنگام مشاهدهٔ کامیت‌های دیگر باقی می‌ماند.
- Review & queue مسیرهای نهایی بدون تکرار را با نوع Upload/Delete و مقصد نشان می‌دهد. محتوای فایل‌ها همیشه از HEAD فعلیِ checkout شده است، نه نسخهٔ تاریخی کامیت. تغییرات Merge نسبت به والد اول نمایش داده می‌شوند.
- کامیت غیرقابل‌دسترسی از HEAD، فایل tracked با تغییر محلی، تغییر شاخه/HEAD، مسیر حذف‌شده یا بازگردانده‌شده مبهم، و فایل غیرعادی مانند symlink مجاز نیست. فایل untracked نامرتبط مانع نیست.
- پس از تأیید، صف به همان مقصد و HEAD قفل می‌شود. در Deploy queue ابتدا Dry Run و سپس تأیید جداگانهٔ انتقال لازم است. این انتخاب جزئی است و مبنای نسخهٔ مستقر را به‌روزرسانی نمی‌کند. برای تغییر مقصد یا افزودن مسیرهای غیرمرتبط، صف را پاک و دوباره مرور کنید.

### انتقال مستقیم فایل‌های انتخابی Windows

در Review changes، پس از Git Pull یا مقایسهٔ نسخهٔ مستقر، و همچنین در Commit history، فایل‌ها به‌شکل درخت مسیرهای نسبی مخزن دیده می‌شوند. روی پوشه دوبار کلیک کنید تا باز یا بسته شود. با Ctrl/Shift چند فایل یا پوشه را انتخاب کنید؛ انتخاب پوشه تمام فایل‌های تغییریافتهٔ زیر آن را شامل می‌شود. کلید Upload یا راست‌کلیک روی فایل و Upload selected مستقیماً پنجرهٔ انتخاب مقصد و پیش‌نمایش مسیر نهایی هر فایل را نشان می‌دهد. برای انتقال تمام فایل‌های چند کامیت، در تاریخچه کامیت‌ها را انتخاب کنید و Upload commits را بزنید؛ نیازی به Collect نیست.

مقصد را صریحاً انتخاب کنید. فقط پس از مشاهدهٔ مسیرهای نهایی و کلیک Upload انتقال آغاز می‌شود. اگر صف قدیمی وجود داشته باشد، جایگزینی آن نیاز به تیک صریح دارد؛ لغو پنجره صف قبلی را حفظ می‌کند. مسیرهای حذف‌شده (از جمله مبدأ تغییر نام) در انتقال مستقیم حذف نمی‌شوند؛ برای حذف آگاهانه از Advanced queue و Dry Run استفاده کنید. انتقال مستقیم نسخهٔ مستقر را جلو نمی‌برد و فقط فایل‌های موجودِ HEAD را آپلود می‌کند. تغییر شاخه، HEAD، فایل بررسی‌شده، یا مقصد بعد از پیش‌نمایش باعث توقف امن می‌شود. Stop و History مانند قبل در دسترس‌اند.

خروجی‌های بیلد خارج از فایل‌های commit‌شده (مثلاً web/dist) همچنان از Add generated / Add manual path در Deploy queue انتخاب و با Dry Run بررسی می‌شوند؛ هیچ خروجی یا پوشهٔ محلی خودکار به هاست نمی‌رود.

در خود Deploy queue نیز می‌توانید یک یا چند ردیف را انتخاب کنید و Upload selected یا راست‌کلیک را بزنید؛ مسیرهای انتخاب‌نشده حتی اگر نگاشت نداشته باشند در این انتقال بررسی نمی‌شوند. اگر مسیر انتخاب‌شده صرفاً نگاشت مقصد ندارد، در پیش‌نمایش با وضعیت Skip و علت دقیق نشان داده می‌شود و مانع انتقال فایل‌های دارای نگاشت نیست. اگر همهٔ مسیرها فاقد نگاشت باشند، Record skipped files فقط گزارش را ذخیره می‌کند و اتصال شبکه انجام نمی‌شود. برخورد مقصد، نگاشت نامعتبر، مسیر محافظت‌شده و سایر خطاهای ایمنی همچنان مانع انتقال هستند. صف اصلی و مقصد قبلی آن باقی می‌ماند؛ فقط اگر گزینهٔ حذف ردیف‌های موفق را فعال کنید، همان ردیف‌های واقعاً منتقل‌شده از صف کنار می‌روند. Dry Run (all) همچنان کل صف پیشرفته را بررسی می‌کند.

### مرور همهٔ فایل‌های پروژه

از منوی Project files می‌توانید بدون Fetch/Pull همهٔ فایل‌های محلی مخزن را ببینید، از جمله فایل‌های نادیده‌گرفته‌شده توسط Git، فایل مخفی مانند .htaccess و خروجی‌های web/dist. فلش کنار پوشه فقط همان سطح را باز می‌کند؛ پوشه‌های بزرگ مانند node_modules یا vendor خودکار پیمایش نمی‌شوند. چند فایل را با Ctrl/Shift انتخاب کنید؛ انتخاب در پوشه‌های بسته باقی می‌ماند و تعداد کل انتخاب‌شده بالای فهرست مشخص است. چک‌باکس کنار پوشه تمام فایل‌های مجاز زیر آن، حتی فایل‌های مخفی و پوشه‌های بسته، را انتخاب می‌کند؛ انتخاب ناقص با مربع/خط وسط مشخص می‌شود و برداشتن تیک همهٔ فایل‌های زیر پوشه را از انتخاب خارج می‌کند. پیمایش بزرگ قابل لغو است و اگر بیش از ۱۰٬۰۰۰ فایل یا پوشه باشد یا خطای دسترسی رخ دهد، انتخاب ناقص انجام نمی‌شود. Clear selection همهٔ انتخاب‌ها را پاک می‌کند.

Upload selected یا راست‌کلیک روی فایل، مقصد و مسیر دقیق هر فایل را نشان می‌دهد. Add selected to Deploy فقط فایل‌های انتخاب‌شده را به صف بررسی می‌افزاید و هیچ انتقالی انجام نمی‌دهد؛ سپس مقصد، Dry Run و تأیید نهایی را انجام دهید. فایل‌ها لازم نیست commit شده باشند. فایل‌های حساس مثل .env و کلیدها با نام مشخص نمایش داده می‌شوند و برای انتقال آنها تأیید صریح جداگانه لازم است؛ مراقب مسیرهای عمومی باشید. محدودیت قبلی نگاشت پوشه‌ها برای فایل محیطی .env همچنان اعمال می‌شود و آن را از مسیرهای نگاشت‌شده منتقل نمی‌کند. Git metadata و لینک‌های نمادین/junction عمداً خارج از مرور و انتقال هستند. نگاشت نامعتبر یا برخورد مقصد مانع آپلود است. تغییر محتوای فایل بعد از پیش‌نمایش، انتقال را متوقف می‌کند. این مسیر صف پیشرفته و مقصد قبلی آن را عوض نمی‌کند و نسخهٔ مستقر را جلو نمی‌برد.

### مرور فشردهٔ تاریخچهٔ Commit

در Commit history، انتخاب ref فقط تاریخچه را مرور می‌کند و شاخهٔ محلی را عوض نمی‌کند. فهرست کامیت‌ها با سطرهای فشردهٔ عنوان، نویسنده، تاریخ و SHA و درخت فایل‌های تغییرکردهٔ کامیت انتخابی تمام ارتفاع صفحه را استفاده می‌کنند. Ctrl/Shift برای چند انتخاب همچنان فعال است؛ تعداد کامیت‌ها و فایل‌های انتخابی جدا نمایش داده می‌شود. Queue options عملیات جمع‌آوری چند کامیت/فایل و صف پیشرفته را در یک منوی کوچک نگه می‌دارد. دکمهٔ Upload commits/files همچنان ابتدا مقصد و مسیر نهایی فایل‌های HEAD را نشان می‌دهد.

برای بررسی Diff، روی یک فایل دوبار کلیک کنید یا View diff را بزنید؛ پنجرهٔ جداگانهٔ فقط خواندنی SHA دقیق، مسیر و وضعیت فایل را نشان می‌دهد و با Close یا Escape بسته می‌شود. در تغییر نام، مسیر قدیمی و جدید در همان Diff بررسی می‌شوند؛ حذف فایل نیز Diff همان کامیت را نشان می‌دهد. دوبار کلیک روی پوشه فقط درخت را باز یا بسته می‌کند.

در Dry Run پیشرفته و Upload مستقیم، فایل‌های فاقد نگاشت به مقصد نه به ریشهٔ هاست منتقل می‌شوند و نه موفق محسوب می‌شوند. اگر حتی یک مسیر Skip باشد، حذف‌های راه دور نیز معوق می‌مانند تا حذف با انتقال ناقص اشتباه نشود. پس از تأیید، تعداد فایل‌های منتقل‌شده، ردشده، ناموفق و متوقف‌شده در نتیجه و از طریق View report/Deployment history با مسیر محلی و علت دقیق هر فایل قابل دیدن است. فقط انتقال موفق واقعی می‌تواند از صف حذف شود؛ فایل‌های ردشده باقی می‌مانند و نسخهٔ مستقر در استقرار ناقص پیش نمی‌رود.
