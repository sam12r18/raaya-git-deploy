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
