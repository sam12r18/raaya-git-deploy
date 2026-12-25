# Integrated desktop terminal

The desktop terminal runs PowerShell via the existing Windows ConPTY session. Its view is an actual terminal emulator (xterm.js), not a line-by-line command form. The prompt accepts input directly; keyboard arrows, tab completion, history, Ctrl+C, ANSI colors, cursor movement and full-screen VT applications are handled by PowerShell/ConPTY and xterm. Output has a 10,000-line scrollback. The renderer measures rows and columns when the pane is resized.

Opening Terminal starts PowerShell in the selected repository if no tab exists. New terminal creates another independent tab using the currently selected repository without stopping any other process. Tabs retain their own PowerShell process, original repository, screen and scrollback; changing projects does not silently stop them. Stop applies to the selected terminal. Close asks for confirmation only for the running terminal being closed. Up to twelve tabs can be opened; closing the app disposes all sessions. Ctrl+C copies selected terminal text if selection exists, otherwise it interrupts; Ctrl+Shift+C copies, Ctrl+V pastes, and the toolbar provides copy/paste/clear. Pasting supports the emulator's bracketed-paste mode. Enter text only if you intend PowerShell to execute it.

## Saved commands

The terminal toolbar's **New command** opens the existing Saved commands manager; the adjacent **Run saved command…** dropdown lists the current project's saved commands plus global commands from the same device-local library. Committing a choice (click, tap or Enter in the dropdown) directly runs it; simply opening the menu, moving through items, loading or binding does not. The exact command is shown in each choice and its tooltip. Edit/delete/save in the manager; no second command database or automatic execution. The manager's Run button also uses the current live integrated terminal (save any edits first). A blank working-directory override or `.` uses the selected project root; relative subdirectories resolve within that project, never the application's working directory. An explicit absolute override is still supported. In all cases PowerShell must already be in the resulting directory; the app never changes directory or accepts relative escapes. Commands and their names are unencrypted local text: do not store passwords or access tokens.

New commands are project-specific by default, using the canonical local repository path as their identity (not the editable display name). Choose **Global command** explicitly to make a command available in all projects. Old unscoped entries remain global to preserve prior behavior. The list and terminal dropdown show only the selected project's commands and global entries, clear stale choices on project switches, and recheck scope before sending any text. Nothing runs just by switching projects. No project must be opened to manage a global command; creating a project command requires an open repository.

Run requires an explicitly selected command, a matching live PowerShell tab, Shell rather than Test output, a fresh prompt in the command's required directory, and explicit user selection in the committed dropdown (or the manager's Run button). The normal no-profile PowerShell prompt has a per-session RD identifier and increasing serial; recognition uses the actual rendered xterm cursor line after its VT output write completes, not the simplified text transcript. Output revisions reject stale renderer replies after input or another command; the marker rejects old prompt output. Device-status reports do not count as typed partial input. When Run is clicked from the command manager the app first reveals the same selected shell, requests one bounded read-only cursor snapshot after reflow and pending renderer writes, and then rechecks the exact prompt, command and project. A busy, partial, missing or replaced prompt remains blocked: no command is queued for later. After typing partial input, clear it and press Enter or interrupt, then wait for a new prompt. Renderer reload/clear invalidates earlier prompt evidence. For commands without an override, return to the project's root directory if you have changed directories. With an override, navigate to that exact directory manually; the app never changes directories on your behalf. Only single-line commands without control characters are sent; existing multiline commands remain editable but cannot be sent by this shortcut. No command runs on selection, save or navigation. This is a conservative usability guard, not a security sandbox: commands execute with your own PowerShell privileges and a customized or replaced prompt disables shortcuts.

Windows acceptance: create an innocuous saved command such as `Get-Location`; verify both entry points use the same library. Open the dropdown, navigate with arrows and cancel to verify nothing executes; select a saved command and check the same terminal receives it exactly once. Repeat the same choice. Verify the close icon is inside each tab boundary and only closes its own tab. Open another project's terminal and verify Run is disabled with the original project selected; test partial input, nested prompt, changed directory, Test output, stopped session and a multiline saved command. No deployment/server connection is needed.

The renderer is bundled under `Assets/Terminal` (xterm.js 5.5.0 and addon-fit 0.10.0, MIT licenses included), and uses a WebView2 local virtual origin. Microsoft Edge WebView2 Runtime must be installed. No CDN, remote navigation or external terminal web resource is permitted. Shell output is only serialized as JSON data, not executable scripts. OSC 52 clipboard access from shell output is disabled. Renderer messages are restricted to the bundled page, current terminal generation and bounded input/resize values.

Verification:
- .NET TerminalViewModel tests check raw VT delivery, bounding, session switch and existing lifecycle.
- Browser renderer smoke: `python -m pip install playwright`, install a local Chromium or `python -m playwright install chromium`, then `python tests/terminal-renderer/smoke.py`. Optionally set `CHROMIUM_PATH` to an installed executable. This runs the actual bundled renderer in Chromium with a mocked host bridge, tests direct typing, Enter, arrows, interrupt, clipboard paste, ANSI colors, alternate screen restore, measured resize, and disabled input after stop.
- Windows acceptance: build WinUI, open a real local project, open Terminal, run `Get-Location` and `git status`, test history, Tab, Ctrl+C on an interruptible command, paste, resize, stop/restart, and switch project. No deployment/server connection is needed.


## If the embedded terminal fails to open

Error `0x8007007E` can indicate a missing WebView2 loader or native dependency, not a bad Git configuration. An embedded renderer initialization error differs from a PowerShell/ConPTY start error. Finish active work, close every running Raaya Git Deploy instance, and publish the complete x64 application from an independent PowerShell window (not its embedded terminal; a running application locks its DLLs and causes MSB3027/MSB3021). Do not copy only its EXE:

```powershell
dotnet publish src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj -c Release -r win-x64 -p:Platform=x64 -o .\publish-win-x64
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
