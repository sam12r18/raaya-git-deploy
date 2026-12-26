# Embedded Windows code editor
Reviewed Monaco (MIT, VS Code-like, web-worker and bundle setup), CodeMirror 6 (MIT, modular packages require a bundle), and Ace (BSD-3-Clause, official prebuilt browser editor). Monaco is now the preferred offline editor because WebView2 is already installed/packaged for the terminal; the prebuilt Ace files remain the fallback when the optional Monaco build is unavailable. Neither engine needs npm or network access at runtime.

Official sources: https://github.com/microsoft/monaco-editor , https://codemirror.net/docs/guide/ , https://github.com/ajaxorg/ace-builds , https://ace.c9.io/ , https://learn.microsoft.com/microsoft-edge/webview2/concepts/working-with-local-content .

Vendored from npm ace-builds@1.43.3 (BSD-3-Clause), whose package tarball has SHA-256 0b26776115c3fc4f45dc09487fbfecb9f105f673136894d1c8e659db7d089b96 and registry integrity sha512-MCl9rALmXwIty/4Qboijo/yNysx1r6hBTzG+6n/TiOm5LFhZpEvEIcIITPFiEOEFDfgBOEmxu+a4f54LEFM6Sg==. The subset includes the licensed upstream files unmodified. Keep the upstream LICENSE in the distributed assets. Update intentionally by reviewing the pinned npm release and regenerating the same subset. Runtime does not fetch packages, access CDN or send code off-device.

History starts immutable; the explicit working-copy action opens the current tracked regular file (not historical content). Deleted history, binary, special-file, unknown or over-limit snapshots remain read-only/unavailable. Save verifies branch, HEAD, repository-relative path, tracked regular index identity and original bytes; preserves UTF-8 BOM and uniform LF/CRLF and refuses mixed/unsupported encoding. No staging, commit, push or upload. Project Files can use the internal editor directly for an explicitly selected and verified local file; external VS Code remains available. The editor always opens the current LocalCodeDocument rather than replaying a historical snapshot. A native closing prompt offers Save and close, Discard and close, or Keep editing, with the same disk/identity checks for every save.

Limitations: 256 KiB UTF-8, no mixed line endings, no project-wide language server, no user-installed remote extensions. This is a standalone editor, not a way to rewrite commits. Windows build and native runtime validation are required. The offline HTML/JS smoke test was run with Chromium.


## Advanced editor workbench
The local Ace toolbar now provides real find/replace (regular expression, case/word options), go-to-line, line wrapping, indentation width, whitespace display, code folding, zoom, light/dark theme, undo/redo, and local Ctrl+Space word/keyword completion (no language server or network). The quick outline is a bounded textual declaration index, explicitly not semantic analysis. Status shows file, syntax language, line/column, selection, text size, and saved/unsaved state. Ctrl+S or the embedded Save button sends only a literal save action from the exact packaged WebView origin; the native host reads and validates the editor buffer itself, freezes editing during saving, and updates the saved baseline only after the actual local write succeeds. No paths, source content or arbitrary commands are accepted through the message bridge. Native Save remains available as a fallback. Historical snapshots remain read-only including replace and keyboard operations.

The single additional upstream asset ext-language_tools.js is copied unmodified from the same verified ace-builds@1.43.3 archive and its SHA-256 is listed in the vendor manifest. Runtime remains fully offline. Optional browser regression: run python scripts/test-advanced-code-editor-browser.py with Playwright and a local Chromium executable (CHROMIUM_EXECUTABLE environment variable). Native Windows WebView2 build and on-device testing are still required.


## Offline Monaco upgrade (Windows)

The preferred editor is [Monaco 0.55.1](https://github.com/microsoft/monaco-editor), the web editor generated from VS Code source (MIT). This is the editor engine, **not** the full VS Code extension host. It provides minimap, bracket guides/colorization, folding, command palette, find/replace, outline, local language features, and a TypeScript/JavaScript worker that can suggest symbols in the open document. CSS/HTML/JSON workers are local; PHP and other basic languages get syntax highlighting, not a PHP language server or project-wide IntelliSense.

The build uses `tools/monaco-editor/package-lock.json` (Monaco 0.55.1, esbuild 0.28.2, and security-pinned DOMPurify 3.5.2). The official Monaco tarball integrity is sha512-jz4x+TJNFHwHtwuV9vA9rMujcZRb0CEilTEwG2rRSpe/A7Jdkuj8xPKttCgOh+v/lkHy7HsZ64oj+q3xoAFl9A==. The DOMPurify override removes the known XSS advisories in Monaco's original dependency pin; npm audit reported zero advisories on the locked dependency tree at verification. The upstream MIT license, third-party notices, and dependency licenses are copied into generated output. `dotnet build` and `dotnet publish` automatically try the locked npm dependencies at **build time** only, reusing already-installed exact versions. Generated artifacts are copied into `Assets/CodeEditor/monaco` beside the app; no npm or CDN is required at runtime. The builder emits a SHA-256 manifest checked for Release build and publish in CI. If Node/npm or dependency downloads are unavailable, the native editor explicitly displays **Ace fallback (Monaco unavailable)**, using the existing bundled offline editor. To restore Monaco after a network failure:

```powershell
cd tools/monaco-editor
npm ci --ignore-scripts --no-audit --no-fund
cd ../..
dotnet build src/RaayaGitDeploy.App/RaayaGitDeploy.App.csproj -c Release -p:Platform=x64
```

A clean build with `-p:EnableMonacoEditor=false` can intentionally omit Monaco. The generated editor is not sent to Git as a multi-megabyte binary; Windows CI requires and verifies the files. Build output is around 14 MB for Monaco and its five dedicated same-origin workers.

The native window permits only the active exact bundled page URL and literal save messages. An additional WebView2 document request filter rejects non-local resources, including dedicated worker requests; both editors disallow network connections through CSP. Monaco uses a separate strict CSP permitting only same-origin local scripts, styles, fonts and workers. JSON schema retrieval is disabled. Engine selection and fallback occur before any file text is passed to the renderer; there is never a fallback that silently discards an edited buffer. Each window is fixed to its selected file, keeps history read-only, and preserves existing verified local working-copy guards, size limit, save/close confirmation and no stage/commit/push/host side effects.

For isolated browser verification after the package install, build into the test asset directory and run both existing Ace and new Monaco smokes:

```text
node tools/monaco-editor/build.mjs src/RaayaGitDeploy.App/Assets/CodeEditor/monaco
python scripts/test-monaco-code-editor-browser.py
python scripts/test-advanced-code-editor-browser.py
```

The Chromium smoke validates real local workers, completion, read-only and busy guards, literal save message, dirty state/undo/redo, minimap, wrap, zoom/theme, responsive layout, and no external network requests. Actual Windows WebView2 runtime acceptance remains required.
