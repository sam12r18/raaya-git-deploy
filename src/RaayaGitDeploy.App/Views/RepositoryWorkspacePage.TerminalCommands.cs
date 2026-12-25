using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Commands;
using RaayaGitDeploy.Presentation.Terminal;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private bool _terminalShortcutDialogOpen;

    private bool CanRunTerminalShortcut(TerminalTab tab) =>
        !_terminalClosing && !_terminalOperationBusy && !_testOutputVisible &&
        _testRunCancellation is null && !_projectInitializing && !_projectSettingsOpen &&
        _terminalRendererIsReady && TerminalTabs.Selected == tab && CanSendTerminalInput(tab) &&
        tab.IsForProject(ViewModel.RepositoryPath) && tab.Terminal.ReadyShortcutDirectory is not null;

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

    private async void TerminalRunCommand_Click(object sender, RoutedEventArgs e) =>
        await ConfirmTerminalCommandAsync(null);

    private async Task RunCommandFromLibraryAsync()
    {
        if (_commands.SelectedCommand is not { } selected)
        {
            ShowError("Select and save a command before running it.");
            return;
        }
        if (!string.Equals(CommandName.Text.Trim(), selected.Name, StringComparison.Ordinal) ||
            !string.Equals(CommandText.Text.Trim(), selected.CommandText, StringComparison.Ordinal) ||
            !string.Equals(CommandWorkingDirectory.Text.Trim(), selected.WorkingDirectoryOverride ?? string.Empty, StringComparison.Ordinal))
        {
            ShowError("Save your command changes before running.");
            return;
        }
        if (TerminalTabs.Selected is not { } tab || !CanRunTerminalShortcut(tab))
        {
            ShowError("Open Terminal, select the live PowerShell tab for this project, and return to a fresh prompt in the correct working directory.");
            return;
        }
        NavigateToSection(WorkspaceSection.Terminal);
        await ConfirmTerminalCommandAsync(selected);
    }

    private async Task ConfirmTerminalCommandAsync(SavedCommand? preselected)
    {
        if (_terminalShortcutDialogOpen) return;
        if (TerminalTabs.Selected is not { } tab || !CanRunTerminalShortcut(tab))
        {
            ShowError("Select a live PowerShell tab for this project. Finish the current command or clear partial input, press Enter, and wait for a fresh prompt in the required working directory.");
            return;
        }
        _terminalShortcutDialogOpen = true;
        try
        {
            if (preselected is null) await _commands.LoadAsync(CancellationToken.None);
            if (!CanRunTerminalShortcut(tab)) return;
            var available = _commands.Commands.ToArray();
            if (available.Length == 0)
            {
                ShowError("No saved commands. Use New command to create one.");
                return;
            }
            var selector = new ComboBox { Header = "Saved command", ItemsSource = available,
                DisplayMemberPath = "Name", HorizontalAlignment = HorizontalAlignment.Stretch };
            var commandPreview = new TextBox { Header = "Exact command", IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 75,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") };
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var panel = new StackPanel { Spacing = 10, MinWidth = 320 };
            panel.Children.Add(new TextBlock { Text = $"Session: {tab.Label}\nProject: {tab.RepositoryPath}\nCurrent shell directory: {tab.Terminal.ReadyShortcutDirectory}",
                TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(selector);
            panel.Children.Add(commandPreview);
            panel.Children.Add(detail);
            panel.Children.Add(new TextBlock { Text = "Verify the visible PowerShell prompt is empty and ready. Run sends the selected line and Enter immediately. Commands may change files or data.", TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Run a saved command",
                Content = panel, IsPrimaryButtonEnabled = false, PrimaryButtonText = "Run command",
                CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            void RefreshSelection()
            {
                var command = selector.SelectedItem as SavedCommand;
                commandPreview.Text = command?.CommandText ?? string.Empty;
                var compatible = command is not null && CommandMatchesTerminal(command, tab);
                detail.Text = command is null ? "Choose a command to review." :
                    compatible ? "Working directory: " + ExpectedCommandDirectory(command, tab) :
                    "Cannot run here: only safe single-line commands whose required directory matches the current shell directory are supported. Change to the command\u0027s directory in this terminal or edit the command.";
                dialog.IsPrimaryButtonEnabled = compatible;
            }
            selector.SelectionChanged += (_, _) => RefreshSelection();
            if (preselected is not null) selector.SelectedItem = available.FirstOrDefault(c => c.Id == preselected.Id);
            else if (available.Length == 1) selector.SelectedItem = available[0];
            RefreshSelection();
            if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
                selector.SelectedItem is not SavedCommand selected) return;
            if (!CommandMatchesTerminal(selected, tab))
            {
                ShowError("The shell prompt or working directory changed. Nothing was sent.");
                return;
            }
            // Do not wait behind other pending terminal writes. Recheck the exact selected session.
            if (!_terminalInputGate.Wait(0))
            {
                ShowError("The terminal is receiving input. Try again at a fresh prompt.");
                return;
            }
            try
            {
                if (!CanRunTerminalShortcut(tab) || !await tab.Terminal.TrySendSavedCommandAsync(selected.CommandText, ExpectedCommandDirectory(selected, tab), CancellationToken.None))
                {
                    ShowError("The terminal changed or no fresh prompt is available. Nothing was sent.");
                    return;
                }
            }
            finally { _terminalInputGate.Release(); }
            PostTerminal(new { type = "focus", generation = tab.Id });
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { _terminalShortcutDialogOpen = false; RefreshTerminalSurface(); }
    }
}
