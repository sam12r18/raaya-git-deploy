# Android project-centered deployment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: use superpowers:executing-plans.

**Goal:** Replace the experimental standalone navigation with the approved project-centered Android application.
**Architecture:** Keep direct GitHub and verified transport infrastructure. Add a persisted project model, immutable commit selection service, server read comparison and project-centric native Activity with secure secrets.
**Tech stack:** .NET 10 Android, existing direct GitHub HTTPS, FluentFTP, SSH.NET, xUnit.
**Spec:** docs/superpowers/specs/2026-12-23-android-project-deploy.md

## Global constraints
Use existing feat/foundation-git-review branch; no main/production host modifications. No local edit/push or .env override. No credential persistence in project metadata.

## Review focus
- Noncontiguous selection and duplicate paths cannot deploy unselected contents.
- Target change invalidates prior status; unknown on network failure.
- Unmapped or protected rows never block valid rows; explicit skipped causes.
- Project identity, per-project connection binding and branch snapshots survive app restart.
- Remote identity pin and encrypted key validation; no automatic SSH trust downgrade.
- Progress and results accessible in both light/dark themes.

## Tasks
1. Add DirectProjectWorkspace.cs and tests: persist validated model, target and revisions; record fetch/pull distinction; isolate projects. Test first, run suite, implement, run suite.
2. Extend DirectDeploymentService with exact multi-commit planning and existing staging executor; test noncontiguous selection, duplicate path newest selected snapshot, removed/mapped/protected cases and no baseline advance. Preserve previous range mode. Test first and verify.
3. Add remote read comparison with bounded size and exact Git object verification; per-commit publication status, explicit unknown errors, history scoped by target identity. Test first and verify.
4. Compose encrypted per-project GitHub and SSH key/passphrase storage and route existing FTP + SFTP; support encrypted PPK/OpenSSH and strict SSH host identity. Test first and verify.
5. Native launcher project list, full project screen, menu/history/settings, files modal, direct upload/report, optional preview, responsive progress and theme. Use real service and no mock data. Build and verify.
6. Run Android core/infrastructure suites, build test APK and verify signature; review diff, update branch using verified head, not main. Ship only after gates; real phone/host verification remains user acceptance.

## Implementation checkpoint
- Project model and immutable fetch/pull snapshot metadata persisted; direct GitHub API by design, not a local editable Git working tree. Actual selected blobs are retrieved at transfer time from immutable commit object IDs.
- Noncontiguous selection, protected/unmapped skipping, all-skipped history, read-only remote comparison, target-scoped evidence, and selected commit IDs recorded.
- New native launcher with saved projects, Git commands, select commits, per-commit details, direct upload and 10-second dismissible notice, settings, three themes and history. Recent ten file counts loaded up front, older commits on demand.
- FTP/FTPS uses established certificate policy; SFTP uses encrypted platform secrets, PPK/OpenSSH parser and explicitly verified SHA256 host fingerprint. Never silently accept changed server host key.
- Local tests: 102 Android core cases; 70 portable infrastructure cases (Windows-only credential storage suite excluded); ARM64 Android test APK 1.0.1/code 2 built and APK signature/CRC/launcher verified. Device and real FTP/FTPS/SFTP interoperability including encrypted PPK still require acceptance testing. No user host or Git repository was modified by tests.
- Remaining professional-hardening: OS-resumable jobs, deeper Git history pagination beyond recent 30, native visual verification on actual device, platform-specific SSH first-use confirmation UX. These are not represented as working in this checkpoint.
