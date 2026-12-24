"""Structural guard for compact project cards and local-file editor entry points."""
from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
views=root/"src/RaayaGitDeploy.App/Views"
ns={"x":"http://schemas.microsoft.com/winfx/2006/xaml","p":"http://schemas.microsoft.com/winfx/2006/xaml/presentation"}
xname="{"+ns["x"]+"}Name"
page=ET.parse(views/"RepositoryWorkspacePage.xaml").getroot()
def named(name):
    return next(e for e in page.iter() if e.get(xname)==name)
projects=named("ProjectsList")
assert projects.get("IsItemClickEnabled")=="False", "nested settings must not also invoke item click"
assert any(e.get("Click")=="ProjectCardOpen_Click" for e in projects.iter())
assert any(e.get("Click")=="ProjectCardSettings_Click" for e in projects.iter())
assert any(e.get("PointerEntered")=="ProjectCard_PointerEntered" for e in projects.iter())
files=named("ProjectFilesList")
assert any(e.get("Click")=="ProjectFilesOpenEditor_Click" for e in files.iter())
assert any(e.get("Width")=="{Binding Indent}" for e in files.iter())
assert any(e.get("Glyph")=="{Binding IconGlyph}" for e in files.iter())
assert any(e.get("Text")=="{Binding TypeBadge}" for e in files.iter())
assert any(e.get("Click")=="ProjectFilesCheckbox_Click" for e in files.iter())
assert files.get("SelectionMode")=="Extended"
print("PASS: independent compact card actions and compact local file tree preserve selection controls")


# Project settings is a normal workspace surface, not a ContentDialog.
settings=named("ProjectSettingsWorkspace")
assert settings.get("Visibility")=="Collapsed"
assert any(e.get(xname)=="ProjectSettingsIdentityPane" for e in settings.iter())
assert any(e.get(xname)=="ProjectSettingsRulesPane" for e in settings.iter())
assert any(e.get("Click")=="ProjectSettingsSave_Click" and e.get("Content")=="Save settings" for e in settings.iter())
assert any(e.get(xname)=="ProjectSettingsStatus" for e in settings.iter())
view=(views/"RepositoryWorkspacePage.ProjectSettings.cs").read_text()
assert "SaveProjectSettingsAsync(root" in view
assert "VerifySavedProjectSettings" in view
assert "ProjectSettingsStatus" in view
assert "dialog.PrimaryButtonClick" not in view
assert "WorkspaceSection.ProjectSettings" in (views/"RepositoryWorkspacePage.xaml.cs").read_text()
assert "WorkspaceSection.ProjectSettings" in (views/"RepositoryWorkspacePage.Recovery.cs").read_text()
print("PASS: standalone settings surface and explicit local save result")
