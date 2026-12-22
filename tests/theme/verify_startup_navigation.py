#!/usr/bin/env python3
"""Verify the explicit sidebar and startup wiring; native rendering remains a Windows CI/manual check."""
from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2] / "src/RaayaGitDeploy.App"
UI = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
XAML = "{http://schemas.microsoft.com/winfx/2006/xaml}"
page = ET.parse(ROOT / "Views/RepositoryWorkspacePage.xaml").getroot()
nav = next(e for e in page.iter() if e.get(XAML + "Name") == "WorkbenchNavigation")
assert nav.tag == UI + "ListView"
items = list(nav.findall(UI + "ListViewItem"))
assert [i.get("Tag") for i in items] == ["ProjectFiles", "Changes", "Servers", "DeployQueue", "History", "Commits", "Terminal", "Commands"]
for item in items:
    assert item.find(".//" + UI + "SymbolIcon") is not None
    label = item.find(".//" + UI + "TextBlock")
    assert label is not None and label.get("Visibility", "Visible") == "Visible"
shell = next(e for e in page.iter() if e.get(XAML + "Name") == "WorkbenchNavigationShell")
assert shell.get("Width") == "220"
assert 'Click="WorkbenchNavigationToggle_Click"' in (ROOT / "Views/RepositoryWorkspacePage.xaml").read_text()
code = (ROOT / "Views/RepositoryWorkspacePage.xaml.cs").read_text()
assert "Loaded += Workspace_Loaded;" in code and "RestoreLastRepositoryAsync" in code
assert "NavigateToSection(ViewModel.SelectedSection)" in code
for cs in (ROOT / "Views").glob("RepositoryWorkspacePage*.cs"):
    assert "WorkbenchNavigation.MenuItems" not in cs.read_text()
    assert "WorkbenchNavigation.IsPaneOpen" not in cs.read_text()
print("All eight explicit sidebar items, expanded startup, navigation wiring and restoration hook verified.")
