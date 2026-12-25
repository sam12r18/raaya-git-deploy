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
    private bool _shortcutLibraryChecking;
    private bool _shortcutListLoading;
    private bool _shortcutReloadPending;
    private int _shortcutMenuGeneration;
    private int _shortcutListGeneration;
    private string? _shortcutListError;
    private IReadOnlyList<SavedCommand> _terminalShortcutCommands = [];
    private static bool SameShortcutProject(string? left,string? right) =>
        (left is null && right is null) || SavedCommand.SameProject(left,right);
    private TerminalTab? _shortcutArmedTab;

    private string? TerminalShortcutBlockReason(TerminalTab? tab, bool requirePrompt = true)
    {
        if (_terminalClosing || _terminalOperationBusy || _projectInitializing || _projectSettingsOpen || _shortcutExecuting)
            return "Terminal is busy.";
        if (_testOutputVisible || _testRunCancellation is not null)
            return "Switch to Shell after the current test.";
        if (tab is null || (requirePrompt && !_terminalRendererIsReady) || !CanSendTerminalInput(tab) || TerminalTabs.Selected != tab)
            return "Open a live PowerShell tab.";
        if (!tab.IsForProject(ViewModel.RepositoryPath))
            return "Select or open a PowerShell tab for the current project.";
        if (requirePrompt && tab.Terminal.ReadyShortcutDirectory is null)
            return $"Waiting for a fresh empty PowerShell prompt. {tab.Terminal.ShortcutPromptDiagnostic} Finish input, then press Enter or Ctrl+C.";
        return null;
    }

    private static string? ExpectedCommandDirectory(SavedCommand command, TerminalTab tab) =>
        command.ResolveWorkingDirectory(tab.RepositoryPath);

    private static bool CommandMatchesTerminal(SavedCommand command, TerminalTab tab) =>
        TerminalViewModel.TryPrepareSavedCommand(command.CommandText, out _) &&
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

    private void TerminalRefreshCommands_Click(object sender,RoutedEventArgs e) => InvalidateTerminalShortcutList();

    private async Task LoadTerminalShortcutListAsync()
    {
        if (_shortcutListLoading){_shortcutReloadPending=true;return;}
        _shortcutListLoading = true;
        _shortcutListBinding = true;
        _shortcutMenuArmed = false;
        try
        {
            var project=ViewModel.RepositoryPath;
            var generation=_shortcutListGeneration;
            _shortcutListError=null;
            var commands=await _commands.ReadAvailableAsync(project,CancellationToken.None);
            if(generation==_shortcutListGeneration && SameShortcutProject(project,ViewModel.RepositoryPath))
            {
                _terminalShortcutCommands=commands;
                TerminalSavedCommandsPicker.ItemsSource=commands;
                TerminalSavedCommandsPicker.SelectedIndex=-1;
            }
        }
        catch (Exception ex)
        {
            _terminalShortcutCommands=[];
            TerminalSavedCommandsPicker.ItemsSource=_terminalShortcutCommands;
            _shortcutListError="Could not load saved commands. Use Refresh commands to retry.";
            ShowError(ex.Message);
        }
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
        _shortcutListGeneration++;
        _shortcutListError=null;
        _terminalShortcutCommands=[];
        _shortcutArmedTab=null;
        _shortcutMenuArmed=false;
        try{TerminalSavedCommandsPicker.ItemsSource=_terminalShortcutCommands;TerminalSavedCommandsPicker.SelectedIndex=-1;}
        finally{_shortcutListBinding=previousBinding;}
        if(_shortcutListLoading)_shortcutReloadPending=true;
        else if(ViewModel.SelectedSection==WorkspaceSection.Terminal) _=LoadTerminalShortcutListAsync();
        RefreshTerminalShortcutAvailability(TerminalTabs.Selected);
    }

    private void RefreshTerminalShortcutAvailability(TerminalTab? tab)
    {
        if (TerminalSavedCommandsPicker is null || TerminalCommandStatus is null) return;
        var reason = TerminalShortcutBlockReason(tab);
        var count = _terminalShortcutCommands.Count;
        TerminalSavedCommandsPicker.IsEnabled = reason is null && count > 0 && !_shortcutListLoading;
        var status = _shortcutListLoading ? "Loading saved commands…" :
            _shortcutListError ?? (count == 0 ? "No commands for this project or global library. Choose New command." :
            $"{count} saved command(s) • " + (reason ?? "Choose to run in this shell."));
        if(TerminalCommandStatus.Text!=status)
        {
            TerminalCommandStatus.Text=status;
            ToolTipService.SetToolTip(TerminalSavedCommandsPicker,status);
        }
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
            !string.Equals(GetCommandEditorSource(), selected.CommandText, StringComparison.Ordinal) ||
            !string.Equals(CommandWorkingDirectory.Text.Trim(), selected.WorkingDirectoryOverride ?? string.Empty, StringComparison.Ordinal))
        {
            ShowError("Save your command changes before running.");
            return;
        }
        if (_shortcutLibraryChecking) return;
        var tab = TerminalTabs.Selected;
        var reason = TerminalShortcutBlockReason(tab, requirePrompt: false);
        if (reason is not null || tab is null)
        {
            ShowError(reason ?? "Open a live PowerShell tab.");
            return;
        }
        var project = ViewModel.RepositoryPath;
        _shortcutLibraryChecking = true;
        try
        {
            // The management page collapses the WebView: never reject an idle shell based
            // solely on its hidden renderer snapshot. Show/select the exact existing tab,
            // then perform one bounded, read-only prompt check (no queued shell input).
            NavigateToSection(WorkspaceSection.Terminal);
            if (!_terminalRendererIsReady)
            {
                // A failed/reloaded renderer cannot prove a prompt; reveal the shell
                // but never start or replace a process on behalf of this Run action.
                ShowError("The terminal renderer is unavailable. Recover the live shell before running this saved command.");
                return;
            }
            SelectTerminalTab(tab.Id);
            RefreshTerminalSurface();
            var selectionEpoch = _terminalSelectionEpoch;
            var contextChanged = false;
            void ContextChanged(object? _, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName is nameof(RepositoryWorkspaceViewModel.RepositoryPath) or nameof(RepositoryWorkspaceViewModel.SelectedSection))
                    contextChanged = true;
            }
            bool StillCurrent() => !contextChanged && selectionEpoch == _terminalSelectionEpoch &&
                ViewModel.SelectedSection == WorkspaceSection.Terminal && TerminalTabs.Selected == tab &&
                SameShortcutProject(project, ViewModel.RepositoryPath);
            ViewModel.PropertyChanged += ContextChanged;
            try
            {
                var checkedRevision = await CheckVisibleTerminalPromptAsync(tab);
                if (checkedRevision is null || !StillCurrent())
                {
                    ShowError("No fresh empty PowerShell prompt was verified. Finish any input or running command and try Run again.");
                    return;
                }
                await RunTerminalShortcutAsync(selected, tab, checkedRevision, StillCurrent);
            }
            finally { ViewModel.PropertyChanged -= ContextChanged; }
        }
        finally { _shortcutLibraryChecking = false; }
    }

    private async Task RunTerminalShortcutAsync(SavedCommand selected, TerminalTab? checkedTab = null, long? checkedRevision = null, Func<bool>? stillCurrent = null)
    {
        var tab = TerminalTabs.Selected;
        var blockReason = TerminalShortcutBlockReason(tab);
        if (blockReason is not null || tab is null || (checkedTab is not null && checkedTab != tab) || stillCurrent?.Invoke() == false)
        {
            ShowError(blockReason ?? "No live PowerShell tab.");
            return;
        }
        var project=ViewModel.RepositoryPath;
        IReadOnlyList<SavedCommand> latest;
        try { latest=await _commands.ReadAvailableAsync(project,CancellationToken.None); }
        catch(Exception ex){ShowError(ex.Message);return;}
        if (stillCurrent?.Invoke() == false || !SameShortcutProject(project,ViewModel.RepositoryPath) ||
            ViewModel.SelectedSection!=WorkspaceSection.Terminal || TerminalTabs.Selected!=tab ||
            !selected.IsAvailableForProject(ViewModel.RepositoryPath) || !latest.Contains(selected))
        {
            InvalidateTerminalShortcutList();
            ShowError("The saved command or project changed. Select the command again; nothing was sent.");
            return;
        }
        if (!TerminalViewModel.TryPrepareSavedCommand(selected.CommandText, out _))
        {
            ShowError(TerminalViewModel.InvalidSavedCommandMessage);
            return;
        }
        if (!CommandMatchesTerminal(selected, tab))
        {
            ShowError("The current shell directory must match the command's required directory. Open the correct directory or edit the command.");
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
            if (stillCurrent?.Invoke() == false || TerminalShortcutBlockReason(tab) is not null || ViewModel.SelectedSection!=WorkspaceSection.Terminal || !SameShortcutProject(project,ViewModel.RepositoryPath) ||
                !selected.IsAvailableForProject(ViewModel.RepositoryPath)||!latest.Contains(selected)||!CommandMatchesTerminal(selected, tab))
            {
                ShowError("The shell changed. Nothing was sent.");
                return;
            }
            _shortcutExecuting = true;
            if (!await tab.Terminal.TrySendSavedCommandAsync(selected.CommandText, ExpectedCommandDirectory(selected, tab), CancellationToken.None, checkedRevision))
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
