from pathlib import Path
root=Path(__file__).resolve().parents[1]
views=root/'src/RaayaGitDeploy.App/Views'
change=(views/'RepositoryWorkspacePage.DirectUpload.cs').read_text()
files=(views/'RepositoryWorkspacePage.ProjectFiles.cs').read_text()
assert 'AddFileCopyItems(flyout, row.Name, row.Path' in change
assert 'AddFileCopyItems(menu, row.Name, row.RelativePath' in files
assert 'Copy file name' in change and 'Copy file path' in change
assert 'data.SetText(value)' in change and 'Clipboard.SetContent(data)' in change
assert 'File.Read' not in change[change.index('private void AddFileCopyItems'):change.index('private async void DirectReviewUpload_Click')]
assert 'ReferenceEquals(list.ItemsSource, menuRows)' in change
assert 'ReferenceEquals(browser, _projectBrowser)' in files
print('PASS: changed/history and project file context copies exact clicked path/name only')
