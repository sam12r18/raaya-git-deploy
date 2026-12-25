from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
views=root/'src/RaayaGitDeploy.App/Views'
page=ET.parse(views/'RepositoryWorkspacePage.xaml').getroot()
name='{http://schemas.microsoft.com/winfx/2006/xaml}Name'
projects=next(e for e in page.iter() if e.get(name)=='ProjectsWorkspace')
assert any(e.get('Click')=='ManageProjectGroups_Click' for e in projects.iter()), 'missing shared grouping action'
assert any(e.get('DataContextChanged')=='ProjectListIcon_DataContextChanged' for e in projects.iter()), 'missing local icon loader'
assert any(e.get('IsSourceGrouped')=='True' for e in projects.iter()), 'missing groups'
code=(views/'RepositoryWorkspacePage.Projects.cs').read_text()
assert 'AssignGroupAsync' in code and 'CheckBox' in code
assert 'GroupName' in code and 'Ungrouped' in code
icons=(views/'RepositoryWorkspacePage.ProjectIcon.cs').read_text()
assert '_projectIcons.Resolve(project.IconFile)' in icons and 'ReferenceEquals' in icons
catalog=(root/'src/RaayaGitDeploy.Infrastructure/GitCli/JsonDesktopProjectCatalog.cs').read_text()
assert 'string? GroupName=null' in catalog and 'AssignGroupAsync' in catalog and 'with{GroupName=' in catalog
print('PASS: grouped local project catalog and guarded project icons')
