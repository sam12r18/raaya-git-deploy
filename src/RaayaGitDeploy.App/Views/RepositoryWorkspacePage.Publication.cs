using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private void CommitPublicationBadge_Loaded(object sender,RoutedEventArgs args)
    {
        if(sender is Button button) RefreshPublicationBadge(button);
    }

    private void CommitPublicationBadge_DataContextChanged(FrameworkElement sender,DataContextChangedEventArgs args)
    {
        if(sender is Button button) RefreshPublicationBadge(button);
    }

    private void RefreshPublicationBadges()
    {
        if(CommitsList is null)return;
        void Visit(DependencyObject node)
        {
            if(node is Button {Tag:"CommitPublicationBadge"} button)RefreshPublicationBadge(button);
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)Visit(VisualTreeHelper.GetChild(node,i));
        }
        Visit(CommitsList);
    }

    private void RefreshPublicationBadge(Button button)
    {
        var target=QuickTarget();
        var result=target is not null&&button.DataContext is GitCommitInfo commit
            ?_currentProject?.PublicationFor(commit.Sha,target):null;
        var manual=target is not null&&button.DataContext is GitCommitInfo selected
            ?_currentProject?.ManualPublicationFor(selected.Sha,target):null;
        var badge = CommitPublicationBadgePresentation.Create(result, ViewModel.HeadSha,manual);
        var stale = badge.IsStale;
        button.Content = badge.Label;
        ApplyPublicationBadgeStyle(button, badge.StyleState);
        button.IsEnabled=target is not null&&!HistorySelectionBusy&&!_deployClickInProgress;
        var hostDetail=result is null?"No saved host comparison for this destination."
            :$"Last host check: {result.CheckedAt.ToLocalTime():g}. {result.State}. Matched {result.Matched}, different {result.Different}, skipped {result.Skipped} ({result.PolicyExcluded} project exclusions), uncertain {result.Uncertain}, newer HEAD {result.Superseded}, checkout bytes {result.CheckoutMatches}. {result.Detail} {(stale?"Previous evidence only; files or checked-out HEAD may have changed.":"Historical host snapshot; not a live check.")}";
        var manualDetail=manual is null?"":$"Operator declared published {manual.DeclaredAt.ToLocalTime():g}. This is not a host verification. ";
        ToolTipService.SetToolTip(button,manualDetail+hostDetail+" Click for publication actions.");
    }

    private void CompareCommitPublication_Click(object sender,RoutedEventArgs args)
    {
        if(sender is Button {DataContext:GitCommitInfo commit} button)
            OpenPublicationActions(button,[commit]);
    }

    private void CheckSelectedPublication_Click(object sender,RoutedEventArgs args)
    {
        if(sender is FrameworkElement anchor)
            OpenPublicationActions(anchor,CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray());
    }

    private void OpenPublicationActions(FrameworkElement anchor,IReadOnlyList<GitCommitInfo> commits)
    {
        if(commits.Count==0||HistorySelectionBusy||_deployClickInProgress||QuickTarget() is not {} target)return;
        var menu=new MenuFlyout();
        var check=new MenuFlyoutItem{Text="Check host…"};
        check.Click+=async (_,_)=>await CheckPublicationsAsync(commits);
        menu.Items.Add(check);
        var mark=new MenuFlyoutItem{Text="Mark published manually…"};
        mark.Click+=async (_,_)=>await ChangeManualPublicationsAsync(commits,published:true);
        menu.Items.Add(mark);
        var remove=new MenuFlyoutItem{Text="Remove manual declaration…",IsEnabled=commits.Any(c=>_currentProject?.ManualPublicationFor(c.Sha,target) is not null)};
        remove.Click+=async (_,_)=>await ChangeManualPublicationsAsync(commits,published:false);
        menu.Items.Add(remove);
        menu.ShowAt(anchor);
    }

    private async Task ChangeManualPublicationsAsync(IReadOnlyList<GitCommitInfo> commits,bool published)
    {
        if(commits.Count>100){ShowError("Select at most 100 commits for a manual declaration.");return;}
        if(commits.Count==0||HistorySelectionBusy||_deployClickInProgress||
            QuickTarget() is not {} target||ViewModel.RepositoryPath is not {} root||commits.Any(c=>!ViewModel.Commits.Contains(c)))return;
        var fingerprint=ServerTargetIdentity.Fingerprint(target);
        var reference=ViewModel.HistoryRef;
        var ids=commits.Select(c=>c.Sha).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            var dialog=new ContentDialog
            {
                XamlRoot=XamlRoot,Title=published?"Mark published manually?":"Remove manual declaration?",
                Content=new ScrollViewer{MaxHeight=380,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new TextBlock{Text=(published?"Declare these commits published without checking the host. This is a local historical statement, not a verified transfer or a live check.":"Remove only the manual declaration. Any existing host comparison remains unchanged.")+
                    $"\n\nDestination: {target.DisplayName} • {target.Transport} • {target.Host}:{target.Port} • {target.RemoteRoot}\n"+
                    string.Join("\n",commits.Select(c=>$"{c.ShortSha} • {c.Subject}")),TextWrapping=TextWrapping.Wrap}},
                PrimaryButtonText=published?"Mark published":"Remove declaration",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close
            };
            if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
            if(HistorySelectionBusy||_deployClickInProgress||!string.Equals(root,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase)||
                ViewModel.HistoryRef!=reference||QuickTarget() is not {} saved||saved.Id!=target.Id||
                ServerTargetIdentity.Fingerprint(saved)!=fingerprint||commits.Any(c=>!ViewModel.Commits.Contains(c)))
                throw new InvalidOperationException("The project, commit selection or destination changed. Nothing was recorded.");
            if(!TryBeginGitMutation("Saving local publication declaration…"))return;
            try
            {
                await _projects.SetManualPublicationsAsync(root,saved,ids,published,CancellationToken.None);
                _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(p=>string.Equals(p.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
                RefreshPublicationBadges();
                ShowQuickNotice(published?$"Manually marked {ids.Length} commit(s) published. No host check or upload.":$"Removed manual declaration for {ids.Length} commit(s). Host evidence unchanged.",false);
            }
            finally{EndGitMutation();}
        }
        catch(Exception ex){ShowError(ex.Message);}
    }

    private async Task CheckPublicationsAsync(IReadOnlyList<GitCommitInfo> commits)
    {
        if(commits.Count==0||HistorySelectionBusy||_deployClickInProgress||QuickTarget() is not {} target
            ||ViewModel.RepositoryPath is not {} root)return;
        try
        {
            var fingerprint=ServerTargetIdentity.Fingerprint(target);
            var dialog=new ContentDialog
            {
                XamlRoot=XamlRoot,Title="Check publication?",
                Content=new TextBlock {Text=$"Compare {commits.Count} selected commit(s) with {target.DisplayName} on {target.Host}? Both exact historical files and clean current HEAD versions are checked; newer matches are identified. Files are read only.",TextWrapping=TextWrapping.Wrap},
                PrimaryButtonText="Yes",CloseButtonText="No",DefaultButton=ContentDialogButton.Close
            };
            if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
            // Profile objects are reloaded by project/target refresh. Compare identity, not reference.
            if(_deployClickInProgress||!string.Equals(ViewModel.RepositoryPath,root,StringComparison.OrdinalIgnoreCase)
                ||QuickTarget() is not {} saved||saved.Id!=target.Id||saved.KeyReference!=target.KeyReference
                ||ServerTargetIdentity.Fingerprint(saved)!=fingerprint||commits.Any(c=>!ViewModel.Commits.Contains(c)))
                throw new InvalidOperationException("Project or saved destination changed. Select commits and check again.");
            if(!TryBeginGitMutation("Comparing committed files with the saved host…"))return;
            var comparing=true;
            try
            {
                var service=((App)Application.Current).Services.GetRequiredService<DesktopCommitPublicationService>();
                var pathProgress=new Progress<PublicationPathProgress>(p=>{
                    if(comparing&&_gitMutationInProgress)UpdateQuickPublicationProgress(p);
                });
                var results=await service.VerifySelectedAsync(root,commits.Select(c=>c.Sha).ToArray(),saved,_projects,CancellationToken.None,pathProgress:pathProgress);
                if(!string.Equals(ViewModel.RepositoryPath,root,StringComparison.OrdinalIgnoreCase)||QuickTarget() is not {} current||current.Id!=saved.Id||ServerTargetIdentity.Fingerprint(current)!=fingerprint)
                    throw new InvalidOperationException("The project destination changed during comparison.");
                _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(x=>string.Equals(x.RepositoryPath,root,StringComparison.OrdinalIgnoreCase));
                RefreshPublicationBadges();
                var summary=results.Count==1
                    ? $"Host check: {results[0].Result.State}. {results[0].Result.Matched} matched, {results[0].Result.Different} different, {results[0].Result.Skipped} skipped, {results[0].Result.Uncertain} uncertain. {results[0].Result.Detail}"
                    : $"Host check: {results.Count(c=>c.Result.State==CommitPublicationState.Published)} published, {results.Count(c=>c.Result.State==CommitPublicationState.Partial)} partial, {results.Count(c=>c.Result.State==CommitPublicationState.NotPublished)} not published, {results.Count(c=>c.Result.State==CommitPublicationState.Excluded)} excluded, {results.Count(c=>c.Result.State==CommitPublicationState.Unknown)} unknown. Hover a badge for details.";
                ShowQuickNotice(summary,results.Any(c=>c.Result.State is not (CommitPublicationState.Published or CommitPublicationState.Excluded)));
            }
            finally{comparing=false;HideQuickOperationDetails();EndGitMutation();}
        }
        catch(Exception ex){ShowError(ex.Message);}
    }
}
