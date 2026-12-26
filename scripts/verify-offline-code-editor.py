"""Static packaging and bridge safety guard (run in repo root or from any cwd)."""
from pathlib import Path
import re, json, hashlib
r=Path(__file__).resolve().parents[1]
a=r/'src/RaayaGitDeploy.App/Assets/CodeEditor'
js=(a/'editor.js').read_text();html=(a/'index.html').read_text()
assert "connect-src 'none'" in html and "worker-src 'none'" in html
assert 'https://' not in html and 'http://' not in html and (a/'ace/LICENSE').stat().st_size>100
manifest=json.loads((a/'vendor-sha256.json').read_text())
assert manifest['package']=='ace-builds@1.43.3'
assert set(manifest['sha256'])=={p.name for p in (a/'ace').iterdir() if p.is_file()}
for name,sha in manifest['sha256'].items(): assert hashlib.sha256((a/'ace'/name).read_bytes()).hexdigest()==sha,name
assert 'setReadOnly(readOnly)' in js and 'setUseWorker(false)' in js
for name in set(re.findall(r":'([a-z]+)'",js.split('const modes=')[1].split(';')[0])):
    assert (a/'ace'/f'mode-{name}.js').exists(),name
for name in ['ace.js','theme-chrome.js','theme-tomorrow_night.js','ext-searchbox.js','mode-text.js']:
    assert (a/'ace'/name).is_file()
history=(r/'src/RaayaGitDeploy.App/Views/RepositoryWorkspacePage.HistorySelection.cs').read_text()
assert 'new CodeEditorWindow' in history and 'ls-files","--stage","-z"' in history
window=(r/'src/RaayaGitDeploy.App/Views/CodeEditorWindow.cs').read_text()
assert 'JsonSerializer.Serialize(text)' in window and 'LoadTextAsync(doc.Text,false)' in window and 'WindowClosing' in window
assert 'IsWebMessageEnabled=true' in window and 'NavigationStarting' in window
assert 'args.Source,_activeEditorUrl' in window and 'message=="save"' in window and 'AreHostObjectsAllowed=false' in window
source=(r/'src/RaayaGitDeploy.Presentation/Workspace/LocalCodeDocument.cs').read_text()
assert 'ValidateFile' in source and 'SequenceEqual(_baseline)' in source and 'File.Replace' in source
assert 'Assets\\CodeEditor\\**\\*' in (r/'src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj').read_text()
print('PASS: offline vendor assets, strict bridge, immutable history, bounded local save guards')
