from pathlib import Path
root=Path(__file__).resolve().parents[1]
service=root/'src/RaayaGitDeploy.Infrastructure/GitCli/GitMergeService.cs'
assert service.exists(), 'explicit merge service missing'
s=service.read_text()
assert '"--include-untracked"' in s and '"--index"' in s
assert '"--no-autostash"' in s and '"--no-overwrite-ignore"' in s
assert '"ls-files","--unmerged","-z"' in s
assert '"stash","pop"' not in s and '"stash","drop"' not in s
ui=(root/'src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.MergeConflicts.cs').read_text()
assert 'PullWithMerge_Click' in ui and 'ReviewMergeConflicts_Click' in ui
assert 'Guid.NewGuid()' in s and 'backup+"^1"' in s
assert 'ViewModel.ShowDeploymentOverview()' in ui
assert 'ReadSidesAsync(root,selected' in ui and 'ShowMergeConflictListAsync' in ui
import xml.etree.ElementTree as ET
page=ET.parse(root/'src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml').getroot()
xname='{http://schemas.microsoft.com/winfx/2006/xaml}Name'
def named(name):return next(x for x in page.iter() if x.get(xname)==name)
assert named('ChangesConflictsView').get('Visibility')=='Collapsed'
assert named('ChangesConflictComparisonView').get('Visibility')=='Collapsed'
assert named('ReviewSelectedConflictButton').get('Click')=='ReviewSelectedConflict_Click'
assert named('MergeOursContent').get('IsTextSelectionEnabled')=='True'
assert named('MergeTheirsContent').get('IsTextSelectionEnabled')=='True'
assert any(e.get('Text')=='Stage 2 · Ours' for e in named('ChangesConflictComparisonView').iter())
assert any(e.get('Text')=='Stage 3 · Theirs' for e in named('ChangesConflictComparisonView').iter())
assert any(e.get('Click')=='PullWithMerge_Click' for e in named('ChangesGitToolbar').iter())
assert any(e.get('Click')=='ReviewMergeConflicts_Click' for e in named('ChangesGitToolbar').iter())
print('PASS: explicit, retained-backup merge and conflict inspection structure')
