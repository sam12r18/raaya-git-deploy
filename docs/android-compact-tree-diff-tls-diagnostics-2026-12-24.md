# Android 1.0.16 — compact commit tree, Git diff and FTPS diagnostics

- Compact folder/file rows, smaller type and expand/collapse icons, indentation guides. The per-commit file browser opens a read-only diff with the exact repository and immutable commit SHA; upload selection remains independent.
- Uses the GitHub commit-file patch on demand, case-sensitive paths, bounded response/pagination and presentation limits. Unavailable/binary/truncated patches are explicitly identified; no invented changes, no persisted patch.
- FTPS publication comparison and saved-host connection testing expose typed certificate or handshake failure information; unresolved files remain Unknown, excluded files remain excluded. TLS trust/pinning and transfer authorization are unchanged.
- Verification: Android Core 226 passing tests; actual certificate trust and diagnostic source 16 passing tests in an isolated xUnit runner. Release ARM64 build succeeded; APK archive, signature, launch binding and compact profile verified. No physical phone/real-host test or deployment performed for this version.
- Package ir.raaya.gitdeploy.test, version 1.0.16, code 17, arm64-v8a, 8,199,440 bytes.
- SHA-256: 18e6a9cf7645f8d50f00c761d0a4b45954faadc927d7266f8f8a51a80d82f2ad
- Same debug signing certificate as the prior test build. Install as an update on the same Android app, without clearing data.
