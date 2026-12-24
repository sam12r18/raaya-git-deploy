using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly HashSet<string> _collapsedHistoryBranches=new(StringComparer.Ordinal);
    private IReadOnlyList<HistoryBranchRow> _visibleBranchRows=[];
    private bool _refreshBranchTreePending,_syncingBranchTree;

    private void QueueHistoryBranchRefresh()
    {
        if(HistoryBranchesList is null||_refreshBranchTreePending)return;
        _refreshBranchTreePending=true;
        DispatcherQueue.TryEnqueue(()=>{
            _refreshBranchTreePending=false;
            RefreshHistoryBranchTree();
        });
    }

    private void RefreshHistoryBranchTree()
    {
        if(HistoryBranchesList is null||HistoryRefPicker is null)return;
        _syncingBranchTree=true;
        try
        {
            var rows=HistoryBranchTree.Build(ViewModel.HistoryRefs,ViewModel.BranchName,_collapsedHistoryBranches);
            if(!_visibleBranchRows.SequenceEqual(rows))
            {
                _visibleBranchRows=rows;
                HistoryBranchesList.ItemsSource=rows;
            }
            var reference=HistoryRefPicker.SelectedItem as string;
            if(reference is null&&ViewModel.HistoryRefs.Contains("HEAD"))
            {
                HistoryRefPicker.SelectedItem="HEAD";
                reference="HEAD";
            }
            HistoryBranchesList.SelectedItem=_visibleBranchRows.FirstOrDefault(r=>r.Reference is not null&&r.Reference==reference);
        }
        finally{_syncingBranchTree=false;}
    }

    private async void HistoryBranchesList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_syncingBranchTree||HistorySelectionBusy||HistoryBranchesList.SelectedItem is not HistoryBranchRow {Reference:{} reference})return;
        if(ViewModel.HistoryRefs.Contains(reference))await BrowseSelectedHistoryRefAsync(reference);
    }

    private async void HistoryBranchesList_ItemClick(object sender,ItemClickEventArgs e)
    {
        if(HistorySelectionBusy||e.ClickedItem is not HistoryBranchRow row)return;
        if(row.IsFolder)
        {
            if(!_collapsedHistoryBranches.Add(row.Key))_collapsedHistoryBranches.Remove(row.Key);
            RefreshHistoryBranchTree();
        }
        else if(row.Reference is {} reference&&ViewModel.HistoryRefs.Contains(reference))
            await BrowseSelectedHistoryRefAsync(reference); // read-only; checkout/Pull remain explicit
    }

    private void ChangedPathName_Loaded(object sender,RoutedEventArgs e)
    {
        if(sender is TextBlock text)ApplyChangedPathNameStyle(text);
    }

    private void ChangedPathName_DataContextChanged(FrameworkElement sender,DataContextChangedEventArgs e)
    {
        if(sender is TextBlock text)ApplyChangedPathNameStyle(text);
    }

    private void ApplyChangedPathNameStyle(TextBlock text)
    {
        var key=(text.DataContext as ChangedPathRow)?.VisualKind switch
        {
            GitChangeKind.Added or GitChangeKind.Untracked=>"ChangedPathAddedTextStyle",
            GitChangeKind.Deleted=>"ChangedPathDeletedTextStyle",
            GitChangeKind.Modified or GitChangeKind.Renamed=>"ChangedPathModifiedTextStyle",
            _=>"ChangedPathNormalTextStyle"
        };
        text.Style=(Style)Resources[key];
    }
}
