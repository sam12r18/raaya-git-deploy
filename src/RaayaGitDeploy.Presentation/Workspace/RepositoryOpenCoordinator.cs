using RaayaGitDeploy.Presentation.Deployment;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Presentation.Workspace;

public sealed class RepositoryOpenCoordinator
{
    private readonly IRepositoryFolderPicker _folderPicker;
    private readonly RepositoryWorkspaceViewModel _viewModel;
    private readonly DeploymentWorkspaceViewModel? _deployment;
    private readonly ILastRepositoryStore? _lastRepositoryStore;
    private int _openAttemptInProgress;

    public RepositoryOpenCoordinator(
        IRepositoryFolderPicker folderPicker,
        RepositoryWorkspaceViewModel viewModel,
        DeploymentWorkspaceViewModel? deployment = null,
        ILastRepositoryStore? lastRepositoryStore = null)
    {
        _folderPicker = folderPicker ?? throw new ArgumentNullException(nameof(folderPicker));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _deployment = deployment;
        _lastRepositoryStore = lastRepositoryStore;
    }

    public async Task OpenRepositoryAsync(CancellationToken cancellationToken = default, bool showDeploymentOverview = false)
    {
        if (_viewModel.IsBusy || Interlocked.CompareExchange(ref _openAttemptInProgress, 1, 0) != 0)
        {
            return;
        }

        try
        {
            // Reject repository switching before opening the native picker. An active deployment owns the
            // current repository/profile/queue snapshot, so presenting a picker would imply a switch can
            // proceed when it cannot safely do so.
            if (_deployment?.IsExecuting == true)
            {
                _viewModel.ReportError(new InvalidOperationException(
                    "Wait for the active deployment to finish before switching repositories."));
                return;
            }

            string? path;
            try
            {
                path = await _folderPicker.PickFolderAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _viewModel.ReportError(exception);
                return;
            }

            // Cancelling the native picker is not a repository operation. Preserve the complete current
            // workspace state, including any diagnostic the user may still be reading.
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await OpenPathAsync(path, cancellationToken, showDeploymentOverview, remember: true);
        }
        finally
        {
            Interlocked.Exchange(ref _openAttemptInProgress, 0);
        }
    }

    /// <summary>Open an explicitly selected saved local project; the same switch guards apply as the picker.</summary>
    public async Task OpenSavedRepositoryAsync(string path,CancellationToken cancellationToken=default)
    {
        if(_viewModel.IsBusy||Interlocked.CompareExchange(ref _openAttemptInProgress,1,0)!=0)return;
        try{
            if(_deployment?.IsExecuting==true){_viewModel.ReportError(new InvalidOperationException("Wait for the active deployment."));return;}
            if(!Directory.Exists(path)){_viewModel.ReportError(new InvalidOperationException("The saved project folder is unavailable."));return;}
            await OpenPathAsync(path,cancellationToken,showDeploymentOverview:true,remember:true);
        }finally{Interlocked.Exchange(ref _openAttemptInProgress,0);}
    }
    public long OpenedVersion {get;private set;}

    /// <summary>Restore a previously accepted local repository, without a folder picker or network operation.</summary>
    public async Task RestoreLastRepositoryAsync(CancellationToken cancellationToken = default)
    {
        if (_lastRepositoryStore is null || _viewModel.IsBusy || _viewModel.RepositoryPath is not null ||
            Interlocked.CompareExchange(ref _openAttemptInProgress, 1, 0) != 0)
            return;

        try
        {
            if (_deployment?.IsExecuting == true) return;
            var path = await _lastRepositoryStore.LoadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!Directory.Exists(path))
            {
                _viewModel.ReportError(new InvalidOperationException("The last repository folder is unavailable. Use Open repository to choose another folder."));
                return;
            }

            // Opening performs only local Git inspection; overview intentionally hides local changes
            // from the deployment review until the operator explicitly chooses a review mode.
            await OpenPathAsync(path, cancellationToken, showDeploymentOverview: true, remember: false);
            if (_viewModel.ErrorMessage is not null)
                _viewModel.ReportError(new InvalidOperationException($"Could not reopen the last repository. Use Open repository to choose a folder. {_viewModel.ErrorMessage}"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _viewModel.ReportError(new InvalidOperationException("Could not read the last repository preference. Use Open repository to choose a folder.", exception));
        }
        finally { Interlocked.Exchange(ref _openAttemptInProgress, 0); }
    }

    private async Task OpenPathAsync(string path, CancellationToken cancellationToken, bool showDeploymentOverview, bool remember)
    {
        _viewModel.ClearError();
        var previousRepository = _viewModel.RepositoryPath;
        await _viewModel.OpenRepositoryAsync(path, cancellationToken);
        var openedRepository = _viewModel.RepositoryPath;
        if (_viewModel.ErrorMessage is not null || string.IsNullOrWhiteSpace(openedRepository))
            return;

        OpenedVersion++;
        if (showDeploymentOverview) _viewModel.ShowDeploymentOverview();

        if (_deployment is not null && !AreSameRepository(previousRepository, openedRepository))
            _deployment.ResetForRepositoryChange();

        if (remember && _lastRepositoryStore is not null)
        {
            try { await _lastRepositoryStore.SaveAsync(openedRepository, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                _viewModel.ReportError(new InvalidOperationException("Repository opened, but the next-launch preference could not be saved."));
            }
        }
    }

    private static bool AreSameRepository(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        try
        {
            var normalizedLeft = Path.TrimEndingDirectorySeparator(Path.GetFullPath(left));
            var normalizedRight = Path.TrimEndingDirectorySeparator(Path.GetFullPath(right));
            return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
