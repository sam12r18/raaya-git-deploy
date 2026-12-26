using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>UI validation only; the canonical path mapping and deployment policies remain authoritative.</summary>
public static class DirectHostFormPresentation
{
    /// <summary>Do not silently select a different connection when a project has no matching saved host.</summary>
    public static ServerProfile? FindSelectedHost(IReadOnlyList<ServerProfile> hosts, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var matches=hosts.Where(h=>!h.UsesProjectDestination && h.Id==id).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }

    public static string ConnectionSummary(ServerProfile host) => $"{host.Transport.ToString().ToUpperInvariant()} · {host.Host}:{host.Port} · {host.Username}";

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
