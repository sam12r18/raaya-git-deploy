from pathlib import Path
import xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
src=root/"src"
xaml=ET.parse(src/"RaayaGitDeploy.App/Views/RepositoryWorkspacePage.xaml").getroot()
assert any(x.get("Click")=="HostFiles_Click" and x.get("Content")=="Host files…" for x in xaml.iter())
win=(src/"RaayaGitDeploy.App/Views/RepositoryWorkspacePage.HostFiles.cs").read_text()
android=(src/"RaayaGitDeploy.Android/DirectProjectsActivity.HostFiles.cs").read_text()
for code,first,last in [(win,'Confirm("Review exact changes"','Confirm("Confirm remote save"'),(android,'HostConfirmAsync("بازبینی تغییرات دقیق"','HostConfirmAsync("تأیید نهایی ذخیره روی هاست"')]:
    assert first in code and last in code
    assert code.index(first)<code.index("ConfirmFirstReview(review)")<code.index(last)<code.index("SaveReviewedAsync")
    assert "RevealInLocalUi()" in code
    assert "File.Write" not in code and "Trace." not in code
assert "SecondaryButtonText=document.Sensitive?\"\":\"Copy host version to local…\"" in win
assert "RemoteToLocalCopy" not in android
assert "WindowManagerFlags.Secure" in android and "SaveEnabled=false" in android
ftp=(src/"RaayaGitDeploy.Infrastructure/Deployment/FtpRemoteTransport.cs").read_text()
assert "FTPS editor is read-only" in ftp
ssh=(src/"RaayaGitDeploy.Infrastructure/Deployment/SftpProjectFileEditorConnection.cs").read_text()
assert "RenameFile(stage,target,isPosix:true)" in ssh
assert "UploadFile" not in ssh
print("PASS: native host editor entrypoints, two exact-value gates, sensitive host-only and atomic-only SFTP")
