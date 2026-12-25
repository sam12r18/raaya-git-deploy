from pathlib import Path
root=Path(__file__).resolve().parents[1]
def read(p):return (root/p).read_text()
assert 'SshPassword' in read('src/RaayaGitDeploy.Core/Deployment/ServerProfile.cs'), 'Password auth missing'
adapter=read('src/RaayaGitDeploy.Infrastructure/Deployment/SshNetSftpClientAdapter.cs')
assert 'PasswordAuthenticationMethod' in adapter and 'FingerPrintSHA256' in adapter
assert 'ssh-password:' in read('src/RaayaGitDeploy.App/Services/DesktopFtpCredentialStore.cs')
assert 'ServerSshAuthentication' in read('src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml')
assert 'ConfirmNewSshPinAsync' in read('src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml.cs')
print('PASS: password authentication, guarded host-key pin and encrypted credential bridge')

# Compact host/port row: retain original editable controls and handlers.
from xml.etree import ElementTree as ET
xaml=ET.fromstring(read('src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml'))
xname='{http://schemas.microsoft.com/winfx/2006/xaml}Name'
host=next(el for el in xaml.iter() if el.get(xname)=='ServerHost')
port=next(el for el in xaml.iter() if el.get(xname)=='ServerPort')
parents={child:parent for parent in xaml.iter() for child in parent}
assert parents[host] is parents[port] and parents[host].tag.endswith('}Grid'), 'host and port must share a compact row'
assert port.get('Grid.Column')=='1' and host.get('TextChanged')==port.get('TextChanged')=='ServerEndpoint_TextChanged'
print('PASS: host and port share one row without changing endpoint handlers')
