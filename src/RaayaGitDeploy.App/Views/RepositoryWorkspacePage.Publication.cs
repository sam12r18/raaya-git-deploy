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
        button.Content=result?.State switch
        {
            CommitPublicationState.Published=>"Published",
            CommitPublicationState.Partial=>"Partial",
            CommitPublicationState.NotPublished=>"Not published",
            _=>"Unknown"
        };
        ApplyPublicationBadgeStyle(button,result?.State??CommitPublicationState.Unknown);
        button.IsEnabled=target is not null&&!HistorySelectionBusy&&!_deployClickInProgress;
        ToolTipService.SetToolTip(button,result is null?"Compare exact committed files with the saved host (read-only)."
            :$"Last check: {result.CheckedAt.ToLocalTime():g}. Matched {result.Matched}, different {result.Different}, skipped {result.Skipped}, uncertain {result.Uncertain}. Click to recheck.");
    }

    private async void CompareCommitPublication_Click(object sender,RoutedEventArgs args)
    {
        if(sender is not Button {DataContext:GitCommitInfo commit}||HistorySelectionBusy||_deployClickInProgress||QuickTarget() is not {} target
            ||ViewModel.RepositoryPath is not {} root)return;
        try
        {
            var fingerprint=ServerTargetIdentity.Fingerprint(target);
            var dialog=new ContentDialog
            {
                XamlRoot=XamlRoot,Title="Check publication?",
                Content=new TextBlock {Text=$"Compare commit {commit.ShortSha} with {target.DisplayName} on {target.Host}? Files will only be read, not uploaded or changed.",TextWrapping=TextWrapping.Wrap},
                PrimaryButtonText="Yes",CloseButtonText="No",DefaultButton=ContentDialogButton.Close
            };
            if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
            if(_deployClickInProgress||ViewModel.RepositoryPath!=root||!ReferenceEquals(QuickTarget(),target)||!ViewModel.Commits.Contains(commit))return;
            if(!TryBeginGitMutation("Comparing committed files with the saved host…"))return;
            var comparing=true;
            try
            {
                var service=((App)Application.Current).Services.GetRequiredService<DesktopCommitPublicationService>();
                var progress=new Progress<(int Completed,int Total)>(p=>{
                    if(!comparing||!_gitMutationInProgress)return;
                    QuickOperationProgress.IsIndeterminate=false;
                    QuickOperationProgress.Maximum=Math.Max(1,p.Total);
                    QuickOperationProgress.Value=Math.Min(p.Completed,Math.Max(1,p.Total));
                });
                var result=await service.CompareAsync(root,commit.Sha,target,CancellationToken.None,progress);
                if(ViewModel.RepositoryPath!=root||QuickTarget() is not {} current||ServerTargetIdentity.Fingerprint(current)!=fingerprint)
                    throw new InvalidOperationException("The project destination changed during comparison.");
                await _projects.RecordPublicationAsync(root,commit.Sha,result,CancellationToken.None);
                _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(x=>x.RepositoryPath==root);
                ShowQuickNotice($"Host check: {result.State}. {result.Matched} matched, {result.Different} different, {result.Skipped} skipped, {result.Uncertain} uncertain.",
                    result.State!=CommitPublicationState.Published);
            }
            finally{comparing=false;EndGitMutation();}
        }
        catch(Exception ex){ShowError(ex.Message);}
    }
}
