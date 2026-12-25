using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using RaayaGitDeploy.Infrastructure.GitCli;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private long _headerIconVersion;
    private static BitmapImage DefaultProjectIcon() => new(new Uri("ms-appx:///Assets/Brand/mark.png"));

    private void ResetProjectHeaderIcon()
    {
        _headerIconVersion++;
        ProjectHeaderIcon.Source = DefaultProjectIcon();
        ProjectHeaderDisplayName.Text=string.Empty;
        ProjectHeaderDisplayName.Visibility=Visibility.Collapsed;
        ProjectHeaderRepositoryPath.FontSize=15;
    }

    private async Task RefreshProjectHeaderIconAsync()
    {
        ResetProjectHeaderIcon();
        var version = _headerIconVersion;
        var project = _currentProject;
        if (project is null || !SameSettingsRoot(project.RepositoryPath,ViewModel.RepositoryPath)) return;
        if(project.DisplayName is not null)
        {
            ProjectHeaderDisplayName.Text=project.Name;
            ToolTipService.SetToolTip(ProjectHeaderDisplayName,project.Name);
            ProjectHeaderDisplayName.Visibility=Visibility.Visible;
            ProjectHeaderRepositoryPath.FontSize=12;
        }
        if (_projectIcons.Resolve(project.IconFile) is not { } path) return;
        try
        {
            var image = await ReadIconAsync(await StorageFile.GetFileFromPathAsync(path));
            if (version == _headerIconVersion && ViewModel.RepositoryPath == project.RepositoryPath) ProjectHeaderIcon.Source = image;
        }
        catch (Exception) { /* missing/corrupt local icon: default remains visible */ }
    }

    private async void ProjectListIcon_DataContextChanged(FrameworkElement sender,DataContextChangedEventArgs args)
    {
        if(sender is Grid grid) await RefreshProjectListIconAsync(grid,args.NewValue as DesktopProjectEntry);
    }

    private async void ProjectListIcon_Loaded(object sender,RoutedEventArgs args)
    {
        if(sender is Grid grid) await RefreshProjectListIconAsync(grid,grid.DataContext as DesktopProjectEntry);
    }

    private async Task RefreshProjectListIconAsync(Grid row,DesktopProjectEntry? project)
    {
        if(row.Children.Count!=2 || row.Children[0] is not SymbolIcon fallback || row.Children[1] is not Image icon) return;
        // Clear recycled rows before asynchronous decode. Never display one project's icon on another.
        fallback.Visibility=Visibility.Visible;
        icon.Visibility=Visibility.Collapsed;
        icon.Source=null;
        try
        {
            if(project is null || _projectIcons.Resolve(project.IconFile) is not { } path) return;
            var image=await ReadIconAsync(await StorageFile.GetFileFromPathAsync(path));
            if(!ReferenceEquals(row.DataContext,project)) return;
            icon.Source=image;
            icon.Visibility=Visibility.Visible;
            fallback.Visibility=Visibility.Collapsed;
        }
        catch(Exception) { /* missing/corrupt icon: keep the folder fallback */ }
    }

    private static async Task<BitmapImage> ReadIconAsync(StorageFile file)
    {
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        if (stream.Size is 0 or > DesktopProjectIconStore.MaxBytes) throw new InvalidDataException("Choose a PNG or JPEG icon up to 1 MB.");
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth is 0 or > 2048 || decoder.PixelHeight is 0 or > 2048) throw new InvalidDataException("Choose an image no larger than 2048 × 2048 pixels.");
        stream.Seek(0);
        var image = new BitmapImage { DecodePixelWidth = 128 };
        await image.SetSourceAsync(stream);
        return image;
    }

    private sealed class ProjectIconEditor
    {
        private readonly RepositoryWorkspacePage _page;
        private string? _existing;
        private StorageFile? _pending;
        private bool _picking;
        private readonly Image _preview = new() { Width = 48, Height = 48, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        private readonly TextBlock _hint = new() { Text = "PNG or JPEG, up to 1 MB. Stored locally for this project.", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        public StackPanel Panel { get; } = new() { Spacing = 6 };

        public ProjectIconEditor(RepositoryWorkspacePage page, string? existing, Action? changed = null)
        {
            _page = page; _existing = existing;
            _preview.Source = page.ProjectHeaderIcon.Source ?? DefaultProjectIcon();
            Panel.Children.Add(new TextBlock { Text = "Project icon", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var choose = new Button { Content = "Choose image…", VerticalAlignment = VerticalAlignment.Center };
            var reset = new Button { Content = "Use default", VerticalAlignment = VerticalAlignment.Center };
            choose.Click += async (_, _) =>
            {
                if (_picking) return;
                _picking = true;
                try
                {
                    var picker = new FileOpenPicker();
                    picker.FileTypeFilter.Add(".png"); picker.FileTypeFilter.Add(".jpg"); picker.FileTypeFilter.Add(".jpeg");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, ((App)Application.Current).WindowHandle);
                    var file = await picker.PickSingleFileAsync();
                    if (file is null) return;
                    var preview = await ReadIconAsync(file);
                    _pending = file;
                    _preview.Source = preview;
                    _hint.Text = file.Name + " · will be saved locally"; changed?.Invoke();
                }
                catch (Exception ex) { _hint.Text = ex.Message; }
                finally { _picking = false; }
            };
            reset.Click += (_, _) => { if (_picking) return; _pending = null; _existing = null; _preview.Source = DefaultProjectIcon(); _hint.Text = "Default application icon"; changed?.Invoke(); };
            row.Children.Add(_preview); row.Children.Add(choose); row.Children.Add(reset);
            Panel.Children.Add(row); Panel.Children.Add(_hint);
        }
        public Task<string?> SaveAsync()
        {
            if (_picking) throw new InvalidOperationException("Wait until the selected icon is loaded.");
            return _pending is { } file ? ImportAsync(file) : Task.FromResult(_existing);
        }
        private async Task<string?> ImportAsync(StorageFile file) => await _page._projectIcons.ImportAsync(file.Path,CancellationToken.None);
    }
}
