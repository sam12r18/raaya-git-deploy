using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class WorkbenchNavigationLayoutTests
{
    [Fact]
    public void StartsExpandedEvenBeforeMeasuredAndStaysExpandedOnDesktop()
    {
        var layout = new WorkbenchNavigationLayout();
        Assert.True(layout.IsExpanded);
        layout.UpdateViewport(0);
        layout.UpdateViewport(double.NaN);
        layout.UpdateViewport(1908);
        layout.UpdateViewport(1000);
        Assert.True(layout.IsExpanded);
    }

    [Fact]
    public void OnlyNarrowOuterViewportUsesCompactInitialState()
    {
        var layout = new WorkbenchNavigationLayout();
        layout.UpdateViewport(759);
        Assert.False(layout.IsExpanded);
        layout.UpdateViewport(760);
        Assert.True(layout.IsExpanded);
    }

    [Fact]
    public void ApplicationPreferenceUpdatesWideLayoutWithoutOverwritingNarrowChoice()
    {
        var layout = new WorkbenchNavigationLayout(expandedWide: false);
        layout.UpdateViewport(500);
        Assert.False(layout.IsExpanded);
        layout.SetWideExpanded(true);
        Assert.False(layout.IsExpanded);
        layout.UpdateViewport(1200);
        Assert.True(layout.IsExpanded);
        layout.UpdateViewport(500);
        layout.Toggle();
        Assert.True(layout.IsExpanded);
        layout.SetWideExpanded(false);
        Assert.True(layout.IsExpanded);
        layout.UpdateViewport(1200);
        Assert.False(layout.IsExpanded);
    }

    [Fact]
    public void RepeatedLayoutAndBreakpointChangesNeverOverwriteManualChoices()
    {
        var layout = new WorkbenchNavigationLayout();
        layout.UpdateViewport(1500);
        layout.Toggle();
        layout.UpdateViewport(1000);
        Assert.False(layout.IsExpanded);
        layout.UpdateViewport(500);
        Assert.False(layout.IsExpanded);
        layout.Toggle();
        layout.UpdateViewport(650);
        Assert.True(layout.IsExpanded);
        layout.UpdateViewport(1500);
        Assert.False(layout.IsExpanded);
        layout.UpdateViewport(500);
        Assert.True(layout.IsExpanded);
    }
}
