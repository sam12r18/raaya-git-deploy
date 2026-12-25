using RaayaGitDeploy.Core.Commands;
using RaayaGitDeploy.Presentation.Commands;

namespace RaayaGitDeploy.Presentation.Tests.Commands;

public sealed class CommandsViewModelTests
{
    [Fact]
    public async Task Load_DoesNotExecuteCommands_AndSelectDoesNotExecuteImplicitly()
    {
        var command = new SavedCommand("status", "Git status", "git status", null);
        var store = new FakeSavedCommandStore(command);
        var executor = new FakeCommandExecutionService();
        var sut = new CommandsViewModel(store, executor);

        await sut.LoadAsync(CancellationToken.None);
        sut.SelectedCommand = command;

        Assert.Single(sut.Commands);
        Assert.Empty(executor.Executions);
    }

    [Fact]
    public async Task SaveAndDelete_PersistAndRefreshSelection()
    {
        var store = new FakeSavedCommandStore();
        var sut = new CommandsViewModel(store, new FakeCommandExecutionService());
        var command = new SavedCommand("tests", "Run tests", "dotnet test", @"C:\work");

        await sut.SaveAsync(command, CancellationToken.None);

        Assert.Equal(command, Assert.Single(sut.Commands));
        Assert.Equal(command, sut.SelectedCommand);

        await sut.DeleteSelectedAsync(CancellationToken.None);

        Assert.Empty(sut.Commands);
        Assert.Null(sut.SelectedCommand);
    }

    [Fact]
    public async Task RunSelected_RequiresExplicitAction_AndUsesWorkingDirectoryOverride()
    {
        var release = Path.Combine(Path.GetTempPath(), "release");
        var repo = Path.Combine(Path.GetTempPath(), "repo");
        var command = new SavedCommand("deploy", "Deploy", "./deploy.ps1", release);
        var store = new FakeSavedCommandStore(command);
        var executor = new FakeCommandExecutionService();
        var sut = new CommandsViewModel(store, executor);
        sut.SetRepository(repo);
        await sut.LoadAsync(CancellationToken.None);
        sut.SelectedCommand = command;

        await sut.RunSelectedAsync(CancellationToken.None);

        var execution = Assert.Single(executor.Executions);
        Assert.Equal("./deploy.ps1", execution.CommandText);
        Assert.Equal(release, execution.WorkingDirectory);
    }

    [Fact]
    public async Task RunSelected_UsesRepositoryWhenNoOverride_AndRejectsMissingSelection()
    {
        var repo = Path.Combine(Path.GetTempPath(), "repo");
        var command = new SavedCommand("status", "Status", "git status", null);
        var executor = new FakeCommandExecutionService();
        var sut = new CommandsViewModel(new FakeSavedCommandStore(command), executor);
        sut.SetRepository(repo);
        await sut.LoadAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.RunSelectedAsync(CancellationToken.None));

        sut.SelectedCommand = command;
        await sut.RunSelectedAsync(CancellationToken.None);

