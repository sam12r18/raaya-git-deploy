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
            $"{count} file(s) selected ({count - visible} in collapsed folders). Git metadata and symbolic links are excluded. Folders are browsed, not uploaded recursively.";
        ProjectFilesUploadButton.IsEnabled = count > 0;
    }

    private void ProjectFiles_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_refreshingProjectFiles || _projectBrowser is null) return;
        // Clicking a folder to navigate must not deselect files already chosen elsewhere.
        if (args.AddedItems.OfType<ProjectFileRow>().Any(row => row.IsFolder))
        {
            DispatcherQueue.TryEnqueue(RefreshProjectFilesSurface);
            return;
        }
        foreach (var row in args.RemovedItems.OfType<ProjectFileRow>()) _projectBrowser.SetSelected(row, false);
        foreach (var row in args.AddedItems.OfType<ProjectFileRow>()) _projectBrowser.SetSelected(row, true);
        UpdateProjectFilesStatus();
    }

    private static ProjectFileRow? FindProjectFileRow(object source)
    {
        for (var item = source as DependencyObject; item is not null; item = VisualTreeHelper.GetParent(item))
            if (item is FrameworkElement { DataContext: ProjectFileRow row }) return row;
        return null;
    }

    private void ProjectFilesExpand_Click(object sender, RoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || sender is not FrameworkElement { DataContext: ProjectFileRow { IsFolder: true } row }) return;
        try { _projectBrowser.Toggle(row); RefreshProjectFilesSurface(); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void ProjectFiles_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || FindProjectFileRow(args.OriginalSource) is not { IsFolder: true } row) return;
        try { _projectBrowser.Toggle(row); RefreshProjectFilesSurface(); }
        catch (Exception ex) { ShowError(ex.Message); }
        args.Handled = true;
    }

    private void ProjectFiles_RightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (HistorySelectionBusy || _projectBrowser is null || FindProjectFileRow(args.OriginalSource) is not { IsFolder: false } row) return;
        if (!_projectBrowser.Selected.Contains(row.RelativePath))
        {
            _projectBrowser.ClearSelection();
            _refreshingProjectFiles = true;
            ProjectFilesList.SelectedItems.Clear();
            _refreshingProjectFiles = false;
            ProjectFilesList.SelectedItems.Add(row);
        }
        var upload = new MenuFlyoutItem { Text = "Upload selected…" };
        upload.Click += ProjectFilesUpload_Click;
        var menu = new MenuFlyout();
        menu.Items.Add(upload);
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
