from pathlib import Path
import json,xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
a=root/'src/RaayaGitDeploy.App'
html=(a/'Assets/CodeEditor/monaco.html').read_text()
assert "default-src 'none'" in html and "connect-src 'none'" in html and "worker-src 'self'" in html
assert "script-src 'self'" in html and 'unsafe-eval' not in html and 'https://' not in html
assert 'monaco/editor.js' in html and 'monaco/editor.css' in html
window=(a/'Views/CodeEditorWindow.cs').read_text()
assert 'IsWebMessageEnabled=false' in window and 'args.Uri,_activeEditorUrl' in window
assert 'NavigateEditorAsync(core,MonacoEditorUrl)' in window and 'NavigateEditorAsync(core,AceEditorUrl)' in window
assert window.index('NavigateEditorAsync(core,MonacoEditorUrl)') < window.index('LoadTextAsync(_snapshot,true)')
assert 'Ace fallback (Monaco unavailable)' in window and 'LocalCodeDocument.Open' not in window
ide=(a/'Views/CodeWorkspaceWindow.cs').read_text()
assert 'message=="save:"+active' in ide and 'args.Source!=_url' in ide
assert 'CoreWebView2WebResourceRequestSourceKinds.Document' in window and 'CreateWebResourceResponse' in window
tools=root/'tools/monaco-editor'
lock=json.loads((tools/'package-lock.json').read_text())
assert lock['packages']['node_modules/monaco-editor']['version']=='0.55.1'
assert lock['packages']['node_modules/monaco-editor']['integrity'].startswith('sha512-')
assert lock['packages']['node_modules/dompurify']['version']=='3.5.2'
source=(tools/'editor.mjs').read_text()
assert 'new Worker(new URL(' in source and "type:'module'" in source
assert 'window.chrome.webview.postMessage("save")' in source and 'raayaEditor=Object.freeze' in source
assert 'readOnly:readOnly||busy' in source and 'loaded&&(dirty()||path!==loadedPath)' in source
assert 'minimap' in source and 'editor.action.quickCommand' in source
project=ET.parse(a/'RaayaGitDeploy.App.csproj').getroot()
for target in ['BuildOfflineMonaco','CopyMonacoToOutput','CopyMonacoToPublish']:
 assert any(e.get('Name')==target for e in project.findall('Target'))
print('PASS: pinned offline Monaco build, exact local bridge, no runtime CDN, pre-load Ace fallback')
