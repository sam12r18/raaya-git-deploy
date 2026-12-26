using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Deployment;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private readonly HashSet<string> _collapsedReviewPaths = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedHistoryPaths = new(StringComparer.Ordinal);

    private bool _reviewTreeRefreshPending;
    private bool _historyTreeRefreshPending;
    private void ScheduleChangedPathTreeRefresh(bool history)
    {
        if (history ? _historyTreeRefreshPending : _reviewTreeRefreshPending) return;
        if (history) _historyTreeRefreshPending = true; else _reviewTreeRefreshPending = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (history) _historyTreeRefreshPending = false; else _reviewTreeRefreshPending = false;
            RefreshChangedPathTree(history ? CommitFilesList : ChangesList);
        });
    }

    private void RefreshChangedPathTree(ListView list)
    {
        if (list is null) return;
        var isHistory = ReferenceEquals(list, CommitFilesList);
        var selected = list.SelectedItems.OfType<ChangedPathRow>().Select(row => (row.Path, row.IsFolder)).ToHashSet();
        var rows = ChangedPathTree.Build(isHistory ? ViewModel.CommitChanges.Cast<object>() : ViewModel.Changes.Cast<object>(),
            isHistory ? _collapsedHistoryPaths : _collapsedReviewPaths,
            isHistory ? ViewModel.HistoryPathKind : null, isHistory ? ViewModel.HistoryPathTooltip : null,
            isHistory ? ViewModel.HistoryPathVisualKind : null);
        list.ItemsSource = rows;
        foreach (var row in rows.Where(row => selected.Contains((row.Path, row.IsFolder))))
            list.SelectedItems.Add(row);
    }

    private static ChangedPathRow? FindPathRow(object source)
    {
        for (var item = source as DependencyObject; item is not null; item = VisualTreeHelper.GetParent(item))
            if (item is FrameworkElement { DataContext: ChangedPathRow row }) return row;
        return null;
    }

    private async void PathTree_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy || sender is not ListView list || FindPathRow(args.OriginalSource) is not { } row) return;
        if (!row.IsFolder)
        {
            if (ReferenceEquals(list, CommitFilesList)) { args.Handled = true; await OpenHistoryDiffAsync(row); }
            return;
        }
        var collapsed = ReferenceEquals(list, CommitFilesList) ? _collapsedHistoryPaths : _collapsedReviewPaths;
        if (!collapsed.Add(row.Path)) collapsed.Remove(row.Path);
        RefreshChangedPathTree(list);
        args.Handled = true;
    }

    private void PathTree_RightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy || sender is not ListView list || FindPathRow(args.OriginalSource) is not { } row) return;
        if (!list.SelectedItems.Contains(row)) { list.SelectedItems.Clear(); list.SelectedItems.Add(row); }
        var upload = new MenuFlyoutItem { Text = "Upload selected…" };
        var isHistory = ReferenceEquals(list, CommitFilesList);
        upload.IsEnabled = isHistory || ViewModel.CanQueueReviewedChanges;
        upload.Click += (s, e) => { if (isHistory) DirectCommitFilesUpload_Click(s, e); else DirectReviewUpload_Click(s, e); };
        var flyout = new MenuFlyout();
        flyout.Items.Add(upload);
        if (isHistory && !row.IsFolder)
        {
            var diff = new MenuFlyoutItem { Text = "View diff" };
            diff.Click += async (_, _) => await OpenHistoryDiffAsync(row);
            flyout.Items.Add(diff);
            var menuRows=list.ItemsSource;
            var full=new MenuFlyoutItem{Text="View full file (local editor)"};
            full.Click+=async (_,_)=>{
                if(!HistorySelectionBusy&&ReferenceEquals(list.ItemsSource,menuRows)&&
                    ViewModel.HistorySelectionMatches(CommitsList.SelectedItems.OfType<GitCommitInfo>()))
                    await OpenCodeWorkspaceAsync(row.Path);
            };
            var snapshot=new MenuFlyoutItem{Text="View committed snapshot"};
            snapshot.Click+=async (_,_)=>{if(ReferenceEquals(list.ItemsSource,menuRows))await OpenHistoryDiffAsync(row,fullFile:true);};
            flyout.Items.Add(full);flyout.Items.Add(snapshot);
        }
        if (!row.IsFolder)
        {
            var menuRows = list.ItemsSource;
            AddFileCopyItems(flyout, row.Name, row.Path,
                () => !HistorySelectionBusy && ReferenceEquals(list.ItemsSource, menuRows));
        }
        flyout.ShowAt(list, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = args.GetPosition(list) });
        args.Handled = true;
    }

    private void AddFileCopyItems(MenuFlyout menu, string name, string relativePath, Func<bool> isCurrent)
    {
        // Capture the clicked row, never the first selection or a path inferred
        // from the latest working tree. Deleted/renamed history paths are valid text.
        menu.Items.Add(new MenuFlyoutSeparator());
        void Add(string label, string value)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += (_, _) =>
            {
                if (!isCurrent()) return;
                try
                {
                    var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    data.SetText(value);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                }
                catch (Exception) { ShowError("Could not copy the path to the clipboard."); }
            };
            menu.Items.Add(item);
        }
        Add("Copy file name", name);
        Add("Copy file path", relativePath);
    }

    private async void DirectReviewUpload_Click(object sender, RoutedEventArgs args)
    {
        var items = SelectedChanges();
        await DirectUploadAsync(() => ViewModel.ReviewCurrentUploadAsync(items, CancellationToken.None));
    }

    private async void DirectCommitsUpload_Click(object sender, RoutedEventArgs args)
    {
        var selected=CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
        if(selected.Length==0||!ViewModel.HistorySelectionMatches(selected)){ShowError("Select commits and wait for their files to load.");return;}
        var commits=selected.Select(commit=>new HistoryCommitSelection(commit.Sha)).ToArray();
        await DirectUploadAsync(()=>ViewModel.ReviewHistoryDeploymentAsync(ViewModel.GetHistoryContext(),commits,CancellationToken.None,directUpload:true),
            publicationCommits:commits.Select(c=>c.Sha).ToArray());
    }

    private async void DirectCommitFilesUpload_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            if(!ViewModel.HistorySelectionMatches(CommitsList.SelectedItems.OfType<GitCommitInfo>()))
                throw new InvalidOperationException("Commit selection changed. Select files again.");
            var paths=ChangedPathTree.SelectFiles<GitChange>(CommitFilesList.SelectedItems.OfType<ChangedPathRow>());
            var commits=ViewModel.BuildHistoryFileSelections(paths);
            await DirectUploadAsync(()=>ViewModel.ReviewHistoryDeploymentAsync(ViewModel.GetHistoryContext(),commits,CancellationToken.None,directUpload:true),
                publicationCommits:commits.Select(c=>c.Sha).ToArray());
        }
        catch(Exception ex){ShowError(ex.Message);}
    }

    private async void DirectQueueUpload_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var selected = DeployQueueList.SelectedItems.OfType<DeploymentQueueItem>().ToArray();
            if (selected.Length == 0) { ShowError("Select one or more queue rows first."); return; }
            var context = ViewModel.GetHistoryContext();
            var version = _deployment.Queue.Version;
            var selection = new HistoryDeploymentPreview(context, selected.Select(item =>
                new GitChange(System.IO.Path.GetRelativePath(context.RootPath, System.IO.Path.GetFullPath(item.LocalPath, context.RootPath)),
                    item.Action == DeploymentQueueAction.Delete ? GitChangeKind.Deleted : GitChangeKind.Modified)).ToArray(), 0);
            await DirectUploadAsync(() => Task.FromResult(selection), selected, version);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void DeployQueue_RightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy) return;
        DeploymentQueueItem? row = null;
        for (var item = args.OriginalSource as DependencyObject; item is not null; item = VisualTreeHelper.GetParent(item))
            if (item is FrameworkElement { DataContext: DeploymentQueueItem candidate }) { row = candidate; break; }
        if (row is null) return;
        if (!DeployQueueList.SelectedItems.Contains(row)) { DeployQueueList.SelectedItems.Clear(); DeployQueueList.SelectedItems.Add(row); }
        var upload = new MenuFlyoutItem { Text = "Upload selected…" };
        upload.Click += DirectQueueUpload_Click;
        var flyout = new MenuFlyout();
        flyout.Items.Add(upload);
        flyout.ShowAt(DeployQueueList, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = args.GetPosition(DeployQueueList) });
        args.Handled = true;
    }

    private sealed record UploadTargetOption(ServerProfile Profile)
    {
        public string Label => $"{Profile.DisplayName} • {Profile.Transport} • {Profile.Host}:{Profile.Port} • {Profile.RemoteRoot}";
    }

    private async Task DirectUploadAsync(Func<Task<HistoryDeploymentPreview>> readSelection, IReadOnlyList<DeploymentQueueItem>? queueSelection = null, long queueVersion = -1, IReadOnlyList<string>? projectFiles = null, IReadOnlyList<string>? publicationCommits = null)
    {
        if (_deployClickInProgress || !TryBeginGitMutation("Preparing direct upload...")) return;
        _deployClickInProgress = true;
        try
        {
            var selection = await readSelection();
            await LoadProjectExclusionsAsync(selection.Context.RootPath);
            await _deployment.LoadServersAsync(CancellationToken.None);
            if (_deployment.Servers.Profiles.Count == 0) throw new InvalidOperationException("Bind a deployment destination in Project settings first.");
            // The project workspace uses its explicitly saved destination, never an inherited server.
            var quick = ViewModel.SelectedSection == WorkspaceSection.Commits && queueSelection is null && projectFiles is null;
            var bound = quick ? QuickTarget() ?? throw new InvalidOperationException("Bind a current target in Project settings first.") : null;
            if(quick && bound is not null && _currentProject?.PreviewBeforeUpload==false)
            {
                var ready=await _deployment.PrepareDirectUploadAsync(selection,bound,CancellationToken.None);
                var sensitive=ready.PreviewReview!.Operations.Any(operation=>operation.Kind==DeploymentOperationKind.Upload&&
                    ProjectFileBrowser.IsSensitivePath(System.IO.Path.GetRelativePath(selection.Context.RootPath,operation.LocalPath)));
                if(!sensitive)
                {
                    if(ViewModel.GetHistoryContext()!=selection.Context || !ReferenceEquals(QuickTarget(),bound))
                        throw new InvalidOperationException("Project or destination changed. Review again.");
                    await ExecuteQuickReviewedAsync(ready,selection.Context.RootPath,bound,false,publicationCommits??[],selection.Context.HeadSha);
                    return;
                }
                // The normal direct path never approves sensitive files. Fall through to the explicit review.
            }
            var skipped = selection.Changes.Count(change => change.Kind == GitChangeKind.Deleted);
            IEnumerable<ServerProfile> destinationChoices = bound is null ? _deployment.Servers.Profiles : new ServerProfile[] { bound };
            var picker = new ComboBox
            {
                Header = "Select the exact deployment target", PlaceholderText = "Choose a server (required)",
                ItemsSource = destinationChoices.Select(profile => new UploadTargetOption(profile)).ToArray(),
                DisplayMemberPath = nameof(UploadTargetOption.Label), HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var replace = new CheckBox { Content = "Replace the existing advanced queue", Visibility = !quick && queueSelection is null && projectFiles is null && _deployment.Queue.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed };
            var remove = new CheckBox { Content = "Remove successfully uploaded selected rows from the queue", IsChecked = false, Visibility = queueSelection is not null ? Visibility.Visible : Visibility.Collapsed };
            var confirmSensitive = new CheckBox { Content = "I understand these files may contain credentials and authorize uploading them to the selected destination.", Visibility = Visibility.Collapsed };
            var sensitiveWarning = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Title = "Sensitive files selected" };
            var detail = new TextBlock { Text = "Choose a target to see the exact destination of every selected file.", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Consolas") };
            var text = new TextBlock { Text = (projectFiles is not null ? "Only explicitly selected local files will be uploaded, including untracked or generated files. The existing advanced queue and its target remain unchanged.\n" : queueSelection is null ? "" : "Only selected rows will be uploaded. Other queue files and their destination are unchanged.\n") + $"{selection.Context.BranchName} @ {selection.Context.HeadSha[..Math.Min(8, selection.Context.HeadSha.Length)]}\nUploads use the reviewed local files; remote deletion is never part of direct upload. {skipped} deletion(s) excluded. The deployed baseline will not advance.", TextWrapping = TextWrapping.Wrap };
            var warning = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = "Unencrypted FTP", Message = "The selected server uses plain FTP, which does not encrypt credentials or files. Prefer FTPS." };
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(picker); content.Children.Add(text); content.Children.Add(replace); content.Children.Add(remove); content.Children.Add(warning); content.Children.Add(sensitiveWarning); content.Children.Add(confirmSensitive);
            content.Children.Add(new ScrollViewer { MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = detail });
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Upload selected files", Content = content,
                PrimaryButtonText = "Upload", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = false };
            DeploymentWorkspaceViewModel? reviewed = null;
            var generation = 0;
            var closed = false;
            void UpdateEnabled() => dialog.IsPrimaryButtonEnabled = !closed && reviewed?.CanDeploy == true && (replace.Visibility != Visibility.Visible || replace.IsChecked == true) && (confirmSensitive.Visibility != Visibility.Visible || confirmSensitive.IsChecked == true);
            replace.Checked += (_, _) => UpdateEnabled(); replace.Unchecked += (_, _) => UpdateEnabled();
            confirmSensitive.Checked += (_, _) => UpdateEnabled(); confirmSensitive.Unchecked += (_, _) => UpdateEnabled();
            picker.SelectionChanged += async (_, _) =>
            {
                var current = ++generation;
                reviewed = null;
                confirmSensitive.IsChecked = false;
                confirmSensitive.Visibility = Visibility.Collapsed;
                sensitiveWarning.IsOpen = false;
                UpdateEnabled();
                if (picker.SelectedItem is not UploadTargetOption option) return;
                warning.IsOpen = option.Profile.Transport == ServerTransportKind.Ftp;
                detail.Text = "Reviewing exact remote paths...";
                try
                {
                    var prepared = projectFiles is not null
                        ? await _deployment.PrepareProjectFilesUploadAsync(selection.Context.RootPath, projectFiles, option.Profile, CancellationToken.None)
                        : queueSelection is null
                        ? await _deployment.PrepareDirectUploadAsync(selection, option.Profile, CancellationToken.None)
                        : await _deployment.PrepareSelectedQueueUploadAsync(selection.Context, queueSelection, option.Profile, queueVersion, CancellationToken.None);
                    if (closed || current != generation) return;
                    reviewed = prepared;
                    var review = prepared.PreviewReview!;
                    var sensitive = review.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Upload)
                        .Select(operation => System.IO.Path.GetRelativePath(selection.Context.RootPath, operation.LocalPath))
                        .Where(ProjectFileBrowser.IsSensitivePath).ToArray();
                    confirmSensitive.Visibility = sensitive.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    sensitiveWarning.IsOpen = sensitive.Length > 0;
                    sensitiveWarning.Message = string.Join(", ", sensitive) + "\nUploading secrets to publicly accessible folders can expose credentials. Check the mapped destinations carefully.";
                    dialog.PrimaryButtonText = review.UploadCount == 0 && review.SkipCount > 0 ? "Record skipped files" : "Upload";
                    detail.Text = $"{option.Label}\n{review.UploadCount} upload(s), {review.SkipCount} skipped\n" +
                        (review.UploadCount == 0 ? "No files will be transferred. A skipped-file report will be saved.\n" : "") + "\n" +
                        string.Join("\n", review.Operations.Select(operation => operation.Kind == DeploymentOperationKind.Skip
                            ? $"SKIP {System.IO.Path.GetRelativePath(selection.Context.RootPath, operation.LocalPath)}\n  {operation.SkipReason}"
                            : $"UPLOAD {System.IO.Path.GetRelativePath(selection.Context.RootPath, operation.LocalPath)}\n  → {operation.RemotePath}"));
                    UpdateEnabled();
                }
                catch (Exception ex) { if (!closed && current == generation) detail.Text = ex.Message; }
            };
            if(quick && bound is not null){picker.SelectedIndex=0;picker.IsEnabled=false;}
            else if(picker.ItemsSource is UploadTargetOption[] options)
            {
                var preferred = _deployment.Servers.SelectedProfile ?? QuickTarget();
                picker.SelectedItem = options.FirstOrDefault(option => ReferenceEquals(option.Profile, preferred));
            }
            var answer = await dialog.ShowAsync();
            closed = true;
            if (answer != ContentDialogResult.Primary || reviewed is null || picker.SelectedItem is not UploadTargetOption chosen) return;
            if (ViewModel.GetHistoryContext() != selection.Context) throw new InvalidOperationException("Repository changed. Review again.");
            if (!ReferenceEquals(reviewed.Servers.SelectedProfile, chosen.Profile)) throw new InvalidOperationException("Target changed. Review again.");
            if(quick)
            {
                if(!ReferenceEquals(QuickTarget(),chosen.Profile))throw new InvalidOperationException("Saved destination changed.");
                await ExecuteQuickReviewedAsync(reviewed,selection.Context.RootPath,chosen.Profile,confirmSensitive.IsChecked==true,publicationCommits??[],selection.Context.HeadSha);
            }
            else if (projectFiles is not null)
            {
                NavigateToSection(WorkspaceSection.DeployQueue);
                await ExecuteReviewedUploadAsync((stop, progress) => _deployment.ExecuteProjectFilesUploadAsync(reviewed,
                    selection.Context.RootPath, confirmSensitive.IsChecked == true, CancellationToken.None, stop, progress), review: reviewed.PreviewReview, target: chosen.Profile);
            }
            else if (queueSelection is null)
            {
                _deployment.AdoptDirectUpload(reviewed, replace.IsChecked == true);
                ClearBaselineInput();
                RefreshDeploymentSurface();
                NavigateToSection(WorkspaceSection.DeployQueue);
                await ExecuteReviewedUploadAsync(sensitiveConfirmed: confirmSensitive.IsChecked == true);
                if (_deployment.LastResult?.Succeeded == true) _deployment.Queue.Clear();
                else if (_deployment.LastResult is { } result)
                {
                    var sent = result.Items.Where(item => item.Operation.Kind == DeploymentOperationKind.Upload && item.Status == DeploymentItemStatus.Succeeded)
                        .Select(item => item.Operation.LocalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in _deployment.Queue.Items.Where(item => sent.Contains(item.LocalPath)).ToArray()) _deployment.Queue.Remove(item);
                }
            }
            else
            {
                await ExecuteReviewedUploadAsync((stop, progress) => _deployment.ExecuteSelectedQueueUploadAsync(reviewed,
                    selection.Context.RootPath, queueVersion, queueSelection, remove.IsChecked == true, CancellationToken.None, stop, confirmSensitive.IsChecked == true, progress), review: reviewed.PreviewReview, target: chosen.Profile);
            }
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _stopDeployment = null; _deployClickInProgress = false; EndGitMutation();
            StopDeploymentButton.IsEnabled = false; RefreshDeploymentSurface();
        }
    }

    private async Task ExecuteQuickReviewedAsync(DeploymentWorkspaceViewModel reviewed,string root,ServerProfile bound,bool sensitiveConfirmed,IReadOnlyList<string> commits,string uploadedHead)
    {
        QuickStopButton.Visibility=Visibility.Visible;QuickStopButton.IsEnabled=true;
        try{
            var result=await ExecuteReviewedUploadAsync((stop,progress)=>_deployment.ExecuteQuickDirectUploadAsync(reviewed,root,sensitiveConfirmed,
                CancellationToken.None,stop,progress),review:reviewed.PreviewReview,target:bound);
            _stopDeployment=null;
            QuickStopButton.IsEnabled=false;QuickStopButton.Visibility=Visibility.Collapsed;
            StopDeploymentButton.IsEnabled=false;
            var failed=result.Items.Count(x=>x.Status==DeploymentItemStatus.Failed||x.Status==DeploymentItemStatus.Blocked);
            var outcome=$"{result.UploadedCount} uploaded • {result.SkippedCount} skipped • {failed} failed/blocked.";
            ShowQuickNotice(outcome+" See deployment history for details.",failed>0||result.Stopped);
            if(result.Stopped||commits.Count==0||(result.UploadedCount==0&&!result.Items.Any(i=>i.Operation.ProjectExcluded)))return;
            var verifying=true;
            try
            {
                QuickOperationProgress.Visibility=Visibility.Visible;
                QuickOperationProgress.IsIndeterminate=true;
                HistorySyncStatus.Text="Verifying publication on the saved host…";
                var pathProgress=new Progress<PublicationPathProgress>(p=>{
                    if(verifying&&_gitMutationInProgress)UpdateQuickPublicationProgress(p);
                });
                var service=((App)Application.Current).Services.GetRequiredService<DesktopCommitPublicationService>();
                var checks=await service.VerifyAfterUploadAsync(root,commits,bound,result,_projects,CancellationToken.None,uploadedHead:uploadedHead,pathProgress:pathProgress);
                if(ViewModel.RepositoryPath==root&&QuickTarget() is {} current&&
                    ServerTargetIdentity.Fingerprint(current)==ServerTargetIdentity.Fingerprint(bound))
                {
                    _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(p=>p.RepositoryPath==root);
                    RefreshPublicationBadges();
                }
                var published=checks.Count(c=>c.Result.State==CommitPublicationState.Published);
                var partial=checks.Count(c=>c.Result.State==CommitPublicationState.Partial);
                var unknown=checks.Count(c=>c.Result.State==CommitPublicationState.Unknown);
                var notPublished=checks.Count(c=>c.Result.State==CommitPublicationState.NotPublished);
                var excluded=checks.Count(c=>c.Result.State==CommitPublicationState.Excluded);
                HistorySyncStatus.Text="Publication check completed.";
                ShowQuickNotice($"{outcome} Host check: {published} published, {partial} partial, {notPublished} not published, {excluded} excluded, {unknown} unknown.",
                    failed>0||published+excluded!=checks.Count);
            }
            catch(Exception)
            {
                HistorySyncStatus.Text="Publication check unavailable.";
                ShowQuickNotice(outcome+" Transfer result saved; publication check unavailable. Click the badge to retry.",true);
            }
            finally{verifying=false;HideQuickOperationDetails();}
        }finally{QuickStopButton.Visibility=Visibility.Collapsed;}
    }
}
