using Microsoft.UI.Xaml;
using RaayaGitDeploy.App.Services;
using RaayaGitDeploy.App.Views;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Commands;
using RaayaGitDeploy.Presentation.Deployment;
using RaayaGitDeploy.Presentation.Terminal;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App;

public sealed partial class MainWindow : Window
{
    public MainWindow(RepositoryWorkspaceViewModel viewModel, TerminalViewModel terminalViewModel, CommandsViewModel commandsViewModel, DeploymentWorkspaceViewModel deploymentViewModel, DesktopFtpCredentialStore credentialStore, ILastRepositoryStore lastRepositoryStore)
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", "RaayaGitDeploy.ico"));
        var folderPicker = new WindowsRepositoryFolderPicker(this);
        // The coordinator must own the live deployment workspace as well as the Git workspace. Without
        // this wiring the real Windows shell can switch repositories during a deployment and cannot
        // clear queue/dry-run state after a successful repository change, even though the coordinator
        // correctly enforces both invariants in isolation.
        var openCoordinator = new RepositoryOpenCoordinator(folderPicker, viewModel, deploymentViewModel, lastRepositoryStore);
        var page = new RepositoryWorkspacePage(viewModel, terminalViewModel, commandsViewModel, deploymentViewModel, openCoordinator, credentialStore);
        RootHost.Children.Add(page);
        var closing = false;
        var terminalDisposalCompleted = false;
        AppWindow.Closing += async (_, args) =>
        {
            if (terminalDisposalCompleted) return;
            if (closing) { args.Cancel = true; return; }
            args.Cancel = true;
            closing = true;
            // Do not tear down the main application while the project IDE has
            // unsaved buffers or is still completing an explicit operation.
            try
            {
                var session = page.CaptureDesktopSession();
                if (!await page.TryCloseCodeWorkspaceAsync()) { closing = false; return; }
                page.SaveDesktopSession(session);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
                closing = false;
                return;
            }
            try { await page.DisposeTerminalWorkspaceAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException)
            {
                // All session stops were already requested. Do not trap the entire application
                // behind a hung child or driver; the window can close after bounded cleanup.
                System.Diagnostics.Debug.WriteLine("Terminal workspace cleanup exceeded 15 seconds.");
            }
            finally
            {
                await Task.Yield();
                terminalDisposalCompleted = true;
                Close();
            }
        };
    }
}
