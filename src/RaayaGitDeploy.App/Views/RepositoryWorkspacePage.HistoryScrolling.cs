using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private void InitializeHistoryWheelScrolling()
    {
        foreach(var list in new[]{HistoryBranchesList,CommitsList,CommitFilesList})
            list.AddHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler(HistoryListWheel),true);
    }

    private static ScrollViewer? FindListScrollViewer(DependencyObject root)
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is ScrollViewer scroll)return scroll;
            if(FindListScrollViewer(child) is {} nested)return nested;
        }
        return null;
    }

    private void HistoryListWheel(object sender,PointerRoutedEventArgs e)
    {
        // Keep native ListView scrolling when it handled the wheel. If not handled,
        // consume vertical input inside the list before it bubbles to the outer horizontal workspace.
        if(e.Handled||sender is not ListView list)return;
        var properties=e.GetCurrentPoint(list).Properties;
        if(properties.IsHorizontalMouseWheel||properties.MouseWheelDelta==0)return;
        if(FindListScrollViewer(list) is not {} scroll)return;
        e.Handled=true;
        var offset=Math.Clamp(scroll.VerticalOffset-properties.MouseWheelDelta/120.0*90,0,scroll.ScrollableHeight);
        if(Math.Abs(offset-scroll.VerticalOffset)>.1)scroll.ChangeView(null,offset,null,true);
    }
}
