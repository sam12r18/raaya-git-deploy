using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RaayaGitDeploy.Core.Git;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private void CommitHistoryRow_Loaded(object sender,RoutedEventArgs args) { if(sender is Grid grid) ApplyCommitHistoryBand(grid); }
    private void CommitHistoryRow_DataContextChanged(FrameworkElement sender,DataContextChangedEventArgs args) { if(sender is Grid grid) ApplyCommitHistoryBand(grid); }
    private void CommitHistoryRow_ActualThemeChanged(FrameworkElement sender,object args) { if(sender is Grid grid) ApplyCommitHistoryBand(grid); }

    private void ApplyCommitHistoryBand(Grid grid)
    {
        var key=grid.DataContext is GitCommitInfo commit ? commit.HistoryPresence switch
        {
            CommitHistoryPresence.Local => "CommitHistoryLocalBandStyle",
            CommitHistoryPresence.Incoming => "CommitHistoryIncomingBandStyle",
            _ => "CommitHistoryUnknownBandStyle"
        } : "CommitHistoryUnknownBandStyle";
        grid.Style=(Style)Resources[key];
    }

    private void CommitGraph_Loaded(object sender,RoutedEventArgs args) { if(sender is Canvas canvas) DrawGraph(canvas); }
    private void CommitGraph_SizeChanged(object sender,SizeChangedEventArgs args) { if(sender is Canvas canvas) DrawGraph(canvas); }
    private void CommitGraph_DataContextChanged(FrameworkElement sender,DataContextChangedEventArgs args) { if(sender is Canvas canvas) DrawGraph(canvas); }
    private void CommitGraph_ActualThemeChanged(FrameworkElement sender,object args) { if(sender is Canvas canvas) DrawGraph(canvas); }

    private static void DrawGraph(Canvas canvas)
    {
        canvas.Children.Clear(); // recycled row containers must not keep old connections
        if(canvas.DataContext is not GitCommitInfo commit || canvas.ActualHeight<=0) return;
        double X(int lane)=>8+lane*13;
        double Y(double unit)=>unit*canvas.ActualHeight;
        uint[] colors=canvas.ActualTheme==ElementTheme.Dark
            ? [0x79B7FF,0xF5A2E7,0x65D6BA,0xFFCC80,0xC4A5FF,0xF4A8A8]
            : [0x275EA8,0x853B91,0x14826F,0x9B590D,0x6040B8,0xB33F3F];
        var highContrast=new AccessibilitySettings().HighContrast;
        SolidColorBrush Brush(int index)
        {
            if(highContrast)return new SolidColorBrush(new UISettings().GetColorValue(UIColorType.Foreground));
            var rgb=colors[index%colors.Length];
            return new SolidColorBrush(Color.FromArgb(255,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        }
        foreach(var edge in commit.Graph.Lines)
            canvas.Children.Add(new Line{X1=X(edge.FromLane),Y1=Y(edge.FromY),X2=X(edge.ToLane),Y2=Y(edge.ToY),
                Stroke=Brush(edge.ColorIndex),StrokeThickness=1.6});
        var node=new Ellipse{Width=7,Height=7,Fill=Brush(commit.Graph.NodeColorIndex)};
        Canvas.SetLeft(node,X(commit.Graph.NodeLane)-3.5);
        Canvas.SetTop(node,Y(.5)-3.5);
        canvas.Children.Add(node);
    }
}
