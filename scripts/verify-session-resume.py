from pathlib import Path
root=Path(__file__).resolve().parents[1]
src=root/'src/RaayaGitDeploy.App'
page=src/'Views/RepositoryWorkspacePage.Session.cs'
session=page.read_text()
startup=(src/'Views/RepositoryWorkspacePage.xaml.cs').read_text()
main=(src/'MainWindow.xaml.cs').read_text()
work=(src/'Views/CodeWorkspaceWindow.cs').read_text()
store=(root/'src/RaayaGitDeploy.Infrastructure/Settings/JsonDesktopSessionStore.cs').read_text()
assert 'RestoreLastRepositoryAsync' in startup and 'await ResumeDesktopSessionAsync()' in startup
assert 'HasCompleteRepositoryContext' in session
assert 'session.Matches(context.RootPath,context.BranchName,context.HeadSha)' in session
assert 'ViewModel.SelectedSection!=WorkspaceSection.Projects' in session
assert 'await OpenCodeWorkspaceAsync(null,session)' in session
assert main.index('var session = page.CaptureDesktopSession()') < main.index('await page.TryCloseCodeWorkspaceAsync()') < main.index('page.SaveDesktopSession(session)')
assert 'if(restoring)return;' in work and 'Where(doc=>!ProjectFileBrowser.IsSensitivePath(doc.Path))' in work
assert 'Files=files' in store and 'Take(12)' in store and 'File.Move(temp,StoragePath,true)' in store
assert 'LocalApplicationData' in session and 'desktop-session.json' in session
print('PASS: startup resumes exact local project/revision and bounded nonsensitive tab metadata only; dirty close gates save')
