using RaayaGitDeploy.Core.Commands;

namespace RaayaGitDeploy.Presentation.Commands;

public sealed class CommandsViewModel
{
    private readonly ISavedCommandStore _store;
    private readonly ICommandExecutionService _executor;
    private string? _repositoryPath;
    private long _projectVersion;
    public string? RepositoryPath => _repositoryPath;

    public CommandsViewModel(ISavedCommandStore store, ICommandExecutionService executor)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    }

    public IReadOnlyList<SavedCommand> Commands { get; private set; } = [];
    public SavedCommand? SelectedCommand { get; set; }
    public bool IsRunning { get; private set; }
    public string? ExecutionStatus { get; private set; }

    public void SetRepository(string? repositoryPath)
    {
        var next = string.IsNullOrWhiteSpace(repositoryPath) ? null : repositoryPath;
        if ((_repositoryPath is null && next is null) || SavedCommand.SameProject(_repositoryPath,next)) return;
        _repositoryPath = next;
        _projectVersion++;
        Commands = [];
        SelectedCommand = null;
        ExecutionStatus = null;
    }

    private static IReadOnlyList<SavedCommand> Filter(IReadOnlyList<SavedCommand> commands, string? repositoryPath) =>
        commands.Where(command => command.IsAvailableForProject(repositoryPath))
            .OrderBy(command => command.ProjectRepositoryPath is null ? 1 : 0)
            .ThenBy(command => command.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    // The terminal picker only reads the library; it must not clear the editor's draft or selection.
    public async Task<IReadOnlyList<SavedCommand>> ReadAvailableAsync(string? repositoryPath,CancellationToken cancellationToken) =>
        Filter(await _store.LoadAsync(cancellationToken),repositoryPath);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var version = _projectVersion;
        var loaded = await _store.LoadAsync(cancellationToken);
        if(version != _projectVersion)return;
        Commands = Filter(loaded,_repositoryPath);
        SelectedCommand = null;
        ExecutionStatus = null;
    }

    public async Task SaveAsync(SavedCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var version = _projectVersion;
        if(!command.IsAvailableForProject(_repositoryPath))
            throw new InvalidOperationException("The selected command belongs to another project.");
        var loaded = await _store.LoadAsync(cancellationToken);
        if(version != _projectVersion)throw new InvalidOperationException("Project changed. Review the command again.");
        var existing = loaded.FirstOrDefault(item=>item.Id==command.Id);
        if(existing is not null && !existing.IsAvailableForProject(_repositoryPath))
            throw new InvalidOperationException("Cannot overwrite another project's command.");
        await _store.UpsertAsync(command, cancellationToken);
        loaded = await _store.LoadAsync(cancellationToken);
        if(version != _projectVersion)return;
        Commands = Filter(loaded,_repositoryPath);
        SelectedCommand = Commands.FirstOrDefault(item => item.Id == command.Id);
        ExecutionStatus = $"Saved '{command.Name}'.";
    }

    public async Task DeleteSelectedAsync(CancellationToken cancellationToken)
    {
        var selected = SelectedCommand ?? throw new InvalidOperationException("Select a saved command before deleting it.");
        if(!selected.IsAvailableForProject(_repositoryPath)||!Commands.Contains(selected))
            throw new InvalidOperationException("Select a command available for this project.");
        var version = _projectVersion;
        var loaded = await _store.LoadAsync(cancellationToken);
        if(version != _projectVersion || !loaded.Contains(selected))
            throw new InvalidOperationException("Project or saved command changed; refresh and review.");
        await _store.DeleteAsync(selected.Id, cancellationToken);
        loaded = await _store.LoadAsync(cancellationToken);
        if(version != _projectVersion)return;
        Commands = Filter(loaded,_repositoryPath);
        SelectedCommand = null;
        ExecutionStatus = $"Deleted '{selected.Name}'.";
    }

    public async Task RunSelectedAsync(CancellationToken cancellationToken)
    {
        if (IsRunning)
            throw new InvalidOperationException("Wait for the current saved command to finish before starting another one.");

        var selected = SelectedCommand ?? throw new InvalidOperationException("Select a saved command before running it.");
        if(!selected.IsAvailableForProject(_repositoryPath)||!Commands.Contains(selected))
            throw new InvalidOperationException("Select a command available for this project.");
        var workingDirectory = string.IsNullOrWhiteSpace(selected.WorkingDirectoryOverride)
            ? _repositoryPath
            : selected.WorkingDirectoryOverride;

        if (string.IsNullOrWhiteSpace(workingDirectory))
            throw new InvalidOperationException("Open a repository or configure a working-directory override before running this command.");

        IsRunning = true;
        ExecutionStatus = $"Running '{selected.Name}'...";
        try
        {
            await _executor.ExecuteAsync(selected.CommandText, workingDirectory, cancellationToken);
            ExecutionStatus = $"Finished '{selected.Name}'. Review Terminal output for details.";
        }
        catch (OperationCanceledException)
        {
            ExecutionStatus = $"Cancelled '{selected.Name}'.";
            throw;
        }
        catch
        {
            ExecutionStatus = $"Failed '{selected.Name}'. Review Terminal output and the error details.";
            throw;
        }
        finally
        {
            IsRunning = false;
        }
    }
}
