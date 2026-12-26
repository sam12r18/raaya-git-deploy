"""Actual offline Chromium engine smoke. Build generated Monaco assets under Assets/CodeEditor/monaco first."""
from pathlib import Path
import os, threading, http.server
from playwright.sync_api import sync_playwright, expect
root=Path(__file__).resolve().parents[1]
assets=root/'src/RaayaGitDeploy.App/Assets/CodeEditor'
assert (assets/'monaco/manifest.json').exists()
class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self,*args,**kwargs):super().__init__(*args,directory=str(assets),**kwargs)
    def log_message(self,*args):pass
with http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler) as server:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    origin=f'http://127.0.0.1:{server.server_port}'
    with sync_playwright() as p:
        executable=os.environ.get('CHROMIUM_EXECUTABLE')
        browser=p.chromium.launch(**({'executable_path':executable} if executable else {}),args=['--no-sandbox'])
        page=browser.new_page(viewport={'width':1100,'height':650})
        requests=[];errors=[];failures=[];workers=[];warnings=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.on('console',lambda m:warnings.append(m.text) if m.type in ('error','warning') else None)
        page.on('request',lambda r:requests.append(r.url))
        page.on('response',lambda r:failures.append((r.status,r.url)) if r.status>=400 else None)
        page.on('worker',lambda w:workers.append(w.url))
        page.route('**/*',lambda route:route.continue_() if route.request.url.startswith(origin) else route.abort())
        page.add_init_script('window.savedCommands=[]; window.chrome=window.chrome||{}; window.chrome.webview={postMessage:s=>savedCommands.push(s)};')
        page.goto(origin+'/monaco.html')
        page.wait_for_function('window.raayaEditor !== undefined',timeout=20000)
        value='class Example {\n  method() { return "literal </script><img src=https://evil.invalid>"; }\n}\n'
        assert page.evaluate('(v)=>raayaEditor.load(v,"file.js",true,true)',value)
        expect(page.locator('#documentState')).to_have_text('Read-only')
        expect(page.locator('#replace')).to_be_disabled()
        page.keyboard.insert_text('NO');assert page.evaluate('raayaEditor.text()')==value
        page.keyboard.press('Control+s');assert page.evaluate('savedCommands.length')==0
        # Native Monaco find remains available for read-only; replace cannot edit.
        page.locator('#find').click()
        expect(page.locator('.find-widget')).to_be_visible()
        page.keyboard.press('Escape')
        page.locator('#outline').click();expect(page.locator('#outlineItems button')).to_have_count(1)
        assert page.evaluate('(v)=>raayaEditor.load(v,"file.js",false,false)', 'function apple() {\n  return "fruit";\n}\n')
        page.locator('#gotoLine').click();page.locator('#gotoInput').fill('2');page.locator('#gotoApply').click()
        expect(page.locator('#position')).to_contain_text('Ln 2')
        page.keyboard.press('End');page.keyboard.insert_text(' // edit')
        modified=page.evaluate('raayaEditor.text()');assert '// edit' in modified
        expect(page.locator('#documentState')).to_have_text('Unsaved')
        page.keyboard.press('Control+s');assert page.evaluate('savedCommands')==['save']
        page.evaluate('raayaEditor.setBusy(true)');page.keyboard.insert_text('BLOCKED');assert page.evaluate('raayaEditor.text()')==modified
        page.evaluate('(v)=>raayaEditor.markSaved(v)',modified);page.evaluate('raayaEditor.setBusy(false)')
        expect(page.locator('#documentState')).to_have_text('Saved')
        page.locator('#undo').click();expect(page.locator('#documentState')).to_have_text('Unsaved')
        page.locator('#redo').click();expect(page.locator('#documentState')).to_have_text('Saved')
        page.locator('#replace').click()
        page.get_by_role('textbox',name='Find',exact=True).fill('fruit')
        page.get_by_role('textbox',name='Replace',exact=True).fill('pear')
        page.get_by_role('button',name='Replace All (Ctrl+Alt+Enter)').click()
        assert 'pear' in page.evaluate('raayaEditor.text()')
        expect(page.locator('#documentState')).to_have_text('Unsaved')
        page.keyboard.press('Escape')
        page.locator('#palette').click();expect(page.locator('.quick-input-widget')).to_be_visible()
        page.keyboard.press('Escape')
        page.locator('#wrap').click();expect(page.locator('#wrap')).to_have_attribute('aria-pressed','true')
        page.locator('#minimap').click();expect(page.locator('#minimap')).to_have_attribute('aria-pressed','false')
        page.locator('#zoomIn').click();expect(page.locator('#zoomLabel')).to_have_text('15px')
        page.locator('#theme').click();expect(page.locator('body')).to_have_attribute('data-theme','dark')
        page.locator('#fold').click();page.locator('#unfold').click()
        # Real TypeScript worker provides local semantic diagnostics/completions.
        assert not page.evaluate('raayaEditor.load("other","different.txt",false,false)')
        page.set_viewport_size({'width':550,'height':500});page.wait_for_timeout(200)
        assert page.evaluate('document.documentElement.scrollWidth===window.innerWidth')
        ts=browser.new_page(viewport={'width':1000,'height':600})
        ts.on('pageerror',lambda e:errors.append(str(e)))
        ts.on('console',lambda m:warnings.append(m.text) if m.type in ('error','warning') else None)
        ts.on('request',lambda r:requests.append(r.url))
        ts.on('response',lambda r:failures.append((r.status,r.url)) if r.status>=400 else None)
        ts.on('worker',lambda w:workers.append(w.url))
        ts.route('**/*',lambda route:route.continue_() if route.request.url.startswith(origin) else route.abort())
        ts.goto(origin+'/monaco.html');ts.wait_for_function('window.raayaEditor !== undefined')
        assert ts.evaluate('raayaEditor.load("const alphaValue: number = 1;\\nalp","sample.ts",false,true)')
        ts.evaluate('raayaEditor.goTo(2)');ts.keyboard.press('End');ts.keyboard.press('Control+Space')
        expect(ts.locator('.suggest-widget.visible')).to_be_visible(timeout=20000)
        expect(ts.locator('.suggest-widget.visible')).to_contain_text('alphaValue',timeout=20000)
        assert any('ts.worker.js' in w for w in workers),workers
        ts.keyboard.press('Escape')
        assert not errors,errors;assert not failures,failures
        assert all(u.startswith(origin) for u in requests),requests
        assert not [w for w in warnings if 'Content Security Policy' in w or 'Could not create web worker' in w],warnings
        print('PASS: offline Monaco, actual TS worker autocomplete, read-only/save/dirty/undo/redo, minimap, wrapping, zoom/theme, responsive—all local.')
        browser.close()
