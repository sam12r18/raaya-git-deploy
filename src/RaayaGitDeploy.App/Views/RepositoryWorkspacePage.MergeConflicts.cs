using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private string? _mergeConflictRoot;
    private string? _mergeResultRoot;
    private string? _mergeResultText;
    private GitMergeService MergeService()=>new(((App)Application.Current).Services.GetRequiredService<IGitProcessRunner>());

    private async void PullWithMerge_Click(object sender,RoutedEventArgs e)
    {
        if(!TryBeginGitMutation("Preparing explicit merge…"))return;
        try
        {
            RequireEmptyReviewQueue();
            var root=RequiredRepository();
            var service=MergeService();
            var plan=await service.PrepareAsync(root,CancellationToken.None);
            var warning=plan.Status.Length>0
                ?"Tracked and untracked edits will be backed up in a Git stash before merging. After a successful merge Git will try to restore them, including the staged state. If any step conflicts, it stops for review. The backup is never deleted automatically."
                :"The working tree is clean. Git may create a merge commit if local and upstream histories diverged.";
            var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="Fetch and merge into current branch?",
                Content=new TextBlock{Text=$"{plan.Branch} ← {plan.Upstream}\n{plan.Head}\n\n{warning}\n\nNo files will be pushed or uploaded.",TextWrapping=TextWrapping.Wrap},
                PrimaryButtonText="Fetch & merge",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary||RequiredRepository()!=root)return;
            // Do not allow a pre-merge deployment review to be reused against a changed checkout.
            _pendingTargetFingerprint=null;
            ViewModel.ShowDeploymentOverview();
            var outcome=await service.MergeAsync(plan,CancellationToken.None);
            var summary=outcome.Message+(outcome.BackupSha is null?"":$"\n\nRetained stash: {outcome.BackupSha}");
            _mergeResultRoot=root;
            _mergeResultText=summary;
            await ViewModel.RefreshCurrentRepositoryAsync();
            RefreshGitMutationSurface(summary);
            if(HistorySyncStatus is not null)HistorySyncStatus.Text=summary;
            await new ContentDialog{XamlRoot=XamlRoot,Title="Merge result",Content=new TextBlock{Text=summary,TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true},
                CloseButtonText="Continue",DefaultButton=ContentDialogButton.Close}.ShowAsync();
            if(outcome.Conflicts.Count>0)await ShowMergeConflictListAsync(root,service);
        }
        catch(Exception ex){ShowError(ex.Message);}
        finally{EndGitMutation();RefreshDeploymentSurface();}
    }

    private async void ReviewMergeConflicts_Click(object sender,RoutedEventArgs e)
    {
        if(!TryBeginGitMutation("Reading unresolved conflicts…"))return;
        try{await ShowMergeConflictListAsync(RequiredRepository(),MergeService());}
        catch(Exception ex){ShowError(ex.Message);}
        finally{EndGitMutation();}
    }

    private async Task ShowMergeConflictListAsync(string root,GitMergeService service)
    {
        var conflicts=await service.ReadConflictsAsync(root,CancellationToken.None);
        if(RequiredRepository()!=root)return;
        _mergeConflictRoot=root;
        MergeConflictsList.ItemsSource=conflicts;
        MergeConflictsList.SelectedItem=null;
        ReviewSelectedConflictButton.IsEnabled=false;
        var summary=conflicts.Count==0
            ?"No unresolved index conflicts. A merge result or retained stash may still require attention."
            :$"{conflicts.Count} unresolved path(s). Resolve deliberately in your editor or terminal and refresh the list.";
        if(_mergeResultRoot==root&&!string.IsNullOrWhiteSpace(_mergeResultText))summary+="\n"+_mergeResultText;
        MergeConflictsStatus.Text=summary;
        ClearConflictDiff();
        ChangesReviewContent.Visibility=ChangesConflictComparisonView.Visibility=Visibility.Collapsed;
        ChangesConflictsView.Visibility=Visibility.Visible;
        if(ViewModel.SelectedSection!=WorkspaceSection.Changes)NavigateToSection(WorkspaceSection.Changes);
    }

    private void MergeConflictsList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        ReviewSelectedConflictButton.IsEnabled=MergeConflictsList.SelectedItem is GitMergeConflict;
    }

    private async void ReviewSelectedConflict_Click(object sender,RoutedEventArgs e)
    {
        if(MergeConflictsList.SelectedItem is not GitMergeConflict selected||_mergeConflictRoot is not {} root||ViewModel.RepositoryPath!=root)return;
        if(!TryBeginGitMutation("Reading exact conflict versions…"))return;
        try
        {
            var sides=await MergeService().ReadSidesAsync(root,selected,CancellationToken.None);
            if(RequiredRepository()!=root||_mergeConflictRoot!=root)return;
            MergeConflictPath.Text=selected.Path;
            MergeOursIdentity.Text=sides.Ours.Sha??"Absent or deleted";
            MergeTheirsIdentity.Text=sides.Theirs.Sha??"Absent or deleted";
            MergeOursContent.Text=sides.Ours.Text;
            MergeTheirsContent.Text=sides.Theirs.Text;
            ChangesReviewContent.Visibility=ChangesConflictsView.Visibility=Visibility.Collapsed;
            ChangesConflictComparisonView.Visibility=Visibility.Visible;
        }
        catch(Exception ex){ShowError(ex.Message);}
        finally{EndGitMutation();}
    }

    private void ClearConflictDiff()
    {
        MergeConflictPath.Text=MergeOursIdentity.Text=MergeTheirsIdentity.Text=string.Empty;
        MergeOursContent.Text=MergeTheirsContent.Text=string.Empty;
    }

    private void ShowChangesReviewHome()
    {
        _mergeConflictRoot=null;
        MergeConflictsList.ItemsSource=null;
        ClearConflictDiff();
        ChangesConflictsView.Visibility=ChangesConflictComparisonView.Visibility=Visibility.Collapsed;
        ChangesReviewContent.Visibility=Visibility.Visible;
    }

    private void ResetMergeViews()
    {
        _mergeResultRoot=_mergeResultText=null;
        MergeConflictsStatus.Text=string.Empty;
        ShowChangesReviewHome();
    }

    private void BackFromMergeConflicts_Click(object sender,RoutedEventArgs e)
    {
        if(!_gitMutationInProgress)ShowChangesReviewHome();
    }
}
