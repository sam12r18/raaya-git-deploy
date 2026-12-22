(() => {
  'use strict';
  const bridge = window.chrome && window.chrome.webview;
  if (!bridge) return;
  const host = document.getElementById('terminal');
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
  term.open(host);
  // A shell's OSC 52 must never read or write the Windows clipboard.
  term.parser.registerOscHandler(52, () => true);
  let generation = 0;
  let running = false;
  const post = (type, fields = {}) => bridge.postMessage({type, generation, ...fields});
  term.onData(data => { if (running) post('input', {data}); });
  term.onResize(({cols, rows}) => post('resize', {cols, rows}));

  term.attachCustomKeyEventHandler(event => {
    if (event.type !== 'keydown' || !event.ctrlKey || event.altKey) return true;
    const key = event.key.toLowerCase();
    if (key === 'c' && (event.shiftKey || term.hasSelection())) {
      const data = term.getSelection();
      if (data) post('copy', {data});
      event.preventDefault();
      return false;
    }
    if (key === 'v') {
      if (running) post('paste');
      event.preventDefault();
      return false;
    }
    return true; // Ctrl+C without selection is SIGINT; normal shell shortcuts remain raw.
  });

  let nextFrame = 0;
  function fitToPane() {
    cancelAnimationFrame(nextFrame);
    nextFrame = requestAnimationFrame(() => {
      if (host.clientWidth < 40 || host.clientHeight < 40) return;
      fit.fit();
      post('resize', {cols: term.cols, rows: term.rows});
    });
  }
  new ResizeObserver(fitToPane).observe(host);

  bridge.addEventListener('message', ({data: message}) => {
    if (!message || typeof message !== 'object') return;
    if (message.type === 'session') {
      if (message.generation < generation) return;
      generation = message.generation;
      if (message.reset) term.reset();
      running = message.running === true;
      term.options.disableStdin = !running;
      if (running && message.focus === true) term.focus();
      fitToPane();
      return;
    }
    if (message.generation !== generation) return;
    if (message.type === 'output' && typeof message.data === 'string') {
      if (message.reset) term.reset();
      term.write(message.data);
    } else if (message.type === 'clear') {
      // Clear scrollback but preserve the currently running application's viewport.
      term.clear();
    } else if (message.type === 'copy') {
      const data = term.getSelection();
      if (data) post('copy', {data});
    } else if (message.type === 'paste' && running && typeof message.data === 'string') {
      term.paste(message.data); // xterm preserves bracketed-paste mode.
    } else if (message.type === 'focus') {
      term.focus();
    }
  });
  fitToPane();
  post('ready');
})();
