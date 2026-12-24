# Commit-aware test rules implementation plan

**Goal:** Add safe, explicitly approved local test execution to the existing Windows project workspace without redesigning it.

**Architecture:** Structured runner rules and pure validation/preview in Infrastructure; catalog persists scoped rules/evidence; managed subprocess runner captures actual exit and streams output; WinUI connects selected Git context, confirmation, project settings and Terminal test output.

**Tech Stack:** .NET 10, WinUI 3, existing Git service, JSON catalog and xUnit.

**Spec:** `docs/superpowers/specs/2026-12-24-commit-test-rules-design.md`

## Global constraints
No host access, no arbitrary command shell, no git checkout/change or automatic test execution, current project workspace retained. Only current clean HEAD may be described as tested; selected ancestors are context. Laravel requires isolated SQLite memory and explicit testing configuration.

## Review focus
- Wrong/nested path, symlink, invalid or potentially injected suffix/argument: refuse before execution.
- Unreachable commit/dirty tree/changed HEAD: block or unverified, never Passed.
- Cached Laravel production config, conflicting .env.testing or PHPUnit values: refuse before process starts.
- Missing/no targeted files: no silent full-suite run; offer previewed full rule.
- Non-zero exit/cancellation/execution error: honest result, no retained stdout, project-specific summary.

## Tasks
- [ ] Model `ProjectTestRule`, `TestRunPlan`, `TestRunRecord`, validate rule paths and build argv; focused tests for candidate dedup/skip, explicit full, unsafe inputs and Laravel guard. Validate actual Git context in TestRunService before and after; use controlled environment and process with redirected stdout/stderr, cancellation and timeout. Test fake executor and actual simple runner against synthetic temp project.
- [ ] Catalog records rules/preferences and bounded exact results; test cross-project isolation, target persistence and no result for other HEAD/selection.
- [ ] Add WinUI Run tests button, test rule editor, preview confirmation and Terminal Test output. Avoid changing commit layout. Add result status and stop; persist only structured evidence. Recheck context before starting; use existing mutation guard.
- [ ] Execute focused Linux tests and native Windows/Android CI, inspect XAML/handlers, verify exact branch blobs. Document usage and manual Windows verification.
