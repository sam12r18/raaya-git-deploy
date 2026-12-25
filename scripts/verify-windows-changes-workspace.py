"""Structural guard: modes are explicit, baseline is optional, actions stay mode-scoped."""
from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
views=root/"src/RaayaGitDeploy.App/Views"
xname="{http://schemas.microsoft.com/winfx/2006/xaml}Name"
page=ET.parse(views/"RepositoryWorkspacePage.xaml").getroot()
def named(name): return next((e for e in page.iter() if e.get(xname)==name),None)
def handlers(element): return {e.get("Click") for e in element.iter() if e.get("Click")}
def descendants(element): return {e.get(xname) for e in element.iter() if e.get(xname)}
toolbar=named("ChangesGitToolbar")
assert toolbar is not None, "Repository synchronization belongs in the shared top toolbar"
assert {"Fetch_Click","Pull_Click","LocalChanges_Click","QuickPush_Click","BackToProjectWorkspace_Click"} <= handlers(toolbar)
baseline=named("ChangesBaselineExpander")
assert baseline is not None and baseline.get("IsExpanded")=="False", "baseline configuration is optional and collapsed initially"
assert {"LoadDeployedBaseline_Click","MarkDeployedBaseline_Click","Compare_Click"} <= handlers(baseline)
assert {"BaseRefTextBox","DeploymentBaselineStatus"} <= descendants(baseline)
local=named("ChangesLocalActions")
commit=named("ChangesLocalCommitPane")
deploy=named("ChangesDeploymentActions")
assert local is not None and commit is not None and deploy is not None
assert handlers(local)=={"StageSelected_Click","UnstageSelected_Click"}
assert handlers(commit)=={"CommitStaged_Click"}
assert handlers(deploy)=={"DirectReviewUpload_Click","DeployAddSelectedChange_Click"}
assert "CommitMessageTextBox" in descendants(commit)
for panel,guard in [(local,"CanMutateLocalChanges"),(commit,"CanMutateLocalChanges"),(deploy,"CanQueueReviewedChanges")]:
    for e in panel.iter():
        if e.get("Click"): assert guard in e.get("IsEnabled","")
assert named("ChangesList").get("SelectionMode")=="Extended"
assert named("ChangesList").get("DoubleTapped")=="PathTree_DoubleTapped"
assert "SelectAllChanges_Click" in handlers(named("ChangesMasterPane"))
assert "{x:Bind ViewModel.SelectedDiffText, Mode=OneWay}" in [e.get("Text") for e in named("ChangesDetailPane").iter()]
view=(views/"RepositoryWorkspacePage.GitMutations.cs").read_text()
assert "var local = ViewModel.ReviewMode == GitReviewMode.Local;" in view
assert "var deploy = ViewModel.ReviewMode is GitReviewMode.Pulled or GitReviewMode.Deployed;" in view
for name in ["ChangesLocalActions","ChangesLocalCommitPane","ChangesDeploymentActions","ChangesReadOnlyHint","ChangesModeText"]:
    assert name in view
page_cs=(views/"RepositoryWorkspacePage.xaml.cs").read_text()
assert "nameof(RepositoryWorkspaceViewModel.ReviewMode)) UpdateChangesModeSurface();" in page_cs
assert "UpdateChangesModeSurface();" in page_cs
print("PASS: optional baseline, compact toolbar, context-specific actions, existing selection/diff guards")
