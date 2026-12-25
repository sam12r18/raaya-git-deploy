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
assert any(e.get("Text")=="{Binding FormatIconLabel}" for e in files.iter())
assert any(e.get("Text")=="{Binding ModifiedLabel}" for e in files.iter())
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
# Display name is an editable local label, never a repository key.
name=named("ProjectSettingsDisplayName")
assert name.get("Header")=="Project name"
assert name.get("TextChanged")=="ProjectSettingsDisplayName_Changed"
assert named("ProjectSettingsResetName").get("Click")=="ProjectSettingsResetName_Click"
assert "ProjectSettingsDisplayName.Text=entry.DisplayName" in view
assert "ProjectSettingsName.Text=saved.Name" in view
assert "SaveProjectSettingsAsync(root,choice,preview,rules,icon,CancellationToken.None,testRules,displayName)" in view
assert "MatchesProjectSettings(original,choice,preview,rules,icon,testRules,displayName)" in view
assert named("ProjectHeaderDisplayName").get("Visibility")=="Collapsed"
catalog=(root/"src/RaayaGitDeploy.Infrastructure/GitCli/JsonDesktopProjectCatalog.cs").read_text()
assert "string? DisplayName=null" in catalog and "DisplayName = displayName is null ? existing.DisplayName" in catalog
assert "public string Name => DisplayName ??" in catalog
print("PASS: editable project label, preserved repository key, confirmed readback and header")

# Keep the dedicated grouping guard in the existing desktop CI surface check.
import runpy
runpy.run_path(str(root/"scripts/verify-windows-project-groups.py"))

runpy.run_path(str(root/"scripts/verify-windows-changes-workspace.py"))

runpy.run_path(str(root/"scripts/verify-pull-merge.py"))

runpy.run_path(str(root/"scripts/verify-project-identity-refresh.py"))

runpy.run_path(str(root/"scripts/verify-offline-code-editor.py"))

runpy.run_path(str(root/"scripts/verify-saved-command-scope.py"))
runpy.run_path(str(root/"scripts/verify-android-project-targets.py"))

runpy.run_path(str(root/"scripts/verify-continuous-commit-graph.py"))

runpy.run_path(str(root/"scripts/verify-advanced-code-editor.py"))
