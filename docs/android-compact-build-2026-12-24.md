# بهینه‌سازی بسته نصب اندروید (نسخه آزمایشی ۱.۰.۱۰)

## یافته‌ها

نسخه ۱.۰.۹ در مرحله Installing گوشی کاربر متوقف گزارش شد. این گزارش با کرش زمان اجرای ۱.۰.۶/۱.۰.۷ متفاوت است؛ علت دقیق توقف نصب هنوز از Package Installer/ADB دریافت نشده است. APK نسخه ۱.۰.۹ با نسخه‌های قبلی تقریباً هم‌حجم بود. پس افزودن حساب گیت‌هاب به تنهایی دلیل اثبات‌شده برای توقف نصب نیست.

| معیار | 1.0.9 (build 10) | 1.0.10 compact (build 11) |
| --- | ---: | ---: |
| APK bytes | 24,201,776 | 8,088,112 |
| Native payload uncompressed bytes | 33,149,584 | 12,184,560 |
| Managed assembly blob bytes (uncompressed) | 26,716,000 | 6,465,880 |

کاهش حجم دانلود ۶۶٫۶٪ و کاهش حجم داده‌های native قابل استخراج ۶۳٫۲٪ است. زمان نصب واقعی یا فضای نهایی مصرفی دستگاه هنوز اندازه‌گیری نشده است. Mono.Android.dll از حدود ۴۱٫۶ MB به حدود ۰٫۶۷ MB رسیده؛ پکیج‌های رمزنگاری و انتقال فایل حذف نشده‌اند. چهار اسمبلی پروژه در خروجی linker با اسمبلی ورودی بایت‌به‌بایت برابر بودند.

## روش ساخت

پروفایل آزمایشی release-only با `RaayaCompactAndroidBuild=true`، `PublishTrimmed=true` و `TrimMode=partial` فعال می‌شود؛ پیش‌فرض همچنان بدون trimming است تا پذیرش گوشی انجام شود. JSON reflection فعال، AOT خاموش، و AndroidEnableMarshalMethods=false باقی می‌مانند. شناسه بسته آزمایشی و امضای قبلی ثابت‌اند.

```powershell
dotnet build src/RaayaGitDeploy.Android/RaayaGitDeploy.Android.csproj -c Release -r android-arm64 -p:RaayaCompactAndroidBuild=true -p:AndroidPackageFormats=apk -p:ApplicationId=ir.raaya.gitdeploy.test -p:ApplicationVersion=11 -p:ApplicationDisplayVersion=1.0.10
```

خروجی آزمایشی ارائه‌شده با همان تنظیمات trimming از AAB و bundletool universal ساخته شد، با SDK 10.0.301 و Android workload 36.1.2. در محیط ساخت ابری، ComputeManagedAssemblies/ILLink با task host خارج از فرایند خطای MSB4216 داشت؛ برای آزمایش محلی، همان ILLink.Tasks.dll نسخه 10.0.9 با UsingTask Override در CustomAfterMicrosoftCommonTargets به‌صورت in-process اجرا شد. هیچ تغییری در کتابخانه یا SDK اعمال نشد، و override جزو تنظیمات پروژه نیست. استفاده از مسیر استاندارد SDK در CI و دستگاه توسعه باید مجدداً تأیید شود.

## کنترل کیفیت

- آزمون سیاست پروفایل هنگام نبود گزینه fail شد، سپس برای Release compact، Release معمولی و Debug پاس شد.
- ۱۴۰ آزمون Android.Core: صفر خطا و شکست.
- بررسی ساختار راه‌اندازی JNI (ثبت پویا دقیق onCreate)، ZIP CRC، امضا و بسته ARM64 سالم. هش فایل: `e367885f79b3281cf298b48db7250a2dcf5ae39c99c90d16c35511a4f0cf54aa`.
- `scripts/verify-android-compact-profile.py --apk <apk>` بودجه آزمایشی ۱۲ MiB برای APK و ۲۰ MiB برای native payload را کنترل می‌کند. `scripts/verify-android-launch-binding.py` مستقل اجرا شود.
- آزمایش واقعی هنوز ضروری است: نصب روی نسخه قبلی بدون حذف داده‌ها، شروع سرد، بازکردن پروژه قدیمی، ذخیره تنظیمات و رمز دستگاه، اتصال حساب گیت‌هاب، بارگیری مخزن، Git/FTP/FTPS/SFTP و تاریخچه. اگر مرحله نصب باز هم طول کشید، از ADB روی USB با `adb -d install -r <apk>` نتیجه صریح نصب و مدت را ثبت کنید؛ حفاظت‌ها و داده برنامه را حذف نکنید.
- تا پذیرش دستگاه، compact پیش‌فرض تولید نیست و راه‌اندازی/نصب واقعی یا تسریع آن تأیید نشده است. میزبان‌های پروژه و نسخه ویندوز تغییر نکرده‌اند.

مرجع رسمی: https://learn.microsoft.com/dotnet/maui/migration/android-projects و https://learn.microsoft.com/dotnet/android/building-apps/build-properties
