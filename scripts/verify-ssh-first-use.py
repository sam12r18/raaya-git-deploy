from pathlib import Path
r=Path(__file__).resolve().parents[1]
probe=r/'src/RaayaGitDeploy.Infrastructure/Deployment/SshHostKeyProbe.cs'
assert probe.exists(),'missing unauthenticated first-use probe'
s=probe.read_text()
assert 'NoneAuthenticationMethod' in s and 'args.CanTrust=false' in s and 'PasswordAuthenticationMethod' not in s
assert 'HostKeyName' in s and 'FingerPrintSHA256' in s and 'IsConnected' in s
ui=(r/'src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml.cs').read_text()
assert 'EnsureSshHostKeyAsync' in ui and 'Trust this host key' in ui and 'EnsureEndpointUnchanged' in ui
assert ui.count('if(!await EnsureSshHostKeyAsync())return;')==2
print('PASS: uncredentialed host-key discovery, explicit first-use trust, save/test gates')
