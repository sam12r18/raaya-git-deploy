"""Structural guard; actual blob behavior is additionally covered by GitRepositoryServiceTests."""
from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
views=root/"src/RaayaGitDeploy.App/Views"
xname="{http://schemas.microsoft.com/winfx/2006/xaml}Name"
page=ET.parse(views/"RepositoryWorkspacePage.xaml").getroot()
detail=next(e for e in page.iter() if e.get(xname)=="CommitDetailPane")
button=next((e for e in detail.iter() if e.get("Click")=="HistoryViewFile_Click"),None)
assert button is not None, "Changed paths must expose a full-file inspector"
assert button.get("IsEnabled")=="False", "Full file requires a single valid selected path"
view=(views/"RepositoryWorkspacePage.HistorySelection.cs").read_text()
assert "ContentDialogMaxWidth" in view, "WinUI's default dialog template width must be overridden"
assert "Wrap long lines" in view and "TextWrapping.Wrap" in view and "IsTextSelectionEnabled = true" in view
assert "GetSelectedCommitFilePreviewAsync" in view and "Previous version" in view
assert "HistorySelectionMatches" in view and "ResolveHistoryChanges" in view
service=(root/"src/RaayaGitDeploy.Infrastructure/GitCli/GitRepositoryService.cs").read_text()
preview=service.split("public async Task<GitCommitFilePreview> GetCommitFilePreviewAsync(",1)[1].split("public async Task<string>",1)[0]
assert 'GetCommitBlobEntriesAsync' in preview and '["--no-replace-objects", "cat-file", "blob", entry.ObjectSha]' in preview
assert "entry.Size > maxBytes" in preview and 'GitChangeKind.Deleted' in preview
assert "File.ReadAll" not in preview and "UseShellExecute" not in preview
print("PASS: adaptive selectable inspection, exact origin, bounded committed blob and single-file entry point")
