"""Contract checks for the native editor Git/publish entry point and reviewed lifecycle."""
from pathlib import Path
r=Path(__file__).resolve().parents[1]
v=r/'src/RaayaGitDeploy.App/Views'
w=(v/'CodeWorkspaceWindow.cs').read_text()
a=(v/'CodeWorkspaceWindow.ProjectActions.cs').read_text()
launch=(v/'RepositoryWorkspacePage.CodeWorkspace.cs').read_text()
flow=(v/'RepositoryWorkspacePage.CodeActions.cs').read_text()
service=(r/'src/RaayaGitDeploy.Infrastructure/GitCli/GitMutationService.Editor.cs').read_text()
assert 'AddMenu("Git"' in w and 'Commit saved files' in w and 'AddMenu("Publish"' in w
assert 'Publish saved local files' in w and 'Publish last editor commit' in w and 'Stop after current transfer' in w
assert a.index('CheckAsync("setBusy(true)")')<a.index('_dirty.Count!=0')<a.index('doc.File.VerifyUnchanged()')<a.index('await _publish')
assert 'context=outcome.Context;_codeWorkspaceContext=context;lastCommit=outcome' in launch
assert 'ReviewEditorCommitAsync' in flow and 'await ReviewEditorCommitDialogAsync' in flow and 'await mutation.CommitEditorSelectionAsync(approved' in flow
assert 'IsChecked=false' in flow and 'IsPrimaryButtonEnabled=false' in flow and 'Commit message' in flow
assert flow.index('await VerifyEditorProjectAsync(expected,documents)',flow.index('await ReviewEditorCommitDialogAsync'))<flow.index('await mutation.CommitEditorSelectionAsync')
assert 'VerifyEditorOperationContextAsync' in flow and 'RequireEmptyReviewQueue' in flow
assert 'GitChangeKind.Modified&&!c.IsStaged&&c.IsUnstaged' in flow
assert '["--literal-pathspecs","commit","--only","-m",normalized,"--"' in service
assert 'SequenceEqual(current.Files)' in service and 'expectedPaths.SetEquals(actualPaths)' in service and 'diff!=file.Diff' in service
assert 'IsSelectedHeadFileCleanAsync' in service and 'OperationMarkers' in service and 'GitChangeKind.Conflicted' in service
assert 'PushCurrentBranchAsync' not in flow and '"push"' not in service
assert 'QuickTarget()' in flow and 'MatchesEffectiveTarget(target)' in flow and 'ExclusionRules()' in flow
assert 'PrepareDirectUploadAsync' in flow and 'ReviewHistoryDeploymentAsync' in flow and 'directUpload:true' in flow
assert 'PrepareProjectFilesUploadAsync' in flow and 'DeploymentConfirmationDialogFactory.Create' in flow
assert 'preview.Operations.Any(o=>o.Kind==DeploymentOperationKind.Delete)' in flow
assert 'o.RemotePath' in flow and 'sensitive.Length>0' in flow
assert 'ExecuteReviewedUploadAsync' in flow and 'ExecuteQuickDirectUploadAsync' in flow and 'ExecuteProjectFilesUploadAsync' in flow
assert 'VerifyAfterUploadAsync' in flow and 'NavigateToSection' not in flow and 'AdoptDirectUpload' not in flow
assert 'await VerifyEditorProjectAsync(expected,documents)' in flow[flow.index('ExecuteReviewedUploadAsync(async'):]
assert '_codeWorkspacePublishing&&_stopDeployment' in flow
print('PASS: explicit clean-buffer selected commit and confirmed project-bound publish, exact literal paths, no implicit push/navigation')
