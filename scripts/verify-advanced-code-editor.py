from pathlib import Path
r=Path(__file__).resolve().parents[1]
a=r/'src/RaayaGitDeploy.App/Assets/CodeEditor'
js=(a/'editor.js').read_text();html=(a/'index.html').read_text()
assert 'id="replace"' in html,'missing replace toolbar'
assert 'id="gotoLine"' in html and 'id="outline"' in html and 'id="zoomIn"' in html
assert 'setReadOnly(readOnly' in js and 'markSaved' in js and 'setBusy' in js
assert 'window.chrome?.webview?.postMessage' in js and 'postMessage("save")' in js
window=(r/'src/RaayaGitDeploy.App/Views/CodeWorkspaceWindow.cs').read_text()
assert 'args.Source' in window and 'TryGetWebMessageAsString' in window and 'message=="save:"+active' in window
assert 'SaveCoreAsync' in window and 'await _verify(doc.Path)' in window and 'doc.File.Save(text)' in window
print('PASS: advanced editor controls and allowlisted save bridge')
