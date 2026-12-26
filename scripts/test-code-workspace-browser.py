"""Actual offline per-tab model/session, explicit save and theme checks."""
from pathlib import Path
import os, threading, http.server
from playwright.sync_api import sync_playwright,expect
root=Path(__file__).resolve().parents[1]
assets=root/'src/RaayaGitDeploy.App/Assets/CodeEditor'
class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self,*args,**kwargs):super().__init__(*args,directory=str(assets),**kwargs)
    def log_message(self,*args):pass
with http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler) as server:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    origin=f'http://127.0.0.1:{server.server_port}'
    with sync_playwright() as p:
        executable=os.environ.get('CHROMIUM_EXECUTABLE')
        browser=p.chromium.launch(**({'executable_path':executable} if executable else {}),args=['--no-sandbox'])
        for page_name in ('monaco.html','index.html'):
            page=browser.new_page(viewport={'width':960,'height':650})
            errors=[];blocked=[]
            page.on('pageerror',lambda e:errors.append((str(e),e.stack)))
            page.route('**/*',lambda route:route.continue_() if route.request.url.startswith(origin) else (blocked.append(route.request.url),route.abort()))
            page.add_init_script('window.events=[];window.chrome=window.chrome||{};window.chrome.webview={postMessage:s=>events.push(s)}')
            page.goto(origin+'/'+page_name)
            page.wait_for_function('typeof raayaEditor === "object"')
            assert page.evaluate('raayaEditor.configureWorkbench(true)')
            expect(page.locator('#toolbar')).to_be_hidden()
            expect(page.locator('body')).to_have_attribute('data-theme','dark')
            a='a'*32;b='b'*32
            assert page.evaluate(r'([a])=>raayaEditor.openDocument(a,"alpha\n","src/one.txt")',[a])
            page.keyboard.insert_text('EDIT1')
            first=page.evaluate('(a)=>raayaEditor.readDocument(a)',a)
            assert 'EDIT1' in first
            assert page.evaluate(r'([b])=>raayaEditor.openDocument(b,"beta\n","other/one.txt")',[b])
            page.keyboard.insert_text('EDIT2')
            second=page.evaluate('(b)=>raayaEditor.readDocument(b)',b)
            assert 'EDIT2' in second and 'EDIT1' not in second
            assert page.evaluate('(a)=>raayaEditor.selectDocument(a)',a)
            assert page.evaluate('raayaEditor.text()')==first
            assert page.evaluate('raayaEditor.workspaceState().filter(x=>x.dirty).length')==2
            # Tabs preserve undo stack, and a save updates only the explicitly selected model.
            page.evaluate('raayaEditor.undo()');assert page.evaluate('raayaEditor.text()')=='alpha\n'
            page.evaluate('raayaEditor.redo()');assert page.evaluate('raayaEditor.text()')==first
            page.keyboard.press('Control+s')
            assert page.evaluate('(a)=>events.filter(x=>x==="save:"+a).length',a)==1
            assert page.evaluate('events.filter(x=>x==="save").length')==0
            assert page.evaluate('([a,v])=>raayaEditor.markDocumentSaved(a,v)',[a,first])
            assert page.evaluate('(b)=>raayaEditor.workspaceState().find(x=>x.id===b).dirty',b)
            assert page.evaluate('raayaEditor.setBusy(true)')
            page.keyboard.insert_text('BLOCKED');assert page.evaluate('raayaEditor.text()')==first
            assert page.evaluate('raayaEditor.setBusy(false)')
            assert page.evaluate('(b)=>raayaEditor.selectDocument(b)',b)
            assert page.evaluate('raayaEditor.text()')==second
            assert not page.evaluate('(a)=>raayaEditor.openDocument(a,"overwrite","other.txt")',a)
            assert not page.evaluate('raayaEditor.openDocument("../unsafe","data","bad.txt")')
            assert page.evaluate('(b)=>raayaEditor.closeDocument(b)',b)
            assert page.evaluate('raayaEditor.text()')==first
            assert page.evaluate('raayaEditor.configureWorkbench(false)')
            expect(page.locator('body')).to_have_attribute('data-theme','light')
            assert page.evaluate('(a)=>raayaEditor.closeDocument(a)',a)
            assert page.evaluate('raayaEditor.workspaceState().length')==0
            # Monaco cancels pending model-scoped requests when changing tabs.
            # Upstream reports these exact cancellation errors during rapid switches.
            unexpected=[e for e in errors if not (page_name=='monaco.html' and e[0]=='Canceled' and 'Canceled: Canceled' in e[1] and '/monaco/editor.js:' in e[1])]
            assert not unexpected,unexpected
            assert not blocked,blocked
            print('PASS:',page_name,'independent tab buffers and undo, manual save, locked writes, synchronized theme, offline')
            page.close()
        browser.close()
