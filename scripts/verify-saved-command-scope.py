from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
src=root/'src'
core=(src/'RaayaGitDeploy.Core/Commands/SavedCommand.cs').read_text()
assert 'string? ProjectRepositoryPath = null' in core
assert 'ProjectRepositoryPath is null' in core
vm=(src/'RaayaGitDeploy.Presentation/Commands/CommandsViewModel.cs').read_text()
assert 'IsAvailableForProject' in vm and '_projectVersion' in vm
views=src/'RaayaGitDeploy.App/Views'
page=ET.parse(views/'RepositoryWorkspacePage.xaml').getroot()
xname='{http://schemas.microsoft.com/winfx/2006/xaml}Name'
def named(name):return next(e for e in page.iter() if e.get(xname)==name)
assert named('CommandGlobal').get('IsChecked')=='False'
assert any(e.get('Text')=='{Binding ScopeLabel}' for e in named('CommandsList').iter())
ui=(views/'RepositoryWorkspacePage.xaml.cs').read_text()
assert 'CommandGlobal.IsChecked = false' in ui
assert 'ResetCommandProjectSurface()' in ui
terminal=(views/'RepositoryWorkspacePage.TerminalCommands.cs').read_text()
assert 'selected.IsAvailableForProject(ViewModel.RepositoryPath)' in terminal
assert 'InvalidateTerminalShortcutList' in terminal
assert 'ReadAvailableAsync' in vm and 'ReadAvailableAsync(project' in terminal
assert 'else if(ViewModel.SelectedSection==WorkspaceSection.Terminal) _=LoadTerminalShortcutListAsync();' in terminal
assert 'InvalidateTerminalShortcutList();' in ui[ui.index('private async void CommandSave_Click'):ui.index('private void ClearCommandEditor')]
assert 'InvalidateTerminalShortcutList();' in ui[ui.index('private async void CommandDelete_Click'):ui.index('private async void CommandRun_Click')]
assert any(e.get('HorizontalContentAlignment')=='Right' for e in named('TerminalWorkspace').iter())
renderer=(src/'RaayaGitDeploy.App/Assets/Terminal/terminal.js').read_text()
assert 'session.pendingRevision === session.renderedRevision' in renderer and 'reportPrompt(active)' in renderer
assert 'RefreshTerminalShortcutAvailability(tab)' in (views/'RepositoryWorkspacePage.TerminalInput.cs').read_text()
library=terminal[terminal.index('private async Task RunCommandFromLibraryAsync'):terminal.index('private async Task RunTerminalShortcutAsync')]
assert library.index('requirePrompt: false') < library.index('NavigateToSection(WorkspaceSection.Terminal)') < library.index('CheckVisibleTerminalPromptAsync(tab)') < library.index('RunTerminalShortcutAsync(selected, tab, checkedRevision, StillCurrent)')
assert 'ViewModel.PropertyChanged += ContextChanged' in library and 'selectionEpoch == _terminalSelectionEpoch' in library
assert 'CancellationToken.None, checkedRevision' in terminal and '_terminalInputGate.Wait(0)' in terminal
assert 'ResolveWorkingDirectory(tab.RepositoryPath)' in terminal and 'ResolveWorkingDirectory' in core
input=(views/'RepositoryWorkspacePage.TerminalInput.cs').read_text()
assert 'revision == check.Revision' in input and 'request == check.Request' in input and 'TimeSpan.FromSeconds(2)' in input
assert 'type = "prompt-check"' in input and 'InvalidateRenderedPrompt()' in input
assert 'message.type === \'prompt-check\'' in renderer
assert 'term.write(\'\',' in renderer
assert 'TryPrepareSavedCommand(command.CommandText, out _)' in terminal
assert 'GetCommandEditorSource(), selected.CommandText' in terminal
assert 'CommandText.Text.Trim()' not in ui and 'CommandText.Text.Trim()' not in terminal
assert '_commandEditorOriginal=c; _commandEditorDisplay=CommandText.Text;' in ui
assert 'PowerShell command or script' in named('CommandText').get('Header')
terminal_model=(src/'RaayaGitDeploy.Presentation/Terminal/TerminalViewModel.cs').read_text()
assert 'terminalLine + "\\r"' in terminal_model and 'FromBase64String' in terminal_model and 'ScriptBlock' in terminal_model
print('PASS: saved command scope, current prompt safety, exact script source and one-line transport')
