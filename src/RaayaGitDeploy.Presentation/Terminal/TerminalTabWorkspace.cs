namespace RaayaGitDeploy.Presentation.Terminal;

/// <summary>Independent shell lifetime and selection, with no reset or process mutation on selection.</summary>
public sealed class TerminalTabWorkspace(Func<TerminalViewModel> createTerminal) : IAsyncDisposable
{
    private readonly List<TerminalTab> _tabs = [];
    private int _nextId;
    public const int MaximumTabs = 12;
    public IReadOnlyList<TerminalTab> Tabs => _tabs;
    public TerminalTab? Selected { get; private set; }

    public TerminalTab Add(string repositoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        if (_tabs.Count >= MaximumTabs) throw new InvalidOperationException($"At most {MaximumTabs} terminal tabs can be open. Close one first.");
        var terminal = createTerminal();
        terminal.SetRepository(repositoryPath);
        var tab = new TerminalTab(++_nextId, repositoryPath, terminal);
        _tabs.Add(tab);
        Selected = tab;
        return tab;
    }

    public bool Select(int id)
    {
        var tab = _tabs.Find(item => item.Id == id);
        if (tab is null) return false;
        Selected = tab;
        return true;
    }

    public TerminalTab? Find(int id) => _tabs.Find(item => item.Id == id);

    public async Task CloseAsync(int id)
    {
        var index = _tabs.FindIndex(tab => tab.Id == id);
        if (index < 0) return;
        var tab = _tabs[index];
        // Dispose before removing, so a failed disposal can be retried.
        await tab.Terminal.DisposeAsync();
        _tabs.RemoveAt(index);
        if (Selected == tab) Selected = _tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)];
    }

    public async ValueTask DisposeAsync()
    {
        var failures = new List<Exception>();
        foreach (var tab in _tabs.ToArray())
        {
            try { await CloseAsync(tab.Id); }
            catch (Exception ex) { failures.Add(ex); }
        }
        if (failures.Count > 0) throw new AggregateException("One or more terminal sessions could not be disposed.", failures);
    }
}

public sealed record TerminalTab(int Id, string RepositoryPath, TerminalViewModel Terminal)
{
    public bool IsForProject(string? projectPath) => TerminalViewModel.IsSameDirectory(RepositoryPath, projectPath);
    public string Label => $"PowerShell {Id} · {Path.GetFileName(Path.TrimEndingDirectorySeparator(RepositoryPath))}";
}
