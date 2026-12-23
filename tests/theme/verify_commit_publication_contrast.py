#!/usr/bin/env python3
"""Check semantic badge and native selection palette in all themes without Windows runtime."""
from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2] / "src/RaayaGitDeploy.App"
UI = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
XAML = "{http://schemas.microsoft.com/winfx/2006/xaml}"
workspace = ET.parse(ROOT / "Views/RepositoryWorkspacePage.xaml").getroot()
commits = next(x for x in workspace.iter(UI+"ListView") if x.attrib.get(XAML+"Name")=="CommitsList")
assert commits.attrib["SelectionMode"] == "Multiple"
assert commits.attrib["SelectionChanged"] == "CommitsList_SelectionChanged"
badge = next(x for x in commits.iter(UI+"Button") if x.attrib.get("Tag")=="CommitPublicationBadge")
assert badge.attrib["Click"]=="CompareCommitPublication_Click"
assert badge.attrib["Loaded"]=="CommitPublicationBadge_Loaded"
assert badge.attrib["DataContextChanged"]=="CommitPublicationBadge_DataContextChanged"
assert badge.attrib["Style"]=="{StaticResource CommitBadgeUnknownStyle}"


def themes(scope):
    return {d.attrib[XAML+"Key"]: {child.attrib[XAML+"Key"]:child.attrib["Color"] for child in d}
            for d in scope.findall("./"+UI+"ResourceDictionary/"+UI+"ResourceDictionary.ThemeDictionaries/"+UI+"ResourceDictionary")}


def rgb(color):
    return [int(color[n:n+2],16)/255 for n in (1,3,5)]


def luminance(values):
    linear = [v/12.92 if v <= .04045 else ((v+.055)/1.055)**2.4 for v in values]
    return sum(a*b for a,b in zip(linear,(.2126,.7152,.0722)))


def contrast(fg,bg):
    x,y=sorted((luminance(fg),luminance(bg)))
    return (y+.05)/(x+.05)


def blend(value, surface, opacity):
    return [a*opacity+b*(1-opacity) for a,b in zip(rgb(value),rgb(surface))]


selection = themes(commits.find(UI+"ListView.Resources"))
palette = themes(workspace.find(UI+"Page.Resources"))
for collection in (palette, selection):
    assert set(collection)=={"Light","Dark","Default","HighContrast"}
    assert collection["Default"]==collection["Dark"]
    assert collection["Light"].keys()==collection["HighContrast"].keys()
    assert all(v.startswith("{ThemeResource SystemColor") for v in collection["HighContrast"].values())

styles = {x.attrib[XAML+"Key"]:x for x in workspace.find(UI+"Page.Resources").iter(UI+"Style")}
for status in ("Unknown","Published","Partial","NotPublished"):
    assert styles["CommitBadge"+status+"Style"].attrib["BasedOn"]=="{StaticResource CommitPublicationBadgeStyle}"
    for name in ("Fill","Text","Stroke"):
        for theme in ("Light","Dark"):
            assert "CommitBadge"+status+name+"Brush" in palette[theme]

# All enabled/hover/pressed/disabled badge variants retain sufficient text
# contrast when composited on an unselected or selected history row.
for theme,base in (("Light","#FFFFFF"),("Dark","#243543")):
    p=palette[theme]
    t=selection[theme]
    backgrounds = [base]+[t[k] for k in ("ListViewItemBackgroundSelected","ListViewItemBackgroundSelectedPointerOver","ListViewItemBackgroundSelectedPressed")]
    for state in ("Unknown","Published","Partial","NotPublished"):
        fill=p["CommitBadge"+state+"FillBrush"]
        text=p["CommitBadge"+state+"TextBrush"]
        minimum=min(contrast(blend(text,surface,alpha),blend(fill,surface,alpha))
                    for surface in backgrounds for alpha in (1,.96,.90,.88))
        assert minimum>=4.5,(theme,state,minimum)
        print(f"{theme} {state}: min text contrast {minimum:.2f}:1")
    for suffix in ("","PointerOver","Pressed","Disabled"):
        check=t["ListViewItemCheckDisabledBrush" if suffix=="Disabled" else "ListViewItemCheckPressedBrush" if suffix=="Pressed" else "ListViewItemCheckBrush"]
        selected=t["ListViewItemCheckBoxSelected"+suffix+"Brush"]
        assert contrast(rgb(check),rgb(selected))>=4.5,(theme,suffix)
        border=t["ListViewItemCheckBox"+suffix+"BorderBrush"]
        fill=t["ListViewItemCheckBox"+suffix+"Brush"]
        assert contrast(rgb(border),rgb(fill))>=3,(theme,suffix)
        print(f"{theme} checkbox {suffix or 'Normal'}: check {contrast(rgb(check),rgb(selected)):.2f}:1, outline {contrast(rgb(border),rgb(fill)):.2f}:1")

helper=(ROOT/"Views/RepositoryWorkspacePage.PublicationStyle.cs").read_text()
assert "CommitPublicationState state" in helper
for state in ("Published","Partial","NotPublished"):
    assert f'CommitPublicationState.{state} => "CommitBadge{state}Style"' in helper
assert '_ => "CommitBadgeUnknownStyle"' in helper
print("Native multi-selection, state mapping, high contrast and semantic palette verified.")
