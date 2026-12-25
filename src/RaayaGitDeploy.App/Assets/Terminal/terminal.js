(() => {
  'use strict';
  const bridge = window.chrome && window.chrome.webview;
  if (!bridge) return;
  const host = document.getElementById('terminal');
  const sessions = new Map();
  let active = null;
  let nextFrame = 0;
  const post = (type, generation, fields = {}) => bridge.postMessage({type, generation, ...fields});

  function create(generation) {
    const pane = document.createElement('div');
    pane.className = 'terminal-pane';
    pane.dataset.tab = String(generation);
    pane.hidden = true;
    host.appendChild(pane);
    const term = new Terminal({
    fontFamily: '"Cascadia Mono", Consolas, monospace',
    fontSize: 14,
    lineHeight: 1.15,
    cursorBlink: true,
    cursorStyle: 'block',
    scrollback: 10000,
    allowProposedApi: false,
    disableStdin: true,
    theme: {
      background: '#101318', foreground: '#e5e9f0', cursor: '#e5e9f0',
      selectionBackground: '#374d67', black: '#101318', red: '#ef7777',
      green: '#8acb93', yellow: '#eacb77', blue: '#84aafa', magenta: '#d8a4ed',
      cyan: '#78d2d7', white: '#e5e9f0', brightBlack: '#7c8897',
      brightRed: '#ff9b9b', brightGreen: '#a7e6ac', brightYellow: '#ffe5a0',
      brightBlue: '#acc8ff', brightMagenta: '#edd0ff', brightCyan: '#abf3f5',
      brightWhite: '#ffffff'
    },
    linkHandler: { activate: () => {} }
  });
    const fit = new FitAddon.FitAddon();
    term.loadAddon(fit);
    term.open(pane);
    term.parser.registerOscHandler(52, () => true);
    const session = {pane, term, fit, running: false, generation, pendingRevision: null, renderedRevision: null};
    sessions.set(generation, session);
    term.onData(data => {
      // Hidden shells keep rendering; device-status responses must reach their own process too.
      if (session.running) post('input', generation, {data});
    });
    term.onResize(({cols, rows}) => {
      if (active === session) post('resize', generation, {cols, rows});
    });
    term.attachCustomKeyEventHandler(event => {
      if (active !== session) return false;
      if (event.type !== 'keydown' || !event.ctrlKey || event.altKey) return true;
      const key = event.key.toLowerCase();
      if (key === 'c' && (event.shiftKey || term.hasSelection())) {
        const data = term.getSelection();
        if (data) post('copy', generation, {data});
        event.preventDefault();
        return false;
      }
      if (key === 'v') {
        if (session.running) post('paste', generation);
        event.preventDefault();
        return false;
      }
      return true;
    });
    return session;
  }

  // Read only the active normal buffer at the real cursor. Previous screen lines,
  // alternate-screen programs and any nonblank text after the cursor are not prompts.
  function cursorLine(term) {
    const buffer = term.buffer.active;
    if (buffer.type !== 'normal') return null;
    const row = buffer.baseY + buffer.cursorY;
    const line = buffer.getLine(row);
    if (!line || line.translateToString(true, buffer.cursorX).length > 0) return null;
    let text = line.translateToString(false, 0, buffer.cursorX);
    let previous = line;
    let number = row;
    while (previous.isWrapped && number > 0) {
      previous = buffer.getLine(--number);
      if (!previous) return null;
      text = previous.translateToString(false) + text;
      if (text.length > 16384) return null;
    }
    return text;
  }

  function reportPrompt(session, request) {
    if (sessions.get(session.generation) !== session) return;
    const complete = session.pendingRevision === session.renderedRevision && Number.isSafeInteger(session.renderedRevision);
    if (!complete && request === undefined) return;
    post('prompt-snapshot', session.generation, {
      revision: complete ? session.renderedRevision : -1,
      line: complete ? cursorLine(session.term) : null,
      ...(request === undefined ? {} : {request})
    });
  }

  function fitToPane() {
    cancelAnimationFrame(nextFrame);
    nextFrame = requestAnimationFrame(() => {
      if (!active || host.clientWidth < 40 || host.clientHeight < 40) return;
      active.fit.fit();
      post('resize', active.generation, {cols: active.term.cols, rows: active.term.rows});
      // Resize/reflow may finish after the initial output callback; re-read only the same completed output revision.
      reportPrompt(active);
    });
  }

  function select(session) {
    if (active && active !== session) {
      active.term.blur();
      active.pane.hidden = true;
    }
    active = session;
    active.pane.hidden = false;
    fitToPane();
    active.term.focus();
  }

  new ResizeObserver(fitToPane).observe(host);

  bridge.addEventListener('message', ({data: message}) => {
    if (!message || typeof message !== 'object' ||
        !Number.isSafeInteger(message.generation) || message.generation < 1) return;
    const id = message.generation;
    let session = sessions.get(id);
    if (message.type === 'session') {
      session = session || create(id);
      if (message.reset) { session.term.reset(); session.pendingRevision = session.renderedRevision = null; }
      session.running = message.running === true;
      session.term.options.disableStdin = !session.running;
      if (message.focus === true) select(session);
      else if (active === session) fitToPane();
      return;
    }
    if (!session) return;
    const {term} = session;
    if (message.type === 'select') {
      select(session);
    } else if (message.type === 'close') {
      if (active === session) active = null;
      term.dispose();
      session.pane.remove();
      sessions.delete(id);
    } else if (message.type === 'output' && typeof message.data === 'string') {
      if (message.reset) { term.reset(); session.pendingRevision = session.renderedRevision = null; }
      session.pendingRevision = message.revision;
      term.write(message.data, () => {
        if (sessions.get(id) !== session || !Number.isSafeInteger(message.revision)) return;
        session.renderedRevision = message.revision;
        reportPrompt(session);
      });
    } else if (message.type === 'prompt-check' && Number.isSafeInteger(message.request) && message.request > 0) {
      // The manager has just made this shell visible. Read its current normal cursor
      // after selection/reflow and all prior xterm writes; never emit shell input.
      requestAnimationFrame(() => {
        if (active !== session || !session.running || host.clientWidth < 40 || host.clientHeight < 40) {
          post('prompt-snapshot', id, {request: message.request, revision: -1, line: null});
          return;
        }
        term.write('', () => {
          if (active !== session || !session.running)
            post('prompt-snapshot', id, {request: message.request, revision: -1, line: null});
          else reportPrompt(session, message.request);
        });
      });
    } else if (message.type === 'clear' && active === session) {
      session.pendingRevision = session.renderedRevision = null;
      term.clear();
    } else if (message.type === 'copy' && active === session) {
      const data = term.getSelection();
      if (data) post('copy', id, {data});
    } else if (message.type === 'paste' && active === session && session.running && typeof message.data === 'string') {
      term.paste(message.data);
    } else if (message.type === 'focus' && active === session) {
      term.focus();
    }
  });
  post('ready', 0);
})();
