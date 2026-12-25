namespace RaayaGitDeploy.Core.Settings;

public enum DesktopWorkspaceAppearance
{
    Light,
    Dark,
    System
}

/// <summary>Device-local UI preferences; never holds repositories, destinations or credentials.</summary>
public sealed record DesktopWorkspacePreferences(DesktopWorkspaceAppearance Appearance, bool ExpandNavigationOnWideWindows)
{
    public static DesktopWorkspacePreferences Defaults { get; } = new(DesktopWorkspaceAppearance.Light, false);
}
