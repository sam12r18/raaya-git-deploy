namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Sidebar presentation is driven by the outer workbench width, not its own narrow pane.</summary>
public sealed class WorkbenchNavigationLayout
{
    public const double NarrowBreakpoint = 760;
    private bool _narrow;
    private bool _expandedWide;
    public WorkbenchNavigationLayout(bool expandedWide=true)=>_expandedWide=expandedWide;
    private bool _expandedNarrow;

    public bool IsExpanded => _narrow ? _expandedNarrow : _expandedWide;

    public void UpdateViewport(double width)
    {
        if (double.IsFinite(width) && width > 0)
            _narrow = width < NarrowBreakpoint;
    }

    public void SetWideExpanded(bool expanded) => _expandedWide = expanded;

    public void Toggle()
    {
        if (_narrow)
            _expandedNarrow = !_expandedNarrow;
        else
            _expandedWide = !_expandedWide;
    }
}
