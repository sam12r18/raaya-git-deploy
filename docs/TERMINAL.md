# Integrated desktop terminal

The desktop terminal runs PowerShell via the existing Windows ConPTY session. Its view is an actual terminal emulator (xterm.js), not a line-by-line command form. The prompt accepts input directly; keyboard arrows, tab completion, history, Ctrl+C, ANSI colors, cursor movement and full-screen VT applications are handled by PowerShell/ConPTY and xterm. Output has a 10,000-line scrollback. The renderer measures rows and columns when the pane is resized.

Opening Terminal starts PowerShell in the selected repository if no tab exists. New terminal creates another independent tab using the currently selected repository without stopping any other process. Tabs retain their own PowerShell process, original repository, screen and scrollback; changing projects does not silently stop them. Stop applies to the selected terminal. Close asks for confirmation only for the running terminal being closed. Up to twelve tabs can be opened; closing the app disposes all sessions. Ctrl+C copies selected terminal text if selection exists, otherwise it interrupts; Ctrl+Shift+C copies, Ctrl+V pastes, and the toolbar provides copy/paste/clear. Pasting supports the emulator's bracketed-paste mode. Enter text only if you intend PowerShell to execute it.

The renderer is bundled under `Assets/Terminal` (xterm.js 5.5.0 and addon-fit 0.10.0, MIT licenses included), and uses a WebView2 local virtual origin. Microsoft Edge WebView2 Runtime must be installed. No CDN, remote navigation or external terminal web resource is permitted. Shell output is only serialized as JSON data, not executable scripts. OSC 52 clipboard access from shell output is disabled. Renderer messages are restricted to the bundled page, current terminal generation and bounded input/resize values.

Verification:
- .NET TerminalViewModel tests check raw VT delivery, bounding, session switch and existing lifecycle.
- Browser renderer smoke: `python -m pip install playwright`, install a local Chromium or `python -m playwright install chromium`, then `python tests/terminal-renderer/smoke.py`. Optionally set `CHROMIUM_PATH` to an installed executable. This runs the actual bundled renderer in Chromium with a mocked host bridge, tests direct typing, Enter, arrows, interrupt, clipboard paste, ANSI colors, alternate screen restore, measured resize, and disabled input after stop.
- Windows acceptance: build WinUI, open a real local project, open Terminal, run `Get-Location` and `git status`, test history, Tab, Ctrl+C on an interruptible command, paste, resize, stop/restart, and switch project. No deployment/server connection is needed.


## If the embedded terminal fails to open

Error `0x8007007E` can indicate a missing WebView2 loader or native dependency, not a bad Git configuration. An embedded renderer initialization error differs from a PowerShell/ConPTY start error. Rebuild and publish the complete x64 application (do not copy only its EXE):

```powershell
dotnet publish src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj -c Release -r win-x64 -o .\publish-win-x64
Test-Path .\publish-win-x64\WebView2Loader.dll
Test-Path .\publish-win-x64\Assets\Terminal\index.html
& .\publish-win-x64\RaayaGitDeploy.App.exe
```

Check whether the Evergreen WebView2 Runtime is registered using Microsoft's documented EdgeUpdate client registry ID:

```powershell
$wv2 = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
Get-ItemProperty "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$wv2" -Name pv -ErrorAction SilentlyContinue
Get-ItemProperty "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$wv2" -Name pv -ErrorAction SilentlyContinue
```

If no version (or 0.0.0.0) is registered, install the Evergreen Runtime from Microsoft's official distribution page: https://developer.microsoft.com/microsoft-edge/webview2/. The external PowerShell button opens a separate shell in the selected repo; it is not an embedded session and doesn't indicate the integrated renderer is working.