        Assert.Equal(repo, Assert.Single(executor.Executions).WorkingDirectory);
    }

    [Fact]
    public async Task RelativeOverridesAreResolvedOnlyAgainstSelectedProject()
    {
        var root = Path.Combine(Path.GetTempPath(), "project-root");
        var other = Path.Combine(Path.GetTempPath(), "other-project");
        var relative = new SavedCommand("local", "Local", "Get-Location", ".");
        Assert.Equal(root, relative.ResolveWorkingDirectory(root));
        Assert.Equal(other, relative.ResolveWorkingDirectory(other));
        Assert.Equal(Path.Combine(root, "sub"), (relative with { WorkingDirectoryOverride = "sub" }).ResolveWorkingDirectory(root));
        Assert.Null((relative with { WorkingDirectoryOverride = "../other-project" }).ResolveWorkingDirectory(root));
        Assert.Null(relative.ResolveWorkingDirectory(null));
        Assert.Equal(other, (relative with { WorkingDirectoryOverride = other }).ResolveWorkingDirectory(root));
        if (OperatingSystem.IsWindows())
            Assert.Null((relative with { WorkingDirectoryOverride = "C:sub" }).ResolveWorkingDirectory(root));

        var executor = new FakeCommandExecutionService();
        var sut = new CommandsViewModel(new FakeSavedCommandStore(relative), executor);
        sut.SetRepository(root);
        await sut.LoadAsync(CancellationToken.None);
        sut.SelectedCommand = relative;
        await sut.RunSelectedAsync(CancellationToken.None);
        Assert.Equal(root, Assert.Single(executor.Executions).WorkingDirectory);
    }

    [Fact]
    public async Task ProjectCommandsAreIsolatedAndLegacyGlobalCommandsRemainAvailable()
    {
        var a = Path.Combine(Path.GetTempPath(), "project-a");
        var b = Path.Combine(Path.GetTempPath(), "project-b");
        var global = new SavedCommand("global", "Global", "git status", null);
        var first = new SavedCommand("a", "Project A", "dotnet test", null, a);
        var second = new SavedCommand("b", "Project B", "npm test", null, b);
        var store = new FakeSavedCommandStore(global, first, second);
        var executor = new FakeCommandExecutionService();
        var sut = new CommandsViewModel(store, executor);
        var ct=TestContext.Current.CancellationToken;

        await sut.LoadAsync(ct);
        Assert.Equal(global, Assert.Single(sut.Commands));
        sut.SetRepository(a);
        await sut.LoadAsync(ct);
        Assert.Equal(new[]{first,global},sut.Commands);
        sut.SetRepository(b);
        Assert.Empty(sut.Commands);
        await sut.LoadAsync(ct);
        Assert.Equal(new[]{second,global},sut.Commands);
        sut.SelectedCommand=first;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>sut.RunSelectedAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>sut.DeleteSelectedAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>sut.SaveAsync(first with {ProjectRepositoryPath=null},ct));
        Assert.Empty(executor.Executions);
        var added=new SavedCommand("new-b","New","git status",null,b);
        await sut.SaveAsync(added,ct);
        Assert.Contains(added,sut.Commands);
        sut.SetRepository(a);
        await sut.LoadAsync(ct);
        Assert.DoesNotContain(added,sut.Commands);
        Assert.Contains(global,sut.Commands);
        Assert.Contains(first,sut.Commands);
    }

    [Fact]
    public async Task TerminalReaderRefreshesScopedCommandsWithoutResettingEditorSelection()
    {
        var a=Path.Combine(Path.GetTempPath(),"project-a");
        var b=Path.Combine(Path.GetTempPath(),"project-b");
        var global=new SavedCommand("global","Global","git status",null);
        var first=new SavedCommand("a","A","dotnet test",null,a);
        var second=new SavedCommand("b","B","npm test",null,b);
        var store=new FakeSavedCommandStore(global,first,second);
        var executor=new FakeCommandExecutionService();
        var sut=new CommandsViewModel(store,executor);
        var ct=TestContext.Current.CancellationToken;
        sut.SetRepository(a);
        await sut.LoadAsync(ct);
        sut.SelectedCommand=first;
        Assert.Equal(new[]{second,global},await sut.ReadAvailableAsync(b,ct));
        Assert.Equal(first,sut.SelectedCommand);
        Assert.Equal(new[]{first,global},sut.Commands);
        await store.UpsertAsync(second with {Name="Changed",CommandText="npm run build"},ct);
        Assert.Equal("npm run build",(await sut.ReadAvailableAsync(b,ct))[0].CommandText);
        await store.DeleteAsync(second.Id,ct);
        Assert.Equal(global,Assert.Single(await sut.ReadAvailableAsync(b,ct)));
        Assert.Empty(executor.Executions);
        Assert.Equal(first,sut.SelectedCommand);
    }

    [Fact]
    public async Task LateCommandLoadCannotRestorePreviousProjectCommands()
    {
        var a = Path.Combine(Path.GetTempPath(), "project-a");
        var b = Path.Combine(Path.GetTempPath(), "project-b");
        var command=new SavedCommand("a","A","git status",null,a);
        var store=new DelayedCommandStore();
        var sut=new CommandsViewModel(store,new FakeCommandExecutionService());
        sut.SetRepository(a);
        var pending=sut.LoadAsync(CancellationToken.None);
        sut.SetRepository(b);
        store.Pending.SetResult(new[]{command});
        await pending;
        Assert.Empty(sut.Commands);
    }

    private sealed class DelayedCommandStore : ISavedCommandStore
    {
        public TaskCompletionSource<IReadOnlyList<SavedCommand>> Pending {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string StoragePath=>"memory://delayed";
        public Task<IReadOnlyList<SavedCommand>> LoadAsync(CancellationToken ct)=>Pending.Task;
        public Task UpsertAsync(SavedCommand command,CancellationToken ct)=>throw new NotSupportedException();
        public Task DeleteAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
    }

    private sealed class FakeSavedCommandStore(params SavedCommand[] commands) : ISavedCommandStore
    {
        private readonly List<SavedCommand> _commands = [.. commands];
        public string StoragePath => "memory://commands";

        public Task<IReadOnlyList<SavedCommand>> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SavedCommand>>([.. _commands]);

        public Task UpsertAsync(SavedCommand command, CancellationToken cancellationToken)
        {
            _commands.RemoveAll(existing => existing.Id == command.Id);
            _commands.Add(command);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken cancellationToken)
        {
            _commands.RemoveAll(command => command.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCommandExecutionService : ICommandExecutionService
    {
        public List<(string CommandText, string WorkingDirectory)> Executions { get; } = [];

        public Task ExecuteAsync(string commandText, string workingDirectory, CancellationToken cancellationToken)
        {
            Executions.Add((commandText, workingDirectory));
            return Task.CompletedTask;
        }
    }
}
