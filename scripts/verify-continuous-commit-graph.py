"""Guard against vertical gaps between real parent-edge graph rows."""
from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
page=ET.parse(root/"src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml").getroot()
xname="{http://schemas.microsoft.com/winfx/2006/xaml}Name"
ns="{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
rows=next(e for e in page.iter() if e.get(xname)=="CommitsList")
style=rows.find(f"{ns}ListView.ItemContainerStyle/{ns}Style")
setters={e.get("Property"):e.get("Value") for e in style}
assert setters.get("VerticalContentAlignment")=="Stretch", "Commit graph must occupy the entire row height"
assert setters.get("Margin")=="0" and setters.get("Padding")=="0", "No external row spacing"
grid=rows.find(f"{ns}ListView.ItemTemplate/{ns}DataTemplate/{ns}Grid")
assert grid.get("Padding")=="6,0", "Vertical template padding leaves disconnected edges"
canvas=grid.find(f"{ns}Canvas")
assert canvas.get("VerticalAlignment")=="Stretch" and canvas.get("Margin")=="0", "Graph canvas must touch adjacent rows"
assert canvas.get("Width")=="{Binding Graph.Width}", "Preserve fixed lane origin"
print("PASS: commit graph row boundaries have no vertical gap")

assert grid.get("DataContextChanged")=="CommitHistoryRow_DataContextChanged", "Recycled history rows must reset their presence band"
assert any(e.get("Text")=="{Binding HistoryPresenceLabel}" for e in grid.iter()), "Local/incoming/unknown must remain understandable without color"
for name in ("CommitHistoryLocalBandBrush","CommitHistoryIncomingBandBrush"):
    brushes=[e for e in page.iter() if e.get("{http://schemas.microsoft.com/winfx/2006/xaml}Key")==name]
    assert len(brushes)==4 and any(e.get("Color")=="Transparent" for e in brushes), "Provide theme-specific translucent bands and no high-contrast color dependence"
print("PASS: history presence labels, theme bands and recycled rows")
