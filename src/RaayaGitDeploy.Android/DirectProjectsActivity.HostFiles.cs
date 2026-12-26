using global::Android.App;
using global::Android.Text;
using global::Android.Views;
using global::Android.Widget;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android;

public sealed partial class DirectProjectsActivity
{
    private async Task OpenHostFilesAsync(CancellationToken ct)
    {
        var project=_project??throw new InvalidOperationException("ابتدا پروژه را انتخاب کنید.");
        var target=project.ResolveTarget(_servers)??throw new InvalidOperationException("مقصد اختصاصی پروژه را ذخیره کنید.");
        async Task<ServerProfile> Resolve(CancellationToken token)
        {
            if(_project?.Id!=project.Id||_project.Repository!=project.Repository)
                throw new InvalidOperationException("پروژه تغییر کرده است. مرورگر هاست را دوباره باز کنید.");
            var saved=(await _workspace.LoadAsync(token)).SingleOrDefault(p=>p.Id==project.Id&&p.Repository==project.Repository);
            return saved?.ResolveTarget(await _profiles.LoadAsync(token))??throw new InvalidOperationException("مقصد پروژه دیگر معتبر نیست.");
        }
        var host=new RemoteProjectFileWorkspace(target,_transport,Resolve);
        var directory=host.Root;
        while(!ct.IsCancellationRequested)
        {
            var entries=await host.ListAsync(directory,ct);
            var choices=entries.Take(500).ToArray();
            var hasParent=directory!=host.Root;
            var rows=(hasParent?new[]{"↑ پوشه بالاتر"}:Array.Empty<string>()).Concat(
                choices.Select(e=>(e.Kind==RemoteEditorEntryKind.Directory?"▸  ":"    ")+e.Name)).ToArray();
            if(rows.Length==0)rows=["پوشه خالی یا بدون مورد قابل تأیید"];
            var selection=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration=ct.Register(()=>selection.TrySetCanceled(ct));
            var dialog=DialogBuilder().SetTitle($"فایل‌های هاست · {choices.Length}/{entries.Count}")
                .SetItems(rows,(_,e)=>selection.TrySetResult(e.Which))
                .SetNegativeButton("بستن",(_,_)=>selection.TrySetResult(-1)).Create()!;
            dialog.DismissEvent+=(_,_)=>selection.TrySetResult(-1);
            dialog.Show();
            int chosen;
            try{chosen=await selection.Task;}
            finally{dialog.Dismiss();}
            if(chosen<0)break;
            if(hasParent&&chosen==0){directory=MappingFolderPaths.RemoteParent(directory);continue;}
            var index=chosen-(hasParent?1:0);
            if(index<0||index>=choices.Length)break;
            var entry=choices[index];
            var path=MappingFolderPaths.RemoteChild(directory,entry.Name);
            if(entry.Kind==RemoteEditorEntryKind.Directory){directory=path;continue;}
            if(RemoteEditorPaths.IsSensitive(path)&&
                !await HostConfirmAsync("فایل حساس هاست","ممکن است این فایل حاوی رمز عبور باشد. مقادیر فقط در صفحه محلی و حافظه موقت دیده می‌شوند؛ هیچ کپی محلی یا گیت ایجاد نمی‌شود.","نمایش فایل",ct,true))continue;
            var document=await host.OpenAsync(path,ct);
            await HostEditAsync(host,target,document,ct);
        }
    }

    private async Task<bool> HostConfirmAsync(string title,string message,string action,CancellationToken ct,bool sensitive)
    {
        var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=ct.Register(()=>result.TrySetCanceled(ct));
        var dialog=DialogBuilder().SetTitle(title).SetMessage(message).SetPositiveButton(action,(_,_)=>result.TrySetResult(true))
            .SetNegativeButton("انصراف",(_,_)=>result.TrySetResult(false)).Create()!;
        dialog.DismissEvent+=(_,_)=>result.TrySetResult(false);
        if(sensitive)dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        dialog.Show();
        if(sensitive)dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        try{return await result.Task;}
        finally{dialog.Dismiss();}
    }

