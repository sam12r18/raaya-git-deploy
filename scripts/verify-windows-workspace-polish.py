"""Structural checks for Windows workspace composition; does not replace native WinUI or xUnit builds."""
from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
views=root/'src/RaayaGitDeploy.App/Views'
page=ET.parse(views/'RepositoryWorkspacePage.xaml').getroot()
namekey='{http://schemas.microsoft.com/winfx/2006/xaml}Name'
def named(name):return next(e for e in page.iter() if e.get(namekey)==name)
commits=named('CommitsList')
subject=next(e for e in commits.iter() if e.get('Text')=='{Binding Subject}')
badge=next(e for e in commits.iter() if e.get('Tag')=='CommitPublicationBadge')
parents={c:e for e in commits.iter() for c in e}
assert parents[subject] is parents[badge], 'Publication badge must share the title row rather than adding a second row'
assert 'Grid.Row' not in badge.attrib, 'Badge must not occupy a second row'
pub=(views/'RepositoryWorkspacePage.Publication.cs').read_text()
assert 'badge.StyleState' in pub and 'stale?CommitPublicationState.Unknown' not in pub
model=(views/'CommitPublicationBadgePresentation.cs').read_text()
assert 'state == CommitPublicationState.Published' in model and ' · stale' in model
nav=named('WorkbenchNavigation')
tags={e.get('Tag') for e in nav.iter()}
assert 'ApplicationSettings' in tags and 'Changes' not in tags and 'DeployQueue' not in tags
for n in ('ChangesWorkspace','DeployQueueWorkspace','ApplicationSettingsWorkspace'):
 assert named(n) is not None
assert any(e.get('Click')=='OpenTransferQueue_Click' for e in named('HistoryQueueFlyout').iter())
assert any(e.get('Click')=='QuickLocalChanges_Click' for e in named('CommitsWorkspace').iter())
routes=(views/'RepositoryWorkspacePage.Recovery.cs').read_text()
assert 'section is WorkspaceSection.Changes or WorkspaceSection.DeployQueue' in routes
assert 'if (section == WorkspaceSection.DeployQueue) _ = LoadDeploymentAsync();' in routes
assert (views/'RepositoryWorkspacePage.ApplicationSettings.cs').is_file()
print('PASS: inline publication, historic color projection, contextual transfer/review and independent settings')
