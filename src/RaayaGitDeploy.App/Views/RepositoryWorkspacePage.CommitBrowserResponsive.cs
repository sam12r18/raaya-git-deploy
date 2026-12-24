using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly CommitWorkbenchLayout _commitPaneLayout = new();
    private readonly WorkbenchNavigationLayout _navigationLayout = new(expandedWide:false);

    // The page is hosted directly inside MainWindow, not navigated through a Frame.
    // Use real size-change events rather than OnNavigatedTo/From, which never run in that host.
    private void InitializeResponsiveLayout()
    {
        ProjectHeaderLayout.SizeChanged += (_, e) => ApplyProjectHeaderLayout(e.NewSize.Width);
        WorkbenchLayout.SizeChanged += (_, e) => ApplyNavigationLayout(e.NewSize.Width);
        CommitsWorkspace.SizeChanged += (_, e) => ApplyCommitBrowserResponsiveLayout(e.NewSize.Width);
        ServersWorkspace.SizeChanged += (_, e) => ApplyServersResponsiveLayout(e.NewSize.Width);
        DeploymentReviewPanes.SizeChanged += (_, e) => ApplyDeploymentResponsiveLayout(e.NewSize.Width);
        ChangesReviewPanes.SizeChanged += (_, e) => ApplyTwoPaneLayout(ChangesReviewPanes, ChangesDetailPane, e.NewSize.Width, 700);
        CommandsWorkspace.SizeChanged += (_, e) => ApplyTwoPaneLayout(CommandsWorkspace, CommandsDetailPane, e.NewSize.Width, 650);
        HistoryPanes.SizeChanged += (_, e) => ApplyTwoPaneLayout(HistoryPanes, HistoryDetailPane, e.NewSize.Width, 650);
        Loaded += (_, _) =>
        {
            ApplyProjectHeaderLayout(ProjectHeaderLayout.ActualWidth);
            ApplyNavigationLayout(WorkbenchLayout.ActualWidth);
            ApplyCommitBrowserResponsiveLayout(CommitsWorkspace.ActualWidth);
            ApplyServersResponsiveLayout(ServersWorkspace.ActualWidth);
            ApplyDeploymentResponsiveLayout(DeploymentReviewPanes.ActualWidth);
            ApplyTwoPaneLayout(ChangesReviewPanes, ChangesDetailPane, ChangesReviewPanes.ActualWidth, 700);
            ApplyTwoPaneLayout(CommandsWorkspace, CommandsDetailPane, CommandsWorkspace.ActualWidth, 650);
            ApplyTwoPaneLayout(HistoryPanes, HistoryDetailPane, HistoryPanes.ActualWidth, 650);
        };
    }

    private void ApplyProjectHeaderLayout(double width)
    {
        if (width <= 0) return;
        var compact = width < 640;
        Grid.SetRow(ProjectHeaderBranch, compact ? 1 : 0);
        Grid.SetColumn(ProjectHeaderBranch, compact ? 0 : 2);
        Grid.SetColumnSpan(ProjectHeaderBranch, compact ? 2 : 1);
        Grid.SetRow(ProjectHeaderHead, compact ? 1 : 0);
        Grid.SetColumn(ProjectHeaderHead, compact ? 2 : 3);
        Grid.SetColumnSpan(ProjectHeaderHead, compact ? 2 : 1);
        Grid.SetColumnSpan(ProjectHeaderPath, compact ? 3 : 1);
        ProjectHeaderLayout.RowDefinitions[1].Height = compact ? GridLength.Auto : new GridLength(0);
    }

    private void ApplyNavigationLayout(double width)
    {
        _navigationLayout.UpdateViewport(width);
        UpdateNavigationWidth();
    }

    private void WorkbenchNavigationToggle_Click(object sender, RoutedEventArgs e)
    {
        _navigationLayout.Toggle();
        UpdateNavigationWidth();
    }

    private void UpdateNavigationWidth()
    {
        var expanded = _navigationLayout.IsExpanded;
        WorkbenchNavigationShell.Width = expanded ? 220 : 54;
        var visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        NavProjectsLabel.Visibility = NavProjectFilesLabel.Visibility = NavHeaderLabel.Visibility = NavChangesLabel.Visibility = NavServersLabel.Visibility =
            NavDeployQueueLabel.Visibility = NavHistoryLabel.Visibility = NavCommitsLabel.Visibility =
            NavTerminalLabel.Visibility = NavCommandsLabel.Visibility = visibility;
        var action = expanded ? "Collapse navigation" : "Expand navigation";
        ToolTipService.SetToolTip(WorkbenchNavigationToggle, action);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WorkbenchNavigationToggle, action);
    }

    private void ApplyCommitBrowserResponsiveLayout(double width)
    {
        if(width<=0)return;
        ApplyCommitPaneWidths(_commitPaneLayout.Arrange(width));
        CommitBrowserHorizontalScroll.HorizontalScrollMode=width<CommitWorkbenchLayout.MinWidth?ScrollMode.Enabled:ScrollMode.Disabled;
        ApplyHistoryHeaderLayout(width);
    }

    private void ApplyHistoryHeaderLayout(double width)
    {
        if(HistoryTitleLayout is null||HistoryActionLayout is null)return;
        var titleWrap=width<630;
        HistorySelectedRefLabel.MaxWidth=titleWrap?120:190;
        Grid.SetRow(HistorySettingsActions,titleWrap?1:0);
        Grid.SetColumn(HistorySettingsActions,titleWrap?0:1);
        HistoryTitleLayout.RowDefinitions[1].Height=titleWrap?GridLength.Auto:new GridLength(0);
        var wrapAll=width<600;
        var wrapLocal=width<880;
        Grid.SetRow(HistorySwitchActions,wrapAll?1:0);
        Grid.SetColumn(HistorySwitchActions,wrapAll?0:1);
        Grid.SetColumnSpan(HistorySwitchActions,wrapAll?3:1);
        Grid.SetRow(HistoryLocalActions,wrapAll?2:wrapLocal?1:0);
        Grid.SetColumn(HistoryLocalActions,wrapLocal?0:2);
        Grid.SetColumnSpan(HistoryLocalActions,wrapLocal?3:1);
        HistoryActionLayout.RowDefinitions[1].Height=wrapLocal?GridLength.Auto:new GridLength(0);
        HistoryActionLayout.RowDefinitions[2].Height=wrapAll?GridLength.Auto:new GridLength(0);
    }

    private void ApplyCommitPaneWidths(CommitWorkbenchColumns columns)
    {
        CommitBrowserPanes.Width=columns.Width;
        CommitBrowserPanes.ColumnDefinitions[0].Width=new GridLength(columns.Branches);
        CommitBrowserPanes.ColumnDefinitions[2].Width=new GridLength(columns.Commits);
        CommitBrowserPanes.ColumnDefinitions[4].Width=new GridLength(columns.Paths);
    }

    private void CommitLeftSplitter_DragDelta(object sender,DragDeltaEventArgs e)=>
        ApplyCommitPaneWidths(_commitPaneLayout.DragLeft(e.HorizontalChange,CommitsWorkspace.ActualWidth));

    private void CommitRightSplitter_DragDelta(object sender,DragDeltaEventArgs e)=>
        ApplyCommitPaneWidths(_commitPaneLayout.DragRight(e.HorizontalChange,CommitsWorkspace.ActualWidth));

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


    private static void ApplyTwoPaneLayout(Grid grid, FrameworkElement detail, double width, double threshold)
    {
        if (width <= 0) return;
        var narrow = width < threshold;
        Grid.SetColumn(detail, narrow ? 0 : 1);
        Grid.SetRow(detail, narrow ? 1 : 0);
        grid.ColumnDefinitions[0].Width = new GridLength(narrow ? 1 : 4, GridUnitType.Star);
        grid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(6, GridUnitType.Star);
        grid.RowDefinitions[0].Height = new GridLength(narrow ? 3 : 1, GridUnitType.Star);
        grid.RowDefinitions[1].Height = narrow ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    }

}
