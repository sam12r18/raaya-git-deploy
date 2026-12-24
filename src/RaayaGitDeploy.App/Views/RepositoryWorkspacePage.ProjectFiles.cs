using System.Diagnostics;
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
    private async Task OpenProjectFileInEditorAsync(ProjectFileRow row)
    {
        if (_openingProjectFileEditor || HistorySelectionBusy || _projectBrowser is not { } browser || row.IsFolder) return;
        _openingProjectFileEditor = true;
        try
        {
            var root = RequiredRepository();
            if (!string.Equals(browser.Root, System.IO.Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected repository changed.");
            var editor = ProjectFileEditor.FindInstalled()
                ?? throw new InvalidOperationException("Install Visual Studio Code, Cursor or Notepad++ to open local source files.");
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
        var open = new MenuFlyoutItem { Text = "Open full file in code editor" };
        open.Click += async (_, _) => await OpenProjectFileInEditorAsync(row);
        menu.Items.Add(open);
        menu.Items.Add(upload);
        var add = new MenuFlyoutItem { Text = "Add selected to Deploy" };
        add.Click += (source, eventArgs) => { if (SelectForTransfer()) ProjectFilesAdd_Click(source, eventArgs); };
        menu.Items.Add(add);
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
