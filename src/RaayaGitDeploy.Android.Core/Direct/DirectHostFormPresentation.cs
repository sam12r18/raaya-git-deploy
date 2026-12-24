using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>UI validation only; the canonical path mapping and deployment policies remain authoritative.</summary>
public static class DirectHostFormPresentation
{
    public static bool CanPaste(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= 8192 && !text.Any(char.IsControl);

    public static string? MappingError(string text, string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !root.Trim().StartsWith('/'))
            return "ریشه اتصال باید با / شروع شود.";
        if (string.IsNullOrWhiteSpace(text))
            return "حداقل یک نگاشت مسیر وارد کنید؛ برای کل مخزن از . استفاده کنید.";
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split("=>", StringSplitOptions.TrimEntries);
            if (fields.Length != 2 || string.IsNullOrWhiteSpace(fields[0]))
                return "هر نگاشت باید به شکل پوشه پروژه => /مسیر هاست باشد.";
            if (!fields[1].StartsWith('/'))
                return "مسیر مقصد هاست باید با / شروع شود؛ مانند /public_html.";
        }
        try
        {
            _ = DeploymentPathMappings.Parse(text, root);
            return null;
        }
        catch (ArgumentException)
        {
            return "نگاشت نامعتبر است؛ مسیر پروژه نسبی و یکتا باشد و مقصد داخل ریشه اتصال قرار بگیرد.";
        }
    }
}
