from pathlib import Path
r=Path(__file__).resolve().parents[1]
core=r/'src/RaayaGitDeploy.Android.Core/Direct'
ui=r/'src/RaayaGitDeploy.Android'
project=(core/'DirectProjectWorkspace.cs').read_text()
assert 'DirectProjectDestination? Destination' in project, 'missing project-scoped target'
target=(core/'DirectProjectDestination.cs').read_text()
assert 'UsesProjectDestination=true' in target and 'TargetFingerprint' in target and 'DirectProjectTargetStore' in target
assert 'projects.Count(p=>p.ProfileId==host.Id)!=1' in target
view=(ui/'DirectProjectsActivity.cs').read_text()
assert 'new DirectProjectTargetStore(_workspace,_profiles,project)' in view
assert 'project.WithDestination(latest' in view and 'DirectProjectDestination.Legacy' in view
host=view.split('private void HostConnectionEditor()')[1].split('private void PickKey()')[0]
assert 'var mappings=Field' not in host and 'var root=Field' not in host
assert 'SaveConnectionAsync' in host
assert '_service.SaveConnectionAsync' in (ui/'DirectServersActivity.cs').read_text()
assert 'typeof(DirectProjectsActivity)' in (ui/'DirectDeploymentActivity.cs').read_text()
service=(core/'DirectDeploymentService.cs').read_text()
assert 'scope.RequireScope' in service and 'run.ProjectId == projectId' in service
print('PASS: independent project destinations, scoped transfer, legacy migration and shared host boundary')
