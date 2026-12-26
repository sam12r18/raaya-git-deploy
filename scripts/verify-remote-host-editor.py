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
assert "Direct FTPS overwrite or readback could not be confirmed" in ftp
adapter=(src/"RaayaGitDeploy.Infrastructure/Deployment/FluentFtpClientAdapter.cs").read_text()
direct=adapter.split("public async Task OverwriteEditorFileAsync",1)[1].split("public Task UploadAsync",1)[0]
assert "client.OpenWrite(path,FtpDataType.Binary,-1L,ct)" in direct
assert "RequireRegularEntryAsync" in direct and "WriteAsync" in direct
assert "client.Upload" not in direct and "DeleteAsync" not in direct and "File." not in direct
assert "IsReadOnly=!host.CanAttemptSave" in win and "edit.Enabled=host.CanAttemptSave" in android
assert "NOT atomic" in win and "غیراتمی" in android
ssh=(src/"RaayaGitDeploy.Infrastructure/Deployment/SftpProjectFileEditorConnection.cs").read_text()
assert "RenameFile(stage,target,isPosix:true)" in ssh
assert "UploadFile" not in ssh
print("PASS: native host editor entrypoints, two exact-value gates, sensitive host-only and atomic SFTP and separately reviewed non-atomic FTPS")
