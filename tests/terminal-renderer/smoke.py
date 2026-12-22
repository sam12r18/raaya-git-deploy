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
    count=page.evaluate('testMessages.filter(m=>m.type==="input").length')
    page.evaluate('hostSend({type:"session",generation:2,running:false,reset:true})')
    page.keyboard.type('blocked')
    page.wait_for_timeout(300)
    assert page.evaluate('testMessages.filter(m=>m.type==="input").length')==count
    assert errors==[], errors
    print('PASS: direct key input, Enter, shell history, interrupt, clipboard paste, ANSI color, alternate screen restore, measured resize, stopped input, no JS errors.')
    browser.close()
