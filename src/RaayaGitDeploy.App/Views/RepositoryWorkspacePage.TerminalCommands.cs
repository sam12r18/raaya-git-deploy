using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Commands;
using RaayaGitDeploy.Presentation.Terminal;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private bool _shortcutListBinding;
    private bool _shortcutMenuArmed;
    private bool _shortcutExecuting;
    private bool _shortcutListLoading;
    private bool _shortcutReloadPending;
    private int _shortcutMenuGeneration;
    private TerminalTab? _shortcutArmedTab;

    private string? TerminalShortcutBlockReason(TerminalTab? tab)
    {
        if (_terminalClosing || _terminalOperationBusy || _projectInitializing || _projectSettingsOpen || _shortcutExecuting)
            return "Terminal is busy.";
        if (_testOutputVisible || _testRunCancellation is not null)
            return "Switch to Shell after the current test.";
        if (tab is null || !_terminalRendererIsReady || !CanSendTerminalInput(tab) || TerminalTabs.Selected != tab)
            return "Open a live PowerShell tab.";
        if (!tab.IsForProject(ViewModel.RepositoryPath))
            return "Select or open a PowerShell tab for the current project.";
        if (tab.Terminal.ReadyShortcutDirectory is null)
            return "Waiting for a fresh empty PowerShell prompt. Finish input, then press Enter or Ctrl+C.";
        return null;
    }

    private static string ExpectedCommandDirectory(SavedCommand command, TerminalTab tab) =>
        string.IsNullOrWhiteSpace(command.WorkingDirectoryOverride) ? tab.RepositoryPath : command.WorkingDirectoryOverride!;

    private static bool CommandMatchesTerminal(SavedCommand command, TerminalTab tab) =>
        TerminalViewModel.IsSafeShortcutLine(command.CommandText) &&
        tab.Terminal.CanRunSavedCommandIn(ExpectedCommandDirectory(command, tab));

    private void TerminalNewCommand_Click(object sender, RoutedEventArgs e)
    {
        if (_projectSettingsOpen || _projectInitializing || _terminalClosing) return;
        CommandNew_Click(sender, e);
        NavigateToSection(WorkspaceSection.Commands);
        CommandName.Focus(FocusState.Programmatic);
    }

    private void TerminalBackFromCommands_Click(object sender, RoutedEventArgs e) =>
        NavigateToSection(WorkspaceSection.Terminal);

    private async Task LoadTerminalShortcutListAsync()
    {
        if (_shortcutListLoading){_shortcutReloadPending=true;return;}
        _shortcutListLoading = true;
        _shortcutListBinding = true;
        _shortcutMenuArmed = false;
        try
        {
            _commands.SetRepository(ViewModel.RepositoryPath);
            await _commands.LoadAsync(CancellationToken.None);
            TerminalSavedCommandsPicker.ItemsSource = _commands.Commands.ToArray();
            TerminalSavedCommandsPicker.SelectedIndex = -1;
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _shortcutListBinding = _shortcutListLoading = false;
            RefreshTerminalShortcutAvailability(TerminalTabs.Selected);
        }
        if(_shortcutReloadPending){_shortcutReloadPending=false;await LoadTerminalShortcutListAsync();}
    }

    private void InvalidateTerminalShortcutList()
    {
        var previousBinding=_shortcutListBinding;
        _shortcutListBinding=true;
        _shortcutMenuGeneration++;
        _shortcutArmedTab=null;
        _shortcutMenuArmed=false;
        try{TerminalSavedCommandsPicker.ItemsSource=Array.Empty<SavedCommand>();TerminalSavedCommandsPicker.SelectedIndex=-1;}
        finally{_shortcutListBinding=previousBinding;}
        if(_shortcutListLoading)_shortcutReloadPending=true;
        RefreshTerminalShortcutAvailability(TerminalTabs.Selected);
    }

    private void RefreshTerminalShortcutAvailability(TerminalTab? tab)
    {
        if (TerminalSavedCommandsPicker is null || TerminalCommandStatus is null) return;
        var reason = TerminalShortcutBlockReason(tab);
        var hasCommands = TerminalSavedCommandsPicker.Items.Count > 0;
        TerminalSavedCommandsPicker.IsEnabled = reason is null && hasCommands && !_shortcutListLoading;
        TerminalCommandStatus.Text = _shortcutListLoading ? "Loading saved commands…" :
            !hasCommands ? "No saved commands. Choose New command to add one." :
            reason ?? "Choosing a saved command runs it immediately in this shell.";
        ToolTipService.SetToolTip(TerminalSavedCommandsPicker, TerminalCommandStatus.Text);
    }

    private void TerminalCommandPickerOpened(object sender, object e)
    {
        _shortcutMenuGeneration++;
        _shortcutArmedTab = TerminalTabs.Selected;
        _shortcutMenuArmed = !_shortcutListBinding && !_shortcutExecuting && TerminalShortcutBlockReason(_shortcutArmedTab) is null;
    }

    private void TerminalCommandPickerClosed(object sender, object e)
    {
        // WinUI Committed selection is raised when a choice commits and the menu closes.
        // Clear arming next dispatcher turn as event ordering can vary.
        var generation = _shortcutMenuGeneration;
        DispatcherQueue.TryEnqueue(() => { if (generation == _shortcutMenuGeneration) _shortcutMenuArmed = false; });
    }

    private void ResetTerminalCommandPicker()
    {
        _shortcutListBinding = true;
        try { TerminalSavedCommandsPicker.SelectedIndex = -1; }
        finally { _shortcutListBinding = false; }
    }

    private async void TerminalCommandPickerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_shortcutListBinding || TerminalSavedCommandsPicker.SelectedItem is not SavedCommand selected) return;
        if (!_shortcutMenuArmed || _shortcutExecuting || _shortcutArmedTab != TerminalTabs.Selected)
        {
            // Programmatic binding or arrow keys on a closed control never execute a command.
            ResetTerminalCommandPicker();
            return;
        }
        _shortcutMenuArmed = false;
        _shortcutArmedTab = null;
        try { await RunTerminalShortcutAsync(selected); }
        finally { ResetTerminalCommandPicker(); }
    }

    private async Task RunCommandFromLibraryAsync()
    {
        if (_commands.SelectedCommand is not { } selected)
        {
            ShowError("Select and save a command before running it.");
            return;
        }
        if ((CommandGlobal.IsChecked == true) != (selected.ProjectRepositoryPath is null) ||
            !string.Equals(CommandName.Text.Trim(), selected.Name, StringComparison.Ordinal) ||
            !string.Equals(CommandText.Text.Trim(), selected.CommandText, StringComparison.Ordinal) ||
            !string.Equals(CommandWorkingDirectory.Text.Trim(), selected.WorkingDirectoryOverride ?? string.Empty, StringComparison.Ordinal))
        {
            ShowError("Save your command changes before running.");
            return;
        }
        if (TerminalShortcutBlockReason(TerminalTabs.Selected) is { } reason)
        {
            ShowError(reason);
            return;
        }
        NavigateToSection(WorkspaceSection.Terminal);
        await RunTerminalShortcutAsync(selected);
    }

    private async Task RunTerminalShortcutAsync(SavedCommand selected)
    {
        var tab = TerminalTabs.Selected;
        var blockReason = TerminalShortcutBlockReason(tab);
        if (blockReason is not null || tab is null)
        {
            ShowError(blockReason ?? "No live PowerShell tab.");
            return;
        }
        if (!selected.IsAvailableForProject(ViewModel.RepositoryPath)||!_commands.Commands.Contains(selected))
        {
            ShowError("This saved command is not available for the current project.");
            return;
        }
        if (!CommandMatchesTerminal(selected, tab))
        {
            ShowError("Only single-line commands are supported; the current shell directory must match the command's required directory. Open the correct directory or edit the command.");
            return;
        }
        // Never queue a shortcut behind pending keyboard input or a session operation.
        if (!_terminalInputGate.Wait(0))
        {
            ShowError("The terminal is receiving input. Try again at a fresh prompt.");
            return;
        }
        try
        {
            if (TerminalShortcutBlockReason(tab) is not null || !selected.IsAvailableForProject(ViewModel.RepositoryPath)||!_commands.Commands.Contains(selected)||!CommandMatchesTerminal(selected, tab))
            {
                ShowError("The shell changed. Nothing was sent.");
                return;
            }
            _shortcutExecuting = true;
            if (!await tab.Terminal.TrySendSavedCommandAsync(selected.CommandText, ExpectedCommandDirectory(selected, tab), CancellationToken.None))
            {
                ShowError("The prompt or working directory changed. Nothing was sent.");
                return;
            }
            PostTerminal(new { type = "focus", generation = tab.Id });
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _shortcutExecuting = false;
            _terminalInputGate.Release();
            RefreshTerminalSurface();
        }
    }
}
