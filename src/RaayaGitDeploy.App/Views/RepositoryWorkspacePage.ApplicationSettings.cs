using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Settings;
using RaayaGitDeploy.Infrastructure.Settings;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly JsonDesktopWorkspacePreferencesStore _applicationPreferencesStore = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaayaGitDeploy", "application-settings.json"));
    private DesktopWorkspacePreferences _applicationPreferences = DesktopWorkspacePreferences.Defaults;

    private void InitializeApplicationSettings()
    {
        _applicationPreferences = _applicationPreferencesStore.Load();
        ApplyApplicationPreferences(_applicationPreferences);
    }

    private void PopulateApplicationSettings(DesktopWorkspacePreferences preferences)
    {
        ApplicationThemeChoice.SelectedIndex = (int)preferences.Appearance;
        ApplicationExpandNavigation.IsChecked = preferences.ExpandNavigationOnWideWindows;
        ApplicationSettingsStatus.Severity = InfoBarSeverity.Informational;
        ApplicationSettingsStatus.Message = "Preferences apply only when saved.";
    }

    private void ApplyApplicationPreferences(DesktopWorkspacePreferences preferences)
    {
        var theme = preferences.Appearance switch
        {
            DesktopWorkspaceAppearance.Light => ElementTheme.Light,
            DesktopWorkspaceAppearance.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        RequestedTheme = theme;
        if (XamlRoot?.Content is FrameworkElement root && !ReferenceEquals(root, this))
            root.RequestedTheme = theme;
        _navigationLayout.SetWideExpanded(preferences.ExpandNavigationOnWideWindows);
        UpdateNavigationWidth();
    }

    private void ApplicationSettingsSave_Click(object sender, RoutedEventArgs e)
    {
        if (ApplicationThemeChoice.SelectedIndex < 0 || !Enum.IsDefined((DesktopWorkspaceAppearance)ApplicationThemeChoice.SelectedIndex)) return;
        var preferences = new DesktopWorkspacePreferences((DesktopWorkspaceAppearance)ApplicationThemeChoice.SelectedIndex, ApplicationExpandNavigation.IsChecked == true);
        try
        {
            _applicationPreferencesStore.Save(preferences);
            _applicationPreferences = preferences;
            ApplyApplicationPreferences(preferences);
            ApplicationSettingsStatus.Severity = InfoBarSeverity.Success;
            ApplicationSettingsStatus.Message = "Application preferences saved for this device.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ApplicationSettingsStatus.Severity = InfoBarSeverity.Error;
            ApplicationSettingsStatus.Message = "Application preferences could not be saved. No saved preference was changed.";
        }
    }

    private void ApplicationSettingsDefaults_Click(object sender, RoutedEventArgs e)
    {
        PopulateApplicationSettings(DesktopWorkspacePreferences.Defaults);
        ApplicationSettingsStatus.Message = "Defaults selected. Save preferences to apply them.";
    }

    private void OpenTransferQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_projectSettingsOpen || _projectInitializing || ViewModel.RepositoryPath is null) return;
        // Navigation only, including during an active transfer. Loading the queue's
        // server data remains subject to its existing operation guards.
        HistoryQueueFlyout.Hide();
        NavigateToSection(WorkspaceSection.DeployQueue);
    }
}
