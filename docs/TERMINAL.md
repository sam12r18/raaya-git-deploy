# Integrated desktop terminal

The desktop terminal runs PowerShell via the existing Windows ConPTY session. Its view is an actual terminal emulator (xterm.js), not a line-by-line command form. The prompt accepts input directly; keyboard arrows, tab completion, history, Ctrl+C, ANSI colors, cursor movement and full-screen VT applications are handled by PowerShell/ConPTY and xterm. Output has a 10,000-line scrollback. The renderer measures rows and columns when the pane is resized.

Opening Terminal starts PowerShell in the selected repository. New session asks before stopping a running shell. Stop ends the session; switching repositories also stops the prior shell. Ctrl+C copies selected terminal text if selection exists, otherwise it interrupts; Ctrl+Shift+C copies, Ctrl+V pastes, and the toolbar provides copy/paste/clear. Pasting supports the emulator's bracketed-paste mode. Enter text only if you intend PowerShell to execute it.

The renderer is bundled under `Assets/Terminal` (xterm.js 5.5.0 and addon-fit 0.10.0, MIT licenses included), and uses a WebView2 local virtual origin. Microsoft Edge WebView2 Runtime must be installed. No CDN, remote navigation or external terminal web resource is permitted. Shell output is only serialized as JSON data, not executable scripts. OSC 52 clipboard access from shell output is disabled. Renderer messages are restricted to the bundled page, current terminal generation and bounded input/resize values.

Verification:
- .NET TerminalViewModel tests check raw VT delivery, bounding, session switch and existing lifecycle.
- Browser renderer smoke: `python -m pip install playwright`, install a local Chromium or `python -m playwright install chromium`, then `python tests/terminal-renderer/smoke.py`. Optionally set `CHROMIUM_PATH` to an installed executable. This runs the actual bundled renderer in Chromium with a mocked host bridge, tests direct typing, Enter, arrows, interrupt, clipboard paste, ANSI colors, alternate screen restore, measured resize, and disabled input after stop.
- Windows acceptance: build WinUI, open a real local project, open Terminal, run `Get-Location` and `git status`, test history, Tab, Ctrl+C on an interruptible command, paste, resize, stop/restart, and switch project. No deployment/server connection is needed.
