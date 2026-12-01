# Workbench acceptance recovery — 2026-12-01

Branch: feat/foundation-git-review. Starting SHA: 1257ef3e.
Parallel branch feat/git-host-auto-deploy retained at 89782051.

## Implemented code slices
- 6ca57cc: Git process UTF-8 output/error decoding, Git UTF-8 log configuration, real Git fixture for Persian metadata and diff.
- 30007c7: FTP/FTPS router registered in Desktop, current-user DPAPI credential store, password input and transient draft test, host validation and selection refresh.
- 68868ab: align Android Activity with actual companion API/lifecycle signatures and view names; HTTPS session restore, authorized repository/profile/history rendering and INTERNET permission. No raw transport credential.
- 628d629: branch/ref discovery and read-only history loading, responsive master/detail, navigation sizing and metadata readability.
- 2fc96b5: native Windows ConPTY process adapter, basic bounded UTF-8 transcript, raw line submission, resize and interruption path; full VT emulator not implemented.
- 040e367: preserve queue delete/rename intent from actual UI, keep selected server, show reviewed Dry Run summary, warn for plain FTP, add regression coverage.

## Evidence
- Local isolated Git CLI scenario: Persian author, subject, filename and diff with a conflicting non-UTF-8 repository logOutputEncoding config — PASS for CLI behavior only.
- Local isolated Git CLI scenario: browse a second branch's commit history by resolved SHA without checkout — PASS for CLI behavior only.
- Earlier user's baseline .NET tests: 214 passed at the previously tested version, not at this HEAD.
- Development container has no dotnet executable or Windows/Android runtime. Direct GitHub clone is unavailable in this container; GitHub API source reads/writes work. CI is unavailable per maintainer. New C# tests, Windows build, Android build and UI acceptance remain UNTESTED/BLOCKED, not PASS.
- No remote server login, file upload or deletion was executed.

## Acceptance order
1. Windows restore/build and all test projects.
2. Run Windows app; verify Persian Git log/diff, resize, branch browser.
3. Create a test FTPS profile, verify draft connection and saved password across restart.
4. Test native ConPTY start/input/output/interrupt/resize/stop on Windows.
5. Deploy a harmless file to a sandbox remote directory; validate Dry Run target, queue, result/history, then explicit rename/delete.
6. Build signed Android APK, install and test HTTPS agent sign-in, repository/profile selection, history, sign-out and process restart.

## Remaining
- End-to-end Git pull to last deployed HEAD and generated-output workflow must be validated and wired where still incomplete.
- Full VT emulator (colors, cursor-addressed apps, alternate screen, native keystroke handling) and real resizable splitter interaction are not complete.
- Android deployment actions stay disabled until a controlled agent provides authorized file selection and reviewed preview. Agent service and device acceptance are not verified.
- Parallel branch is divergent; reconcile overlapping ServiceRegistration and RepositoryWorkspacePage XAML/code-behind on any later integration. No force-push or merge performed.
