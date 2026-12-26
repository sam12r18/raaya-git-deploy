using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private ProjectFileBrowser? _projectBrowser;
    private bool _refreshingProjectFiles;
    private CancellationTokenSource? _folderSelectionCancellation;

    private void ResetProjectFiles()
    {
        _projectBrowser = null;
        if (ProjectFilesList is not null) RefreshProjectFilesSurface();
    }

    private void LoadProjectFiles()
    {
        var root = ViewModel.RepositoryPath;
        if (_projectBrowser is not null || string.IsNullOrWhiteSpace(root)) return;
        try { _projectBrowser = new ProjectFileBrowser(root); RefreshProjectFilesSurface(); }
        catch (Exception ex) { ProjectFilesStatus.Text = ex.Message; }
    }

    private void RefreshProjectFilesSurface()
    {
        _refreshingProjectFiles = true;
        try
        {
            var rows = _projectBrowser?.Rows ?? Array.Empty<ProjectFileRow>();
            ProjectFilesList.ItemsSource = rows;
            if (_projectBrowser is not null)
            {
                var selected = _projectBrowser.Selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows.Where(row => selected.Contains(row.RelativePath)))
                    ProjectFilesList.SelectedItems.Add(row);
            }
        }
        finally { _refreshingProjectFiles = false; }
        UpdateProjectFilesStatus();
    }

    private void UpdateProjectFilesStatus()
    {
        var count = _projectBrowser?.Selected.Count ?? 0;
        var visible = ProjectFilesList.SelectedItems.OfType<ProjectFileRow>().Count(row => !row.IsFolder);
        ProjectFilesStatus.Text = _projectBrowser is null ? "Open a repository to browse project files." :
            $"{count} file(s) selected ({Math.Max(0, count - visible)} in collapsed folders). Git metadata and symbolic links are excluded. Folder selection includes all eligible descendant files." +
            (_projectBrowser.LastInvalidatedSelectionCount > 0 ? $" {_projectBrowser.LastInvalidatedSelectionCount} missing or excluded file(s) deselected." : "");
        ProjectFilesUploadButton.IsEnabled = ProjectFilesAddButton.IsEnabled = count > 0 && _folderSelectionCancellation is null;
    }

    private void ProjectFiles_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_refreshingProjectFiles || _projectBrowser is null) return;
        // Clicking a folder to navigate must not deselect files already chosen elsewhere.
        if (args.AddedItems.OfType<ProjectFileRow>().Any(row => row.IsFolder) && !args.AddedItems.OfType<ProjectFileRow>().Any(row => !row.IsFolder))
        {
            DispatcherQueue.TryEnqueue(RefreshProjectFilesSurface);
            return;
        }
        try
        {
            foreach (var row in args.RemovedItems.OfType<ProjectFileRow>()) _projectBrowser.SetSelected(row, false);
            foreach (var row in args.AddedItems.OfType<ProjectFileRow>()) _projectBrowser.SetSelected(row, true);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        UpdateVisibleProjectFileChecks();
    }

    private void UpdateVisibleProjectFileChecks()
    {
        if (_projectBrowser is null) return;
        foreach (var row in ProjectFilesList.Items.OfType<ProjectFileRow>())
            row.IsChecked = _projectBrowser.SelectionState(row);
        UpdateProjectFilesStatus();
    }

    private static ProjectFileRow? FindProjectFileRow(object source)
    {
        for (var item = source as DependencyObject; item is not null; item = VisualTreeHelper.GetParent(item))
            if (item is FrameworkElement { DataContext: ProjectFileRow row }) return row;
        return null;
    }

    private async void ProjectFilesCheckbox_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is not { } browser || sender is not CheckBox { DataContext: ProjectFileRow row } check) return;
        try
        {
            if (!row.IsFolder)
            {
                browser.SetSelected(row, check.IsChecked == true);
                _refreshingProjectFiles = true;
                try
                {
                    if (check.IsChecked == true && !ProjectFilesList.SelectedItems.Contains(row)) ProjectFilesList.SelectedItems.Add(row);
                    if (check.IsChecked != true && ProjectFilesList.SelectedItems.Contains(row)) ProjectFilesList.SelectedItems.Remove(row);
                }
                finally { _refreshingProjectFiles = false; }
                UpdateVisibleProjectFileChecks();
                return;
            }
            if (browser.SelectionState(row) == true)
            {
                browser.DeselectFolder(row);
                RefreshProjectFilesSurface();
                return;
            }
            if (!TryBeginGitMutation("Collecting project folder files...")) return;
            using var cancel = new CancellationTokenSource();
            _folderSelectionCancellation = cancel;
            ProjectFilesList.IsEnabled = false;
            ProjectFilesCancelSelectionButton.Visibility = Visibility.Visible;
            UpdateProjectFilesStatus();
            ProjectFilesStatus.Text = $"Selecting all eligible files in {row.RelativePath}…";
            try
            {
                var files = await Task.Run(() => browser.EnumerateFolderSelection(row, cancel.Token), cancel.Token);
                if (cancel.IsCancellationRequested || !ReferenceEquals(browser, _projectBrowser)) return;
                browser.SelectFolder(row, files);
            }
            catch (OperationCanceledException) { ShowError(string.Empty); }
            finally
            {
                _folderSelectionCancellation = null;
                ProjectFilesList.IsEnabled = true;
                ProjectFilesCancelSelectionButton.Visibility = Visibility.Collapsed;
                EndGitMutation();
            }
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { if (row.IsFolder) RefreshProjectFilesSurface(); }
    }

    private void ProjectFilesCancelSelection_Click(object sender, RoutedEventArgs args) => _folderSelectionCancellation?.Cancel();

    private void ProjectFilesAdd_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is not { } browser || browser.Selected.Count == 0) return;
        try
        {
            var root = RequiredRepository();
            if (browser.Root != System.IO.Path.GetFullPath(root)) throw new InvalidOperationException("The selected repository changed.");
            var count = _deployment.Queue.AddProjectFiles(root, browser.Selected);
            DeployResultText.Text = $"{count} new file(s) added from Project files. Review the destination before transferring. No files have been uploaded.";
            RefreshDeploymentSurface();
            NavigateToSection(WorkspaceSection.DeployQueue);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void ProjectFilesExpand_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || sender is not FrameworkElement { DataContext: ProjectFileRow { IsFolder: true } row }) return;
        try { _projectBrowser.Toggle(row); RefreshProjectFilesSurface(); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async void ProjectFiles_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || FindProjectFileRow(args.OriginalSource) is not { } row) return;
        // A checkbox or row action already handles the gesture. Do not double-toggle or open another editor.
        for (var element = args.OriginalSource as DependencyObject; element is not null && element != ProjectFilesList; element = VisualTreeHelper.GetParent(element))
            if (element is Button or CheckBox) return;
        args.Handled = true;
        try
        {
            if (row.IsFolder) { _projectBrowser.Toggle(row); RefreshProjectFilesSurface(); }
            else await OpenProjectFileInEditorAsync(row);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async void ProjectFilesOpenEditor_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ProjectFileRow { IsFolder: false } row })
            await OpenProjectFileInEditorAsync(row);
    }

    private bool _openingProjectFileEditor;
    private async Task OpenProjectFileInVSCodeAsync(ProjectFileRow row)
    {
        if (_openingProjectFileEditor || HistorySelectionBusy || _projectBrowser is not { } browser || row.IsFolder) return;
        _openingProjectFileEditor = true;
        try
        {
            var root = RequiredRepository();
            if (!string.Equals(browser.Root, System.IO.Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected repository changed.");
            var editor = ProjectFileEditor.FindInstalled(visualStudioCodeOnly:true)
                ?? throw new InvalidOperationException("Install Visual Studio Code to open this file externally.");
            if (row.IsSensitive || ProjectFileBrowser.IsSensitivePath(row.RelativePath))
            {
                var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = "Open sensitive file?",
                    Content = "This file may contain credentials or private data. Open it locally in " + editor.Name + " only if you trust that editor and its extensions.",
                    PrimaryButtonText = "Open locally", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            }
            if (!ReferenceEquals(browser, _projectBrowser) || !string.Equals(ViewModel.RepositoryPath, root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected repository changed.");
            using var process = Process.Start(ProjectFileEditor.Prepare(root, row, editor));
            if (process is null) throw new InvalidOperationException("The code editor did not start.");
        }
        catch (Exception error) { ShowError(error.Message); }
        finally { _openingProjectFileEditor = false; }
    }

    private async Task OpenProjectFileInEditorAsync(ProjectFileRow row)
    {
        if(_openingProjectFileEditor||HistorySelectionBusy||_projectBrowser is not { } browser||row.IsFolder)return;
        _openingProjectFileEditor=true;
        try
        {
            var root=RequiredRepository();
            var context=ViewModel.GetHistoryContext();
            if(!string.Equals(browser.Root,Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected repository changed.");
            if(row.IsSensitive||ProjectFileBrowser.IsSensitivePath(row.RelativePath))
            {
                var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="Open sensitive file?",
                    Content="This file may contain private data or credentials. Open it in the offline built-in editor only if intended.",
                    PrimaryButtonText="Open locally",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
                if(await confirm.ShowAsync()!=ContentDialogResult.Primary)return;
            }
            var runner=((App)Application.Current).Services.GetRequiredService<IGitProcessRunner>();
            async Task VerifyWorkingCopy()
            {
                if(!ReferenceEquals(browser,_projectBrowser)||ViewModel.GetHistoryContext()!=context)
                    throw new InvalidOperationException("The selected project or branch changed. Reopen the file.");
                _=ProjectFileBrowser.ValidateFile(root,row.RelativePath);
                var head=await runner.RunAsync(root,["rev-parse","HEAD"],CancellationToken.None);
                var branch=await runner.RunAsync(root,["branch","--show-current"],CancellationToken.None);
                if(head.ExitCode!=0||branch.ExitCode!=0||head.StandardOutput.Trim()!=context.HeadSha||branch.StandardOutput.Trim()!=context.BranchName)
                    throw new InvalidOperationException("The checked-out branch or HEAD changed. Reopen the file.");
                if(!ReferenceEquals(browser,_projectBrowser)||ViewModel.GetHistoryContext()!=context)
                    throw new InvalidOperationException("The selected project changed.");
            }
            await VerifyWorkingCopy();
            var editor=new CodeEditorWindow(row.RelativePath,string.Empty,"LOCAL WORKING COPY • "+root+"\n"+row.RelativePath,root,VerifyWorkingCopy,localSnapshot:true);
            await editor.ShowAsync();
            if(editor.WasSaved&&ReferenceEquals(browser,_projectBrowser))
            { browser.RefreshFileMetadata(row.RelativePath);RefreshProjectFilesSurface(); }
        }
        catch(Exception ex){ShowError(ex.Message);}
        finally{_openingProjectFileEditor=false;}
    }

    private void ProjectFilesFormatBadge_Loaded(object sender,RoutedEventArgs e)
    {
        if(sender is Border badge)ApplyProjectFileFormatBadge(badge);
    }

    private void ProjectFilesFormatBadge_DataContextChanged(FrameworkElement sender,DataContextChangedEventArgs e)
    {
        if(sender is Border badge)ApplyProjectFileFormatBadge(badge);
    }

    private void ProjectFilesFormatBadge_ThemeChanged(FrameworkElement sender,object args)
    {if(sender is Border badge)ApplyProjectFileFormatBadge(badge);}

    private static void ApplyProjectFileFormatBadge(Border badge)
    {
        if(badge.DataContext is not ProjectFileRow row||badge.Child is not TextBlock text)return;
        badge.Visibility=row.IsFolder?Visibility.Collapsed:Visibility.Visible;
        var dark=badge.ActualTheme==ElementTheme.Dark;
        var color=row.TypeBadge switch
        {
            "HTML" or "JSX" => dark?"#FFB688":"#9A410B",
            "JS" => dark?"#FFE38C":"#765600",
            "TS" or "CSS" or "CS" or "C#" => dark?"#92CCFF":"#185B97",
            "PHP" or "KT" => dark?"#D6B6FF":"#6A3899",
            "VUE" or "JSON" => dark?"#8FE0B2":"#1E7145",
            "JAVA" or "PY" or "SQL" => dark?"#FFC3A8":"#98471C",
            _ => dark?"#BFCEDC":"#506478"
        };
        var hex=color.TrimStart('#');
        var ink=Windows.UI.Color.FromArgb(255,Convert.ToByte(hex[..2],16),Convert.ToByte(hex[2..4],16),Convert.ToByte(hex[4..],16));
        text.Foreground=new SolidColorBrush(ink);
        badge.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(30,ink.R,ink.G,ink.B));
    }

    private async Task VerifyComparisonConnectionAsync(ServerProfile effective,CancellationToken ct)
    {
        var store=((App)Application.Current).Services.GetRequiredService<IServerProfileStore>();
        var saved=(await store.LoadAsync(ct)).SingleOrDefault(profile=>profile.Id==effective.Id);
        if(saved is null||saved.UsesProjectDestination||saved.AuthenticationMode!=effective.AuthenticationMode||
            saved.KeyReference!=effective.KeyReference||
            !ServerProfilePolicy.HasSameConnection(saved,effective.Host,effective.Port,effective.Username,effective.Transport)||
            !string.Equals(saved.SshHostKeySha256,effective.SshHostKeySha256,StringComparison.Ordinal)||
            (!string.Equals(saved.FtpsCertificateSha256,effective.FtpsCertificateSha256,StringComparison.OrdinalIgnoreCase)&&
                !(effective.FtpsCertificateSha256 is null&&saved.FtpsCertificateAutoPinned&&saved.FtpsCertificateSha256 is not null)))
            throw new InvalidOperationException("The saved connection changed. Reopen Project settings and compare again.");
    }

    private async Task CompareProjectFileWithHostAsync(ProjectFileBrowser browser,ProjectFileRow row,ServerProfile target)
    {
        if(!ReferenceEquals(browser,_projectBrowser)||HistorySelectionBusy||!TryBeginGitMutation("Reading actual host file for comparison…"))return;
        try
        {
            var root=RequiredRepository();
            if(!string.Equals(browser.Root,Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase)||!ReferenceEquals(QuickTarget(),target))
                throw new InvalidOperationException("The project destination changed. Open the comparison again.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var transport=((App)Application.Current).Services.GetRequiredService<IRemoteTransport>();
            if(transport is not IRemoteFolderBrowser folders||transport is not IRemoteFilePreviewReader reader)
                throw new InvalidOperationException("The selected connection does not support verified file comparison.");
            await VerifyComparisonConnectionAsync(target,timeout.Token);
            var exclusions=_currentProject?.ExclusionRules()??[];
            var result=await ProjectHostFileComparison.CompareAsync(root,row.RelativePath,target,exclusions,folders,reader,timeout.Token);
            await VerifyComparisonConnectionAsync(target,timeout.Token);
            if(!ReferenceEquals(browser,_projectBrowser)||!string.Equals(root,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase)||
                !ReferenceEquals(QuickTarget(),target))throw new InvalidOperationException("The project or destination changed. Compare again.");
            var metadata=$"LOCAL: {row.RelativePath}\nHOST: {target.DisplayName} • {target.Host}:{target.Port}\nREMOTE: {result.RemotePath}";
            await ShowHistoryInspectionDialogAsync("Compare local file with host",metadata,
                string.IsNullOrEmpty(result.Diff)?result.Detail:result.Diff,result.Detail+" No files were written.");
        }
        catch(OperationCanceledException){ShowError("Host file comparison timed out. No files were changed.");}
        catch(UnauthorizedAccessException){ShowError("Permission denied while reading the local or host file. No files were changed.");}
        catch(Exception){ShowError("Comparison could not be completed. Check project mapping, file permissions and the saved connection. No files were changed.");}
        finally{EndGitMutation();}
    }

    private void ProjectFiles_RightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || FindProjectFileRow(args.OriginalSource) is not { IsFolder: false } row) return;
        // Opening the menu or choosing the editor must not change the transfer selection.
        var browser = _projectBrowser;
        bool SelectForTransfer()
        {
            if (!ReferenceEquals(browser, _projectBrowser) || HistorySelectionBusy) return false;
            if (!browser.Selected.Contains(row.RelativePath))
            {
                browser.ClearSelection();
                browser.SetSelected(row, true);
                RefreshProjectFilesSurface();
            }
            return true;
        }
        var upload = new MenuFlyoutItem { Text = "Upload selected…" };
        upload.Click += (source, eventArgs) => { if (SelectForTransfer()) ProjectFilesUpload_Click(source, eventArgs); };
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open in built-in editor" };
        open.Click += async (_, _) => { if(ReferenceEquals(browser,_projectBrowser))await OpenProjectFileInEditorAsync(row); };
        menu.Items.Add(open);
        var vscode=new MenuFlyoutItem{Text="Open in VS Code"};
        vscode.Click+=async (_,_)=>{if(ReferenceEquals(browser,_projectBrowser))await OpenProjectFileInVSCodeAsync(row);};
        menu.Items.Add(vscode);
        var target=QuickTarget();
        var compare=new MenuFlyoutItem{Text=target is null?"Compare with host (configure destination)":"Compare with host • "+target.DisplayName,
            IsEnabled=target is not null&&!row.IsSensitive&&!ProjectFileBrowser.IsSensitivePath(row.RelativePath)};
        compare.Click+=async (_,_)=>{if(target is not null)await CompareProjectFileWithHostAsync(browser,row,target);};
        menu.Items.Add(compare);
        menu.Items.Add(upload);
        var add = new MenuFlyoutItem { Text = "Add selected to Deploy" };
        add.Click += (source, eventArgs) => { if (SelectForTransfer()) ProjectFilesAdd_Click(source, eventArgs); };
        menu.Items.Add(add);
        AddFileCopyItems(menu, row.Name, row.RelativePath,
            () => !HistorySelectionBusy && ReferenceEquals(browser, _projectBrowser));
        menu.ShowAt(ProjectFilesList, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = args.GetPosition(ProjectFilesList) });
        args.Handled = true;
    }

    private void ProjectFilesRefresh_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy) return;
        ResetProjectFiles();
        LoadProjectFiles();
    }

    private void ProjectFilesClear_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy) return;
        _projectBrowser?.ClearSelection();
        RefreshProjectFilesSurface();
    }

    private async void ProjectFilesUpload_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || _projectBrowser.Selected.Count == 0) return;
        try
        {
            var selected = _projectBrowser.Selected.ToArray();
            var context = ViewModel.GetHistoryContext();
            if (_projectBrowser.Root != System.IO.Path.GetFullPath(context.RootPath)) throw new InvalidOperationException("The selected repository changed.");
            var selection = new HistoryDeploymentPreview(context, selected.Select(path => new GitChange(path, GitChangeKind.Modified)).ToArray(), 0);
            await DirectUploadAsync(() => Task.FromResult(selection), projectFiles: selected);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }
}
