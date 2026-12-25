"""Optional actual Chromium smoke. Set CHROMIUM_EXECUTABLE for a preinstalled browser.
No network dependencies: only the repository-bundled Ace assets are served on loopback.
"""
from pathlib import Path
import os, threading, http.server
from playwright.sync_api import sync_playwright, expect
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
        page=browser.new_page(viewport={'width':1100,'height':650})
        errors=[];requests=[];failures=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.on('request',lambda r:requests.append(r.url))
        page.on('response',lambda r:failures.append((r.status,r.url)) if r.status>=400 else None)
        page.add_init_script('window.savedCommands=[]; window.chrome=window.chrome||{}; window.chrome.webview={postMessage:s=>savedCommands.push(s)};')
        page.goto(origin+'/index.html');page.wait_for_function('window.raayaEditor !== undefined')
        value='class Example {\n  function test() { return "literal </script><img src=https://evil.invalid>"; }\n}\n'
        assert page.evaluate('(v)=>raayaEditor.load(v,"file.js",true,true)',value)
        expect(page.locator('#documentState')).to_have_text('Read-only')
        expect(page.locator('#replace')).to_be_disabled()
        page.keyboard.insert_text('NO');assert page.evaluate('raayaEditor.text()')==value
        page.keyboard.press('Control+s');assert page.evaluate('savedCommands.length')==0
        # Keyboard search replacement must not circumvent immutable history.
        page.keyboard.press('Control+h');page.wait_for_timeout(100)
        if page.locator('.ace_replace_form').is_visible():
            page.locator('.ace_search_form input').fill('Example')
            page.locator('.ace_replace_form input').fill('CHANGED')
            page.locator('.ace_replace_form [action=replaceAll]').click()
        assert page.evaluate('raayaEditor.text()')==value
        page.keyboard.press('Escape')
        page.locator('#outline').click();expect(page.locator('#outlineItems button')).to_have_count(2)
        page.locator('#outlineItems button').nth(1).click();expect(page.locator('#position')).to_contain_text('Ln 2')
        assert page.evaluate('(v)=>raayaEditor.load(v,"file.php",false,false)', '<?php\nfunction apple() {\n  return "fruit";\n}\n')
        page.locator('#gotoLine').click();page.locator('#gotoInput').fill('3');page.locator('#gotoApply').click()
        expect(page.locator('#position')).to_contain_text('Ln 3')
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
        expect(page.locator('.ace_search')).to_be_visible()
        page.locator('.ace_search_form input').fill('fruit')
        page.locator('.ace_replace_form input').fill('pear')
        page.locator('.ace_replace_form [action=replaceAll]').click()
        assert '"pear"' in page.evaluate('raayaEditor.text()')
        expect(page.locator('#documentState')).to_have_text('Unsaved')
        page.keyboard.press('Escape')
        page.locator('#wrap').click();expect(page.locator('#wrap')).to_have_attribute('aria-pressed','true')
        page.locator('#zoomIn').click();expect(page.locator('#zoomLabel')).to_have_text('15px')
        page.locator('#theme').click();expect(page.locator('body')).to_have_attribute('data-theme','dark')
        page.locator('#fold').click();page.locator('#unfold').click()
        page.evaluate('raayaEditor.load("const alphaValue=1;\\nalp","sample.js",false,true)')
        page.evaluate('raayaEditor.goTo(2)');page.keyboard.press('End');page.keyboard.press('Control+Space')
        expect(page.locator('.ace_autocomplete').first).to_be_visible()
        assert 'haValue' in page.locator('.ace_autocomplete').first.inner_text()
        page.keyboard.press('Escape')
        page.set_viewport_size({'width':550,'height':500});page.wait_for_timeout(100)
        assert page.evaluate('document.documentElement.scrollWidth===window.innerWidth')
        assert not errors,errors;assert not failures,failures
        assert all(u.startswith(origin) for u in requests),requests
        print('PASS: advanced offline Ace editor in Chromium (read-only, literal save command, dirty/undo/redo, outline/goto, replace, fold, wrap, zoom/theme, local completion, responsive).')
        browser.close()
