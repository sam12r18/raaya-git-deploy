from pathlib import Path
import hashlib,json,sys
root=Path(sys.argv[1])
m=json.loads((root/'manifest.json').read_text())
assert m['package']=='monaco-editor@0.55.1' and m['dompurify']=='3.5.2'
actual={p.relative_to(root).as_posix() for p in root.rglob('*') if p.is_file()}-{'manifest.json'}
assert actual==set(m['sha256'])
for rel,expected in m['sha256'].items():assert hashlib.sha256((root/rel).read_bytes()).hexdigest()==expected,rel
assert {'editor.js','editor.css','editor.worker.js','ts.worker.js','json.worker.js','css.worker.js','html.worker.js','LICENSE','ThirdPartyNotices.txt','LICENSE-marked.md','LICENSE-dompurify'}<=actual
print('PASS: all packaged Monaco assets match generated integrity manifest')
