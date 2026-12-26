#!/usr/bin/env python3
"""Verify the desktop palette resources, contrast and XAML references without Windows SDK."""
from pathlib import Path
import re
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2] / "src/RaayaGitDeploy.App"
UI = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
XAML = "{http://schemas.microsoft.com/winfx/2006/xaml}"

app = ET.parse(ROOT / "App.xaml").getroot()
assert app.attrib["RequestedTheme"] == "Light"
themes = {
    d.attrib[XAML + "Key"]: {
        item.attrib[XAML + "Key"]: item.attrib.get("Color")
        for item in d
    }
    for d in app.iter(UI + "ResourceDictionary")
    if XAML + "Key" in d.attrib
}
assert set(themes) == {"Light", "Dark", "HighContrast"}
assert set(themes["Light"]) == set(themes["Dark"]) == set(themes["HighContrast"])
assert all(value.startswith("{ThemeResource SystemColor") for value in themes["HighContrast"].values())

def luminance(color):
    rgb = [int(color[n:n+2], 16) / 255 for n in (1, 3, 5)]
    linear = [v / 12.92 if v <= .04045 else ((v + .055) / 1.055) ** 2.4 for v in rgb]
    return sum(a * b for a, b in zip(linear, (.2126, .7152, .0722)))

def contrast(a, b):
    x, y = sorted([luminance(a), luminance(b)])
    return (y + .05) / (x + .05)

for theme in ("Light", "Dark"):
    t = themes[theme]
    for fg, bg in (
        ("WorkbenchAccentTextBrush", "WorkbenchAccentBrush"),
        ("WorkbenchCodeTextBrush", "WorkbenchCodeSurfaceBrush"),
        ("TextFillColorSecondaryBrush", "WorkbenchCanvasBrush"),
        ("TextFillColorSecondaryBrush", "CardBackgroundFillColorDefaultBrush"),
        ("TextFillColorSecondaryBrush", "WorkbenchNavigationBrush"),
        ("TextFillColorSecondaryBrush", "WorkbenchSoftFillBrush"),
    ):
        value = contrast(t[fg], t[bg])
        assert value >= 4.5, (theme, fg, bg, value)
        print(f"{theme} {fg}/{bg}: {value:.2f}:1")

accent = {e.attrib[XAML + "Key"]: e.text for e in app.iter(UI + "Color")}
for key in ("SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"):
    assert contrast("#FFFFFF", accent[key]) >= 4.5
for key in ("SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3"):
    assert contrast("#112C39", accent[key]) >= 4.5

defined = set(themes["Light"]) | {e.attrib[XAML + "Key"] for e in app.iter(UI + "Style")}
for xaml in ROOT.rglob("*.xaml"):
    if {"obj", "bin"} & set(xaml.relative_to(ROOT).parts):
        continue
    ET.parse(xaml)
    for name in re.findall(r"\{(?:Static|Theme)Resource (Workbench\w+)\}", xaml.read_text()):
        assert name in defined, (xaml, name)

workspace = (ROOT / "Views/RepositoryWorkspacePage.xaml").read_text()
assert 'Background="{ThemeResource WorkbenchCanvasBrush}"' in workspace
terminal = workspace.split('x:Name="TerminalWorkspace"', 1)[1].split('x:Name="CommandsWorkspace"', 1)[0]
assert 'Background="#101318"' in terminal and 'x:Name="TerminalWebView"' in terminal
assert all(f'x:Name="{name}"' in workspace for name in ("ChangesWorkspace", "CommitsWorkspace", "TerminalWorkspace", "CommandsWorkspace", "DeployQueueWorkspace", "HistoryWorkspace", "ServersWorkspace"))
print("Theme palette, contrast, all XAML definitions and terminal exception verified.")

# Compact history must allocate the full remaining space to log and file panes.
commit_history = workspace.split('<Grid x:Name="CommitsWorkspace"', 1)[1].split('<Grid x:Name="TerminalWorkspace"', 1)[0]
assert 'SelectedCommitDiffText' not in commit_history, "Diff belongs in a dedicated modal, not an inline pane"
assert 'x:Name="HistoryQueueFlyout"' in commit_history and '<Expander' not in commit_history
assert 'x:Name="HistoryRefPicker"' in commit_history and 'Width="200"' in commit_history
assert 'Click="HistoryViewDiff_Click"' not in commit_history and 'Click="HistoryViewFile_Click"' not in commit_history
assert 'KeyDown="CommitFilesList_KeyDown"' in commit_history
assert 'SelectionMode="Extended"' in commit_history
assert commit_history.count('MinHeight" Value="30"') >= 2
assert 'x:Name="HistoryFileCount"' in commit_history and 'x:Name="HistoryCommitCount"' in commit_history
