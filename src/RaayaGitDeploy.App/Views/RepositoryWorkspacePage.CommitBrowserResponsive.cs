using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private bool? _compactNavigation;

    // The page is hosted directly inside MainWindow, not navigated through a Frame.
    // Use real size-change events rather than OnNavigatedTo/From, which never run in that host.
    private void InitializeResponsiveLayout()
    {
        WorkbenchLayout.SizeChanged += (_, e) => ApplyNavigationLayout(e.NewSize.Width);
        WorkbenchNavigation.PaneOpened += (_, _) => UpdateNavigationWidth();
        WorkbenchNavigation.PaneClosed += (_, _) => UpdateNavigationWidth();
        CommitsWorkspace.SizeChanged += (_, e) => ApplyCommitBrowserResponsiveLayout(e.NewSize.Width);
        ServersWorkspace.SizeChanged += (_, e) => ApplyServersResponsiveLayout(e.NewSize.Width);
        DeploymentReviewPanes.SizeChanged += (_, e) => ApplyDeploymentResponsiveLayout(e.NewSize.Width);
        Loaded += (_, _) =>
        {
            ApplyNavigationLayout(WorkbenchLayout.ActualWidth);
            ApplyCommitBrowserResponsiveLayout(CommitsWorkspace.ActualWidth);
            ApplyServersResponsiveLayout(ServersWorkspace.ActualWidth);
            ApplyDeploymentResponsiveLayout(DeploymentReviewPanes.ActualWidth);
        };
    }

    private void ApplyNavigationLayout(double width)
    {
        if (width <= 0) return;
        var compact = width < 1000;
        if (_compactNavigation != compact)
        {
            _compactNavigation = compact;
            WorkbenchNavigation.IsPaneOpen = !compact;
        }
        UpdateNavigationWidth();
    }

    private void UpdateNavigationWidth() =>
        WorkbenchNavigation.Width = WorkbenchNavigation.IsPaneOpen ? 220 : 48;

    private void ApplyCommitBrowserResponsiveLayout(double width)
    {
        if (width <= 0) return;
        var narrow = width < 760;
        Grid.SetRow(CommitDetailPane, narrow ? 1 : 0);
        Grid.SetColumn(CommitDetailPane, narrow ? 0 : 1);
        CommitBrowserPanes.ColumnDefinitions[0].Width = new GridLength(narrow ? 1 : 5, GridUnitType.Star);
        CommitBrowserPanes.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(7, GridUnitType.Star);
        CommitBrowserPanes.RowDefinitions[0].Height = new GridLength(narrow ? 2 : 1, GridUnitType.Star);
        CommitBrowserPanes.RowDefinitions[1].Height = narrow ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
    }

    private void ApplyServersResponsiveLayout(double width)
    {
        if (width <= 0) return;
        var compact = width < 760;
        ServersWorkspace.ColumnDefinitions[0].MinWidth = compact ? 100 : 220;
        ServersWorkspace.ColumnDefinitions[1].MinWidth = compact ? 160 : 320;
    }

    private void ApplyDeploymentResponsiveLayout(double width)
    {
        if (width <= 0) return;
        var narrow = width < 720;
        Grid.SetColumn(DeployPreviewPane, narrow ? 0 : 1);
        Grid.SetRow(DeployPreviewPane, narrow ? 1 : 0);
        DeploymentReviewPanes.ColumnDefinitions[0].Width = new GridLength(narrow ? 1 : 4, GridUnitType.Star);
        DeploymentReviewPanes.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(6, GridUnitType.Star);
        DeploymentReviewPanes.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        DeploymentReviewPanes.RowDefinitions[1].Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

}
