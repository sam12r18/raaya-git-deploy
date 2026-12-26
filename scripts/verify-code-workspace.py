"""Structural safety/entry-point contract; native presentation and renderer tests complement it."""
from pathlib import Path
r=Path(__file__).resolve().parents[1]
v=r/'src/RaayaGitDeploy.App/Views'
w=(v/'CodeWorkspaceWindow.cs').read_text();launch=(v/'RepositoryWorkspacePage.CodeWorkspace.cs').read_text()
snapshot=(v/'CodeEditorWindow.cs').read_text();history=(v/'RepositoryWorkspacePage.HistorySelection.cs').read_text()
xaml=(v/'RepositoryWorkspacePage.xaml').read_text()
assert 'CodeWorkspace_Click' in xaml and 'CommitFilesList_KeyDown' in xaml
assert 'HistoryViewDiffButton' not in xaml and 'HistoryViewFileButton' not in xaml
assert 'new CodeWorkspaceWindow' in launch and 'ActualThemeChanged+=ThemeChanged' in launch and 'ApplyTheme(ActualTheme)' in launch
assert 'new CodeEditorWindow(file.Path,preview.Text,metadata)' in history
assert 'IsWebMessageEnabled=false' in snapshot and 'LoadTextAsync(_snapshot,true)' in snapshot and '.Save(' not in snapshot
assert 'GetHistoryContext()!=context' in launch and 'rev-parse","HEAD"' in launch and 'branch","--show-current"' in launch
assert 'ls-files","--stage","-z"' in launch and 'ValidateFile' in launch
assert 'args.Source!=_url' in w and 'message=="save:"+active' in w and 'message=="changed"' in w and 'AreHostObjectsAllowed=false' in w
assert 'CoreWebView2WebResourceRequestSourceKinds.Document' in w and 'CreateWebResourceResponse' in w
assert w.index('await _verify(doc.Path)')<w.index('doc.File.Save(text)')<w.index('markDocumentSaved')
assert 'ConfirmDirtyAsync' in w and 'Save all' in w and 'Keep editing' in w and 'Discard and close' in w
assert 'await _verify(path)' in w and '_session.Open(path)' in w
assert 'await CheckAsync("setBusy(true)")' in w and 'await ScriptAsync("setBusy(true)")' not in w
assert 'RequestCloseAsync' in w and 'TryCloseCodeWorkspaceAsync' in launch
main=(r/'src/RaayaGitDeploy.App/MainWindow.xaml.cs').read_text()
assert main.index('await page.TryCloseCodeWorkspaceAsync()')<main.index('await page.DisposeTerminalWorkspaceAsync()')
assert 'workspaceState()' in w and 'readDocument(' in w and 'closeDocument(' in w
for source in (r/'tools/monaco-editor/editor.mjs',r/'src/RaayaGitDeploy.App/Assets/CodeEditor/editor.js'):
    s=source.read_text()
    assert 'documents.size>=12' in s and 'workspaceState' in s and 'readDocument' in s and 'markDocumentSaved' in s
    assert 'postMessage("save")' in s and 'postMessage("changed")' in s
assert 'monaco.editor.createModel' in (r/'tools/monaco-editor/editor.mjs').read_text()
assert 'ace.createEditSession' in (r/'src/RaayaGitDeploy.App/Assets/CodeEditor/editor.js').read_text()
print('PASS: dedicated project workspace, bounded opaque tab ids, manual guarded saves, immutable history, theme and context menu')
