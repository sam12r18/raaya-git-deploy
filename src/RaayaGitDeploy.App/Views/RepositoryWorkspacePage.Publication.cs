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
        // An exact historical match remains evidence for that immutable commit.
        // Newer/checkout matches and negative results depend on the compared HEAD.
        var dependsOnHead=result is not null&&(result.Superseded>0||result.CheckoutMatches>0||
            result.State is CommitPublicationState.NotPublished or CommitPublicationState.Partial);
        var stale=result is not null&&(result.InvalidatedAt.HasValue||result.ComparedHead is null||
            (dependsOnHead&&!string.Equals(result.ComparedHead,ViewModel.HeadSha,StringComparison.OrdinalIgnoreCase)));
        var label=result?.State switch
        {
            CommitPublicationState.Published when result is {Superseded:>0}=>"Published · newer version",
            CommitPublicationState.Published=>"Published",
            CommitPublicationState.Partial=>"Partial",
            CommitPublicationState.NotPublished=>"Not published",
            CommitPublicationState.Excluded=>"Excluded",
            _=>"Unknown"
        };
        button.Content=result is null||result.State==CommitPublicationState.Unknown?label:label+(stale?" · stale":" · checked");
        ApplyPublicationBadgeStyle(button,stale?CommitPublicationState.Unknown:result?.State??CommitPublicationState.Unknown);
        button.IsEnabled=target is not null&&!HistorySelectionBusy&&!_deployClickInProgress;
        ToolTipService.SetToolTip(button,result is null?"Compare committed paths and clean checked-out versions with the saved host (read-only)."
            :$"Last check: {result.CheckedAt.ToLocalTime():g}. Matched {result.Matched}, different {result.Different}, skipped {result.Skipped} ({result.PolicyExcluded} project exclusions), uncertain {result.Uncertain}, newer HEAD {result.Superseded}, checkout bytes {result.CheckoutMatches}. {result.Detail} {(stale?"Previous evidence only; files or checked-out HEAD may have changed.":"Last verified host snapshot; not a live check.")} Click to recheck.");
    }

    private async void CompareCommitPublication_Click(object sender,RoutedEventArgs args)
    {
        if(sender is Button {DataContext:GitCommitInfo commit})
            await CheckPublicationsAsync([commit]);
    }

    private async void CheckSelectedPublication_Click(object sender,RoutedEventArgs args) =>
        await CheckPublicationsAsync(CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray());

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
