using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private HistorySelectionDraft? _historyDraft;
    private bool _historyDiffOpen;
    private bool _historySelectionLoading,_historyBrowsing;

    private void ResetHistorySelection()
    {
        _historyDraft = null;
        if (HistorySelectionStatus is not null) HistorySelectionStatus.Text = "No commits or files collected.";
    }

    private HistorySelectionDraft CurrentHistoryDraft()
    {
        var context = ViewModel.GetHistoryContext();
        if (_historyDraft is null) _historyDraft = new HistorySelectionDraft(context, ViewModel.HistoryRef);
        if (_historyDraft.Context != context || _historyDraft.Reference != ViewModel.HistoryRef)
        {
            ResetHistorySelection();
            throw new InvalidOperationException("The repository or history reference changed. Collect the files again.");
        }
        return _historyDraft;
    }

    private bool HistorySelectionBusy => _historyDiffOpen || _historyBrowsing || _historySelectionLoading || ViewModel.IsBusy || _gitMutationInProgress || _serverFormBusy || _deployment.IsExecuting;

    private void HistoryRefPicker_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHistoryRefActions();

    private void UpdateHistoryRefActions()
    {
        if (HistoryRefPicker is null || HistoryBrowseButton is null || HistoryFetchButton is null ||
            HistorySwitchButton is null || HistoryPullButton is null) return;
        var reference = HistoryRefPicker.SelectedItem as string;
        if(HistorySelectedRefLabel is not null)
        {
            HistorySelectedRefLabel.Text=reference is null?"Choose a branch":reference=="HEAD"?"HEAD":
                reference.StartsWith("refs/heads/",StringComparison.Ordinal)?reference["refs/heads/".Length..]:
                reference.StartsWith("refs/remotes/",StringComparison.Ordinal)?reference["refs/remotes/".Length..]:reference;
            ToolTipService.SetToolTip(HistorySelectedRefLabel,reference??"Choose a branch");
        }
        var open = ViewModel.RepositoryPath is not null && !HistorySelectionBusy;
        var isRemote = reference?.StartsWith("refs/remotes/", StringComparison.Ordinal) == true;
        var isCurrent = reference == "HEAD" || reference == "refs/heads/" + ViewModel.BranchName;
        var selectable = reference is not null && ViewModel.HistoryRefs.Contains(reference);
        HistoryBrowseButton.IsEnabled = open && selectable;
        HistoryFetchButton.IsEnabled = open;
        HistorySwitchButton.IsEnabled = open && selectable && !isCurrent;
        HistorySwitchButton.Content = isRemote ? "Track / switch" : "Switch";
        HistoryPullButton.IsEnabled = open && selectable;
        HistoryPullButton.Content = isCurrent ? "Git Pull" : (isRemote ? "Track / switch & pull" : "Switch & pull");
        if(HistoryBranchesList is not null)HistoryBranchesList.IsEnabled=open;
        RefreshHistoryInspectionButtons();
        QueueHistoryBranchRefresh();
    }

    private async void HistoryFetchRefs_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginGitMutation("Fetching all remote branches...")) return;
        var selected = HistoryRefPicker.SelectedItem as string;
        try
        {
            RequiredRepository();
            ResetHistorySelection();
            HistorySyncStatus.Text = "Fetching remote refs...";
            var updater = ((App)Application.Current).Services.GetRequiredService<IGitUpdateService>();
            await ViewModel.FetchHistoryRefsAsync(updater, CancellationToken.None);
            if (ViewModel.ErrorMessage is { } error) throw new InvalidOperationException(error);
            HistoryRefPicker.SelectedItem = selected is not null && ViewModel.HistoryRefs.Contains(selected) ? selected : ViewModel.HistoryRef;
            UpdateHistoryCounts();
            HistorySyncStatus.Text = "Fetched all remotes. Select a branch to browse, switch or pull; working files are unchanged.";
            await ReadQuickGitStatusAsync();
            ShowQuickNotice("Fetch completed. " + (_currentProject?.GitSummary ?? "Remote refs refreshed."), false);
        }
        catch (Exception ex) { HistorySyncStatus.Text = ex.Message; ShowError(ex.Message); }
        finally { EndGitMutation(); UpdateHistoryRefActions(); }
    }

    private async void HistorySwitchRef_Click(object sender, RoutedEventArgs e) => await HistorySwitchOrPullAsync(false);
    private async void HistoryPullRef_Click(object sender, RoutedEventArgs e) => await HistorySwitchOrPullAsync(true);

    private async Task HistorySwitchOrPullAsync(bool pull)
    {
        if (HistoryRefPicker.SelectedItem is not string reference)
        {
            HistorySyncStatus.Text = "Choose a branch before pulling or switching.";
            return;
        }
        if (!TryBeginGitMutation(pull ? "Preparing selected branch and Pull..." : "Checking out selected branch...")) return;
        try
        {
            RequireEmptyReviewQueue();
            RequiredRepository();
            ResetHistorySelection();
            HistorySyncStatus.Text = pull ? "Checking selected branch and upstream..." : "Checking out selected branch...";
            var updater = ((App)Application.Current).Services.GetRequiredService<IGitUpdateService>();
            var switched = await ViewModel.SwitchHistoryRefAsync(updater, reference, pull, CancellationToken.None);
            if (switched is null)
            {
                var error = ViewModel.ErrorMessage ?? "Checkout did not complete.";
                await ViewModel.RefreshCurrentRepositoryAsync(); // reflect the actual branch even if checkout partially succeeded
                throw new InvalidOperationException(error);
            }
            ClearBaselineInput(); _pendingTargetFingerprint = null; ResetProjectFiles();
            var checkoutMessage = switched.Created ? $"Created and checked out {switched.Branch} tracking the selected remote." : $"Checked out {switched.Branch}.";
            if (pull)
            {
                HistorySyncStatus.Text = checkoutMessage + " Pulling fast-forward only...";
                await ViewModel.PullLatestAsync(updater, CancellationToken.None);
                if (ViewModel.ErrorMessage is { } error)
                {
                    await ViewModel.RefreshCurrentRepositoryAsync();
                    throw new InvalidOperationException(checkoutMessage + " Pull did not complete: " + error);
                }
            }
            var activeRef = "refs/heads/" + ViewModel.BranchName;
            HistoryRefPicker.SelectedItem = ViewModel.HistoryRefs.Contains(activeRef) ? activeRef : "HEAD";
            RefreshGitMutationSurface(pull ? ViewModel.ReviewDetail : checkoutMessage);
            UpdateHistoryCounts();
            HistorySyncStatus.Text = pull ? checkoutMessage + " " + ViewModel.ReviewDetail : checkoutMessage;
            await ReadQuickGitStatusAsync();
            ShowQuickNotice(pull ? "Pull completed. " + ViewModel.ReviewDetail : checkoutMessage, false);
        }
        catch (Exception ex) { HistorySyncStatus.Text = ex.Message; ShowError(ex.Message); }
        finally { EndGitMutation(); UpdateHistoryRefActions(); RefreshDeploymentSurface(); }
    }

    private async void BrowseCommitRef_Click(object sender,RoutedEventArgs e)
    {
        if(HistoryRefPicker.SelectedItem is string reference)
            await BrowseSelectedHistoryRefAsync(reference,forceRefresh:true);
    }

    private async Task BrowseSelectedHistoryRefAsync(string reference,bool forceRefresh=false)
    {
        if(HistorySelectionBusy||!ViewModel.HistoryRefs.Contains(reference)||ViewModel.RepositoryPath is not {} root)return;
        if(!forceRefresh&&ViewModel.HistoryRef==reference){HistoryRefPicker.SelectedItem=reference;return;}
        _historyBrowsing=true;
        try
        {
            CommitsList.IsEnabled=false;CommitFilesList.IsEnabled=false;
            HistoryRefPicker.SelectedItem=reference;
            HistorySyncStatus.Text=$"Reading {reference} history…";
            UpdateHistoryRefActions();
            UpdateHistoryCounts();
            ResetHistorySelection();
            await ViewModel.BrowseHistoryRefAsync(reference,CancellationToken.None);
            if(ViewModel.ErrorMessage is {} error)throw new InvalidOperationException(error);
            if(ViewModel.RepositoryPath!=root||ViewModel.HistoryRef!=reference)
                throw new InvalidOperationException("The selected history could not be loaded.");
            HistorySyncStatus.Text="History loaded (read-only). Checked-out branch and working files are unchanged.";
        }
        catch(Exception ex)
        {
            HistoryRefPicker.SelectedItem=ViewModel.HistoryRefs.Contains(ViewModel.HistoryRef)?ViewModel.HistoryRef:"HEAD";
            HistorySyncStatus.Text=ex.Message;
        }
        finally
        {
            _historyBrowsing=false;
            CommitsList.IsEnabled=true;CommitFilesList.IsEnabled=true;
            UpdateHistoryRefActions();UpdateHistoryCounts();QueueHistoryBranchRefresh();
        }
    }

    private void UpdateHistoryCounts()
    {
        if (HistoryCommitCount is null || HistoryCommitPathsTitle is null || HistoryFileCount is null || CommitsList is null || CommitFilesList is null) return;
        var selected = CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
        var loaded = ViewModel.SelectedHistoryCommits;
        HistoryCommitCount.Text = $"{selected.Length} selected / {ViewModel.Commits.Count} commits";
        HistoryCommitPathsTitle.Text = selected.Length == 0 ? "Select one or more commits" :
            !ViewModel.HistorySelectionMatches(selected) ? (_historySelectionLoading || ViewModel.IsBusy ? "Loading selected commit paths…" : "Changed paths unavailable; reselect commits") :
            loaded.Count == 1 ? $"{loaded[0].ShortSha} • {ViewModel.CommitChanges.Count} changed paths" :
            $"{loaded.Count} commits • {ViewModel.CommitChanges.Count} unique changed paths";
        ToolTipService.SetToolTip(HistoryCommitPathsTitle, string.Join("\n", loaded.Select(commit => $"{commit.ShortSha} • {commit.Subject}")));
        var count = ChangedPathTree.SelectFiles<GitChange>(CommitFilesList.SelectedItems.OfType<ChangedPathRow>()).Count;
        HistoryFileCount.Text = $"{count} selected";
        RefreshHistoryInspectionButtons();
        RefreshQuickProjectSurface();
    }

    private async void CommitsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CommitFilesList is null || HistoryCommitPathsTitle is null) return;
        if (_historySelectionLoading) { UpdateHistoryCounts(); return; } // the active read will reconcile the newest selection
        if (HistorySelectionBusy) return;
        GitCommitInfo[] Snapshot() => CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
        if (ViewModel.HistorySelectionMatches(Snapshot())) { UpdateHistoryCounts(); return; }
        _historySelectionLoading = true;
        try
        {
            CommitFilesList.SelectedItems.Clear();
            CommitFilesList.IsEnabled = false;
            _collapsedHistoryPaths.Clear();
            UpdateHistoryCounts();
            await LatestHistorySelection.ReconcileAsync(Snapshot, async commits =>
            {
                await ViewModel.SelectCommitsAsync(commits, CancellationToken.None);
                if (!ViewModel.HistorySelectionMatches(Snapshot()))
                    ViewModel.ClearCommitFocus();
            });
        }
        catch (Exception ex) { ViewModel.ClearCommitFocus(); ShowError(ex.Message); }
        finally
        {
            _historySelectionLoading = false;
            CommitFilesList.IsEnabled = true;
            UpdateHistoryRefActions();
            UpdateHistoryCounts();
        }
    }

    private void CommitFilesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHistoryCounts();

    private ChangedPathRow? GetSingleHistoryInspectionRow() =>
        CommitFilesList.SelectedItems.Count == 1 &&
        CommitFilesList.SelectedItems[0] is ChangedPathRow { IsFolder: false } row ? row : null;

    private void RefreshHistoryInspectionButtons()
    {
        if (HistoryViewDiffButton is null || HistoryViewFileButton is null || CommitFilesList is null || CommitsList is null) return;
        var enabled = !_historyDiffOpen && !HistorySelectionBusy &&
            GetSingleHistoryInspectionRow() is { } row &&
            row.Files.OfType<GitChange>().SingleOrDefault() is { } file &&
            ViewModel.CommitChanges.Contains(file) &&
            ViewModel.HistorySelectionMatches(CommitsList.SelectedItems.OfType<GitCommitInfo>());
        HistoryViewDiffButton.IsEnabled = enabled;
        HistoryViewFileButton.IsEnabled = enabled;
    }

    private async void HistoryViewDiff_Click(object sender, RoutedEventArgs e)
    {
        if (GetSingleHistoryInspectionRow() is not { } row)
        { ShowError("Select exactly one changed file to view its diff."); return; }
        await OpenHistoryDiffAsync(row);
    }

    private async void HistoryViewFile_Click(object sender, RoutedEventArgs e)
    {
        if (GetSingleHistoryInspectionRow() is not { } row)
        { ShowError("Select exactly one changed file to view its full content."); return; }
        await OpenHistoryDiffAsync(row, fullFile: true);
    }

    private async Task OpenHistoryDiffAsync(ChangedPathRow row, bool fullFile = false)
    {
        if (_historyDiffOpen || HistorySelectionBusy || row.IsFolder ||
            row.Files.OfType<GitChange>().SingleOrDefault() is not { } representative) return;
        if (!ViewModel.HistorySelectionMatches(CommitsList.SelectedItems.OfType<GitCommitInfo>()) ||
            !ViewModel.CommitChanges.Contains(representative))
        { ShowError("Select a file from the current commit selection."); return; }
        var origins = ViewModel.ResolveHistoryChanges(representative.Path);
        if (origins.Count == 0) { ShowError("The selected file is no longer available."); return; }
        _historyDiffOpen = true;
        CommitsList.IsEnabled = false;
        CommitFilesList.IsEnabled = false;
        UpdateHistoryRefActions();
        try
        {
            HistoryChangedPathSource source;
            if (origins.Count == 1) source = origins[0];
            else
            {
                var picker = new ComboBox
                {
                    ItemsSource = origins,
                    DisplayMemberPath = nameof(HistoryChangedPathSource.Label),
                    PlaceholderText = "Choose the exact commit",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 280
                };
                var chooser = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "This path changed in multiple commits",
                    Content = picker,
                    PrimaryButtonText = fullFile ? "View full file" : "View diff",
                    CloseButtonText = "Cancel",
                    IsPrimaryButtonEnabled = false
                };
                picker.SelectionChanged += (_, _) => chooser.IsPrimaryButtonEnabled = picker.SelectedItem is HistoryChangedPathSource;
                if (await chooser.ShowAsync() != ContentDialogResult.Primary || picker.SelectedItem is not HistoryChangedPathSource chosen) return;
                source = chosen;
            }
            var commit = source.Commit;
            var file = source.Change;
            bool IsCurrent() => ViewModel.SelectedSection == WorkspaceSection.Commits &&
                ViewModel.HistorySelectionMatches(CommitsList.SelectedItems.OfType<GitCommitInfo>()) &&
                ViewModel.ResolveHistoryChanges(file.Path).Contains(source);
            if (!IsCurrent())
            { ShowError("History changed. Select the file again."); return; }

            var metadata = $"Commit: {commit.Sha}\n{file.Kind} • {file.Path}" +
                (file.OriginalPath is null ? "" : $"\nPrevious path: {file.OriginalPath}");
            if (fullFile)
            {
                var preview = await ViewModel.GetSelectedCommitFilePreviewAsync(commit, file, CancellationToken.None);
                if (!IsCurrent()) return;
                var version = file.Kind == GitChangeKind.Deleted ? "Previous version (first parent)" : "Committed version";
                metadata += $"\n{version}: {preview.CommitSha}";
                if(preview.Text is null)
                    await ShowHistoryInspectionDialogAsync($"Full file • {commit.ShortSha}", metadata,
                        preview.UnavailableReason ?? "Text preview unavailable.","Read-only • no text preview");
                else
                {
                    var context=ViewModel.GetHistoryContext();
                    // A deleted revision is historical only; it must not resurrect/overwrite a file.
                    var editableRoot=file.Kind==GitChangeKind.Deleted?null:context.RootPath;
                    var runner=((App)Application.Current).Services.GetRequiredService<RaayaGitDeploy.Infrastructure.GitCli.IGitProcessRunner>();
                    async Task VerifyWorkingCopy()
                    {
                        if(!IsCurrent()||ViewModel.GetHistoryContext()!=context)
                            throw new InvalidOperationException("The selected repository or commit context changed.");
                        var head=await runner.RunAsync(context.RootPath,["rev-parse","HEAD"],CancellationToken.None);
                        var branch=await runner.RunAsync(context.RootPath,["branch","--show-current"],CancellationToken.None);
                        if(head.ExitCode!=0||branch.ExitCode!=0||head.StandardOutput.Trim()!=context.HeadSha||branch.StandardOutput.Trim()!=context.BranchName)
                            throw new InvalidOperationException("The checked-out branch or HEAD changed. Reopen the working copy.");
                        var index=await runner.RunAsync(context.RootPath,["--literal-pathspecs","ls-files","--stage","-z","--",file.Path],CancellationToken.None);
                        var entries=index.StandardOutput.Split('\0',StringSplitOptions.RemoveEmptyEntries);
                        if(index.ExitCode!=0||entries.Length!=1||!entries[0].EndsWith(" 0\t"+file.Path,StringComparison.Ordinal)||
                            !(entries[0].StartsWith("100644 ",StringComparison.Ordinal)||entries[0].StartsWith("100755 ",StringComparison.Ordinal)))
                            throw new InvalidOperationException("The current path is not a single tracked regular file. Open it separately from Project files.");
                    }
                    var editor=new CodeEditorWindow(file.Path,preview.Text,metadata,editableRoot,VerifyWorkingCopy);
                    await editor.ShowAsync();
                }
            }
            else
            {
                await ViewModel.SelectCommitFileAsync(commit, file, CancellationToken.None);
                if (!IsCurrent() || ViewModel.SelectedCommitDiffCommit != commit ||
                    ViewModel.SelectedCommitFile != file || ViewModel.SelectedCommitDiffText is not { } diff) return;
                const int maxDiffCharacters = 256 * 1024;
                var truncated = diff.Length > maxDiffCharacters;
                if (truncated)
                {
                    var length = char.IsHighSurrogate(diff[maxDiffCharacters - 1]) ? maxDiffCharacters - 1 : maxDiffCharacters;
                    diff = diff[..length];
                }
                await ShowHistoryInspectionDialogAsync($"Commit diff • {commit.ShortSha}", metadata,
                    string.IsNullOrEmpty(diff) ? "No textual diff for this commit and file." : diff,
                    truncated ? "Read-only • diff display limited to the first 256 Ki characters" : "Read-only • committed diff");
            }
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _historyDiffOpen = false;
            CommitsList.IsEnabled = true;
            CommitFilesList.IsEnabled = true;
            UpdateHistoryRefActions();
            CommitFilesList.Focus(FocusState.Programmatic);
        }
    }

    private async Task ShowHistoryInspectionDialogAsync(string title, string metadata, string code, string status)
    {
        // Override the dialog template's default narrow width, not just ContentDialog.MaxWidth.
        // Leave room for native title, metadata, footer and the safe area of the actual XamlRoot.
        var dialogWidth = Math.Max(240, Math.Min(1280, XamlRoot.Size.Width - 48));
        var contentWidth = Math.Max(180, dialogWidth - 64);
        var contentHeight = Math.Max(150, Math.Min(760, XamlRoot.Size.Height - 200));
        var grid = new Grid { Width = contentWidth, Height = contentHeight, RowSpacing = 8 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var metadataText = new TextBlock { Text = metadata, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            FontSize = 12, FlowDirection = FlowDirection.LeftToRight };
        var metadataScroll = new ScrollViewer { MaxHeight = Math.Min(100, contentHeight / 3),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = metadataText };
        grid.Children.Add(metadataScroll);

        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center });
        var wrap = new CheckBox { Content = "Wrap long lines", IsChecked = true, MinWidth = 0 };
        Grid.SetColumn(wrap, 1);
        toolbar.Children.Add(wrap);
        Grid.SetRow(toolbar, 1);
        grid.Children.Add(toolbar);

        var codeText = new TextBlock
        {
            Text = code, FontFamily = new FontFamily("Consolas"), FontSize = 13, TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(8)
        };
        var scroll = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsTabStop = true, Content = codeText
        };
        wrap.Checked += (_, _) =>
        {
            codeText.TextWrapping = TextWrapping.Wrap;
            scroll.HorizontalScrollMode = ScrollMode.Disabled;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        };
        wrap.Unchecked += (_, _) =>
        {
            codeText.TextWrapping = TextWrapping.NoWrap;
            scroll.HorizontalScrollMode = ScrollMode.Enabled;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        };
        var codePanel = new Border
        {
            Style = Application.Current.Resources["WorkbenchCodePanelStyle"] as Style,
            Child = scroll
        };
        Grid.SetRow(codePanel, 2);
        grid.Children.Add(codePanel);

        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = grid,
            CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close, MaxWidth = dialogWidth };
        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth;
        dialog.Resources["ContentDialogMinWidth"] = Math.Min(320, dialogWidth);
        dialog.Opened += (_, _) => scroll.Focus(FocusState.Programmatic);
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape) return;
            args.Handled = true;
            dialog.Hide();
        };
        await dialog.ShowAsync();
    }

    private void HistoryCollectCommits_Click(object sender, RoutedEventArgs e)
    {
        if (HistorySelectionBusy) return;
        try
        {
            var commits = CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
            if (commits.Length == 0) throw new InvalidOperationException("Select one or more commits first.");
            var draft = CurrentHistoryDraft();
            foreach (var commit in commits) draft.AddCommit(commit.Sha);
            HistorySelectionStatus.Text = draft.Summary;
            ShowError(string.Empty);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void HistoryCollectFiles_Click(object sender, RoutedEventArgs e)
    {
        if (HistorySelectionBusy) return;
        try
        {
            if (!ViewModel.HistorySelectionMatches(CommitsList.SelectedItems.OfType<GitCommitInfo>()))
                throw new InvalidOperationException("Wait for the selected commits to load, then select changed files.");
            var files = ChangedPathTree.SelectFiles<GitChange>(CommitFilesList.SelectedItems.OfType<ChangedPathRow>());
            var selections = ViewModel.BuildHistoryFileSelections(files);
            var draft = CurrentHistoryDraft();
            foreach (var selection in selections) draft.AddPaths(selection.Sha, selection.Paths!);
            HistorySelectionStatus.Text = draft.Summary;
            ShowError(string.Empty);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void HistoryClearSelection_Click(object sender, RoutedEventArgs e)
    {
        if (!HistorySelectionBusy) ResetHistorySelection();
    }

    private async void HistoryReviewQueue_Click(object sender, RoutedEventArgs e)
    {
        HistoryQueueFlyout?.Hide();
        if (!TryBeginGitMutation("Reviewing history selection...")) return;
        try
        {
            if (_deployment.Queue.Items.Count != 0)
                throw new InvalidOperationException("Clear the existing Deploy Queue before adding a history selection.");
            var draft = CurrentHistoryDraft();
            if (draft.CommitCount == 0) throw new InvalidOperationException("Collect commits or individual files before review.");
            await _deployment.LoadServersAsync(CancellationToken.None);
            var profile = RequiredDeploymentTarget();
            var fingerprint = ServerTargetIdentity.Fingerprint(profile);
            var requests = draft.Snapshot();
            var preview = await ViewModel.ReviewHistoryDeploymentAsync(draft.Context, requests, CancellationToken.None);
            var uploadCount = preview.Changes.Count(change => change.Kind != GitChangeKind.Deleted);
            var deleteCount = preview.Changes.Count - uploadCount;
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock {
                Text = $"{profile.DisplayName} • {profile.Host}:{profile.Port} • {profile.RemoteRoot}\n{preview.Context.BranchName} @ {preview.Context.HeadSha}\n{preview.CommitCount} commit(s), {uploadCount} upload(s), {deleteCount} delete(s).\nUploads use CURRENT checked-out HEAD files. Review each final path below. The deployed baseline will not advance.",
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            });
            content.Children.Add(new ScrollViewer { MaxHeight = 350,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    Text = string.Join("\n", preview.Changes.Select(change => $"{(change.Kind == GitChangeKind.Deleted ? "DELETE" : "UPLOAD")}  {change.Path}")) } });
            var confirmation = new ContentDialog { XamlRoot = XamlRoot, Title = "Queue reviewed history files?",
                Content = content, PrimaryButtonText = "Queue selected", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            if (ViewModel.HistoryRef != draft.Reference || _deployment.Servers.SelectedProfile != profile)
                throw new InvalidOperationException("The history reference or server changed. Review the selection again.");
            var checkedPreview = await ViewModel.ReviewHistoryDeploymentAsync(draft.Context, requests, CancellationToken.None);
            if (checkedPreview.Context != preview.Context || !checkedPreview.Changes.SequenceEqual(preview.Changes))
                throw new InvalidOperationException("The selected history paths changed. Review again.");
            _deployment.Queue.AddHistorySelection(checkedPreview, fingerprint);
            ResetHistorySelection();
            DeployResultText.Text = $"Queued {checkedPreview.Changes.Count} history operation(s). Run Dry Run, then confirm deployment.";
            RefreshDeploymentSurface();
            NavigateToSection(WorkspaceSection.DeployQueue);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { EndGitMutation(); RefreshDeploymentSurface(); }
    }
}
