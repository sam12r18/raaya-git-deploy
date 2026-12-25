from pathlib import Path
import os
from playwright.sync_api import sync_playwright
assets = Path(__file__).resolve().parents[2] / 'src/RaayaGitDeploy.App/Assets/Terminal'
with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=os.environ.get('CHROMIUM_PATH'), args=['--no-sandbox'])
    page = browser.new_page(viewport={'width': 950, 'height': 550})
    errors=[]
    def wait(expr):
        for _ in range(60):
            if page.evaluate(expr): return
            page.wait_for_timeout(100)
        raise AssertionError(expr)
    page.on('pageerror', lambda e: errors.append(str(e)))
    def asset(route):
        path = assets / route.request.url.rsplit('/',1)[-1]
        if path.is_file(): route.fulfill(path=path)
        else: route.abort()
    page.route('https://rd-terminal.local/**', asset)
    page.add_init_script('''
    window.testMessages = [];
    window.chrome = window.chrome || {};
    const bridge = new EventTarget();
    bridge.postMessage = msg => window.testMessages.push(msg);
    window.chrome.webview = bridge;
    window.hostSend = data => bridge.dispatchEvent(new MessageEvent('message', {data}));
    ''')
    page.goto('https://rd-terminal.local/index.html')
    wait('window.testMessages.some(m => m.type==="ready")')
    page.evaluate('hostSend({type:"session",generation:1,running:true,reset:true,focus:true})')
    page.evaluate('hostSend({type:"output",generation:1,data:"PS C:\\\\project> "})')
    wait('document.querySelector(".xterm-rows").textContent.includes("PS C:")')
    page.keyboard.type('git status')
    page.keyboard.press('Enter')
    page.keyboard.press('ArrowUp')
    page.keyboard.press('Control+c')
    page.keyboard.press('Control+v')
    wait('testMessages.some(m=>m.type==="paste")')
    messages=page.evaluate('testMessages')
    data=''.join(m['data'] for m in messages if m['type']=='input')
    assert data == 'git status\r\x1b[A\x03', repr(data)
    page.evaluate('hostSend({type:"paste",generation:1,data:"echo copied"})')
    wait('testMessages.some(m=>m.type==="input"&&m.data==="echo copied")')
    page.evaluate('hostSend({type:"output",generation:1,data:"\\r\\n\\x1b[31mCOLOR\\x1b[0m"})')
    wait('document.querySelector(".xterm-rows").textContent.includes("COLOR")')
    assert page.locator('.xterm-fg-1').count() > 0
    page.evaluate('hostSend({type:"output",generation:1,data:"\\x1b[?1049h\\x1b[HSCREEN"})')
    wait('document.querySelector(".xterm-rows").textContent.includes("SCREEN")')
    assert 'COLOR' not in page.locator('.xterm-rows').inner_text()
    page.evaluate('hostSend({type:"output",generation:1,data:"\\x1b[?1049l"})')
    wait('document.querySelector(".xterm-rows").textContent.includes("COLOR")')
    size=page.evaluate('testMessages.filter(m=>m.type==="resize").at(-1)')
    page.set_viewport_size({'width':650,'height':350})
    wait(f'testMessages.some(m=>m.type==="resize"&&m.cols<{size["cols"]}&&m.rows<{size["rows"]})')
    # A full VT redraw with no literal trailing space may leave the cursor after
    # a real prompt. Snapshot the normal buffer at the cursor, never scrollback.
    page.evaluate('hostSend({type:"output",generation:1,revision:101,data:"\\r\\n\\x1b[2K\\x1b[32mPS C:/project [RD-fixture:1]>\\x1b[0m"})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.revision===101&&m.line==="PS C:/project [RD-fixture:1]>")')
    # Explicit manager request is read-only and reports this exact rendered revision.
    input_count = page.evaluate('testMessages.filter(m=>m.type==="input").length')
    page.evaluate('document.getElementById("terminal").style.display="none"')
    page.evaluate('hostSend({type:"prompt-check",generation:1,request:700})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.request===700&&m.revision===-1&&m.line===null)')
    page.evaluate('document.getElementById("terminal").style.display=""')
    page.evaluate('hostSend({type:"select",generation:1})')
    page.evaluate('hostSend({type:"prompt-check",generation:1,request:701})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.request===701&&m.revision===101&&m.line==="PS C:/project [RD-fixture:1]>")')
    assert page.evaluate('testMessages.filter(m=>m.type==="input").length') == input_count
    page.evaluate('hostSend({type:"output",generation:1,revision:102,data:" partial\\x1b[3D"})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.revision===102&&m.line===null)')
    page.evaluate('hostSend({type:"prompt-check",generation:1,request:702})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.request===702&&m.revision===102&&m.line===null)')
    page.evaluate('hostSend({type:"output",generation:1,revision:103,data:"\\x1b[?1049h\\x1b[HSCREEN"})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.revision===103&&m.line===null)')
    page.evaluate('hostSend({type:"prompt-check",generation:1,request:703})')
    wait('testMessages.some(m=>m.type==="prompt-snapshot"&&m.request===703&&m.line===null)')
    page.evaluate('hostSend({type:"output",generation:1,data:"\\x1b[?1049l"})')
    # New tab must not reset the first screen or mix its output/input.
    page.evaluate('hostSend({type:"session",generation:2,running:true,reset:false,focus:true})')
    page.evaluate('hostSend({type:"output",generation:2,data:"SECOND SESSION"})')
    page.evaluate('hostSend({type:"output",generation:1,data:"\\r\\nBACKGROUND FIRST"})')
    wait('document.querySelector("[data-tab=\\"2\\"] .xterm-rows").textContent.includes("SECOND SESSION")')
    wait('document.querySelector("[data-tab=\\"1\\"] .xterm-rows").textContent.includes("BACKGROUND FIRST")')
    page.keyboard.type('second')
    page.keyboard.press('Enter')
    assert page.evaluate('testMessages.filter(m=>m.type==="input"&&m.generation===2).map(m=>m.data).join("")') == 'second\r'
    page.evaluate('hostSend({type:"select",generation:1})')
    wait('!document.querySelector("[data-tab=\\"1\\"]").hidden && document.querySelector("[data-tab=\\"2\\"]").hidden')
    assert 'COLOR' in page.locator('[data-tab="1"] .xterm-rows').inner_text()
    page.evaluate('hostSend({type:"close",generation:2})')
    wait('!document.querySelector("[data-tab=\\"2\\"]")')
    count=page.evaluate('testMessages.filter(m=>m.type==="input").length')
    page.evaluate('hostSend({type:"session",generation:1,running:false,reset:false})')
    page.keyboard.type('blocked')
    page.wait_for_timeout(300)
    assert page.evaluate('testMessages.filter(m=>m.type==="input").length')==count
    assert errors==[], errors
    print('PASS: direct input, ANSI, alternate screen, resize, independent tabs and background output, selection retains screen, close isolation, stopped input.')
    browser.close()