    private async Task HostEditAsync(RemoteProjectFileWorkspace host,ServerProfile target,RemoteEditorDocument document,CancellationToken ct)
    {
        var panel=Column();panel.SetPadding(Dp(12),Dp(8),Dp(12),Dp(8));
        panel.AddView(Ltr($"{target.Host}:{target.Port}\n{document.Path}",12,false));
        panel.AddView(Text(host.CanAttemptAtomicSave?(document.Sensitive?
            "فایل حساس: فقط روی هاست. دو مرحله تأیید؛ ذخیره تنها با مجوز خصوصی 0600 و مالکیت یکسان.":"ویرایش روی هاست؛ هیچ فایل محلی یا کامیتی ایجاد نمی‌شود."):
            "ذخیره مستقیم FTPS غیراتمی است؛ قطع ارتباط ممکن است فایل را ناقص کند. فایل حساس فقط روی هاست می‌ماند.",12,true));
        var edit=new EditText(this){Text=document.Text,TextSize=12,Typeface=global::Android.Graphics.Typeface.Monospace,
            InputType=InputTypes.ClassText|InputTypes.TextFlagMultiLine|InputTypes.TextFlagNoSuggestions,
            Gravity=GravityFlags.Left|GravityFlags.Top,TextDirection=TextDirection.Ltr,SaveEnabled=false};
        edit.SetSingleLine(false);edit.SetHorizontallyScrolling(true);edit.Enabled=host.CanAttemptSave;
        if(global::Android.OS.Build.VERSION.SdkInt>=global::Android.OS.BuildVersionCodes.O)
            edit.ImportantForAutofill=ImportantForAutofill.NoExcludeDescendants;
        panel.AddView(edit,new LinearLayout.LayoutParams(-1,Dp(320)));
        var result=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=ct.Register(()=>result.TrySetCanceled(ct));
        var builder=DialogBuilder().SetTitle("فایل روی هاست").SetView(panel).SetNegativeButton("بستن",(_,_)=>result.TrySetResult(null));
        if(host.CanAttemptSave)builder.SetPositiveButton("بازبینی ذخیره",(_,_)=>result.TrySetResult(edit.Text??""));
        var dialog=builder.Create()!;
        dialog.DismissEvent+=(_,_)=>result.TrySetResult(null);
        if(document.Sensitive)dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        dialog.Show();
        if(document.Sensitive)dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        string? edited;
        try{edited=await result.Task;}
        finally{edit.Text="";dialog.Dismiss();}
        if(edited is null||!host.CanAttemptSave)return;
        var review=host.PrepareReview(document,edited);
        var actual=review.RevealInLocalUi();
        if(!await HostConfirmAsync("بازبینی تغییرات دقیق","مقادیر قبل و بعد فقط در همین صفحه نمایش داده می‌شوند.\n\n"+actual,"ادامه",ct,document.Sensitive))return;
        host.ConfirmFirstReview(review);
        if(!await HostConfirmAsync("تأیید نهایی ذخیره روی هاست",$"{target.DisplayName}\n{target.Host}:{target.Port}\n{document.Path}\n\n"+
            actual+"\n\n"+(host.CanAttemptAtomicSave?
            "فایل اصلی دوباره مقایسه می‌شود؛ جایگزینی اتمی SFTP در صورت پشتیبانی سرور انجام می‌شود. در صورت تغییر همزمان روی سرور، تضمین CAS وجود ندارد."+(document.Sensitive?" فایل موقت خصوصی در همان پوشه ساخته می‌شود؛ فقط در صورتی ادامه دهید که پوشه از وب عمومی قابل دسترسی نباشد.":""):
            "در FTPS فایل اصلی دوباره مقایسه و مستقیماً بازنویسی و سپس بازخوانی می‌شود. ذخیره غیراتمی است؛ قطع ارتباط ممکن است فایل مقصد را ناقص یا خراب کند. تغییر همزمان ممکن است. تلاش مجدد یا بازگردانی خودکار نداریم. برنامه مجوزهای فایل را تغییر نمی‌دهد، اما حفظ مالکیت و مجوز توسط سرور قابل تضمین نیست."+(document.Sensitive?" فقط اگر فایل خصوصی است و از وب عمومی قابل دسترسی نیست ادامه دهید. هیچ فایل موقت یا کپی محلی یا گیت ایجاد نمی‌شود.":"")),"ذخیره روی هاست",ct,document.Sensitive))return;
        var outcome=await host.SaveReviewedAsync(review,edited,true,ct);
        Result(outcome==RemoteEditorSaveState.Verified?"فایل هاست ذخیره و بازخوانی شد؛ هیچ کپی محلی یا کامیتی ایجاد نشد. برای وضعیت انتشار دوباره بررسی کنید.":"تغییری برای ذخیره وجود نداشت.");
    }
}
