# Raaya Git Deploy — Capability Roadmap

This roadmap is intentionally **not organized as V1 / V2 / V3**.

Raaya Git Deploy is a public project and may evolve through maintainer work, contributor pull requests, new use cases, and validated user needs.

Release numbers describe software builds. They do not permanently reserve capabilities for arbitrary product versions.

---

## Windows workspace polish — 2026-12-25

- Commit row publication evidence sits beside its subject in one row. Previously verified Published retains green while explicitly marked stale when the comparison is invalidated or HEAD-dependent evidence no longer matches; Unknown and stale negative/partial evidence are not treated as published. Read-only host recheck and existing destination/identity safeguards remain.
- The Changed paths inspector supports adaptive, selectable and optionally wrapped diff text and a bounded full-file text preview from the exact selected history commit (first-parent version for a deletion); no working tree fallback, executable launch, checkout or host transfer. Binary/oversize/unsupported text explains why preview is unavailable. Multi-commit origins stay explicit.
- Application-wide device-local Appearance (Light, Dark, Follow Windows) and wide-sidebar preference are separate from project settings and contain no repository/destination credentials. Explicit Save or restore-defaults selection. The duplicate Review changes and Deploy to host sidebar entries are replaced by contextual Local changes / deployment baseline and Queue options → Open queue / monitor. Existing staging/commit, manual paths, Dry Run, review, sensitive-file confirmation, progress, stop, retry and transfer history remain in the contextual surfaces; deployment safety and full-file checked-out HEAD upload behavior are unchanged.
- Source/structural checks and temporary real Git blob command smoke tests passed. Added xUnit coverage for exact commit-file preview, persisted app preferences, wide/narrow layout and publication color projection. Native Windows CI/build and end-user acceptance still required; no host/device deployment performed.

## Product North Star — Git → Host without FileZilla work

### Active Development — Highest Priority

The primary product job is to eliminate the manual workflow of pulling Git changes, finding every changed file by hand, and uploading those files one-by-one to hosting.

The normal Desktop path should become:

**Open Repository → Pull/Update → Detect deployment delta → Review commits/files → Build Deploy Queue automatically → Dry Run → Deploy → Record deployed HEAD → History**

Required behavior:

- Capture `OLD_HEAD` before Pull/Update and `NEW_HEAD` after it, then derive Added / Modified / Deleted / Renamed paths automatically.
- Track **Last Successfully Deployed Commit per repository + server profile**, so pending deployment is based on `last_deployed_head..local_head`, not merely the most recent Pull. Multiple pulls before deployment must not lose earlier pending changes.
- Show commits included in the pending range with subject, author, date/time, SHA and changed paths.
- Convert detected Git changes into Deployment Queue operations automatically; Added/Modified become uploads and Deleted/Renamed become explicit destructive operations requiring appropriate confirmation.
- Combine three queue sources without conflating them: **Git-detected changes + generated/deployment-rule outputs + explicit manual files/folders**.
- Support project deployment rules/presets for generated outputs such as `public/build/**` so build artifacts can accompany source changes even when they are not represented directly by the pulled Git delta.
- Dry Run must show the exact target profile, remote root, upload/create/delete/rename plan and warnings before execution.
- Successful deployment records repository, branch, from/to SHA, target server profile, item results and timestamp. Failed or partial deployment must never advance the successful deployed HEAD incorrectly.
- Desktop may execute Git and FTP/FTPS/SFTP locally; secrets stay in the Desktop/agent credential boundary and never enter shared deployment/history models.

### Standalone Android (owner decision 2026-12-23)

- Android single active GitHub account (owner decision 2026-12-24): one centralized account screen verifies PAT via fixed-origin GET /user before storage, stable numeric identity pointer and per-account Keystore protected token. Project metadata binds to identity ID, not token; legacy projects remain readable but require explicit link, no automatic copying/exposure/deletion of legacy secrets; changing account requires explicit disconnect and project re-link, changed identity/repo/branch invalidates stale Git/publication evidence. Searchable repository catalog and branch selector, normalized owner/repo or exact HTTPS github.com clone URL, server-verified repo and branch before saving. Direct official fine-grained PAT creation link opens browser with contents:read; user chooses repositories; one account only, additional accounts and vault sync remain future. Native RTL manifest enabled, compact icon/menu and account/project sections refined; no Windows/host or deployment policy changes. 140 Core tests and Release ARM64 AAB/universal APK 1.0.9/build10 succeeded; launcher JNI artifact regression passes, same signer and archive valid. Actual new UI/account acceptance remains pending.

- Android startup JNI regression (2026-12-24): owner Android 13 HONOR device confirmed 1.0.5 launches and 1.0.6/1.0.7 close at startup; device log confirmed `java.lang.UnsatisfiedLinkError` at `DirectProjectsActivity.n_onCreate`, before managed OnCreate. APK artifact comparison found 606 JNI exports in 1.0.5 vs one in the newer libraries; launcher Java wrapper declared the native method without runtime registration or matching export. Explicitly disabled .NET 10 marshal-method optimization for this app and clean-built 1.0.8 from the polished source. New APK uses dynamic Runtime.register with exact OnCreate signature; artifact regression check passes 1.0.5/1.0.8 and rejects 1.0.6/1.0.7. 127 Core tests, release build, ZIP integrity and same test signer verified; physical execution of 1.0.8 remains pending. No credential/storage/API/transport changes.

- Native Android UI polish aligned with the approved HTML prototype (2026-12-24): light/dark palette, compact branded header and project cards/search, meaningful empty states, chronological commit rail, selected cards, separated settings tabs and form sections, theme-aware dialogs and a bottom-aligned menu. Bundled unmodified Vazirmatn Regular/SemiBold (SIL OFL; system fallback). Invalid project fields identify the field, errors are shown in Persian, and failed form saves preserve entered data; no changes to credential storage or transport authorization. 127 Android Core tests passed (5 new field-error tests failed before the patch; all 6 new cases pass). Native ARM64 Release AAB and bundletool universal test APK 1.0.6/build 7 built and signature/archive/font assets verified with the previous test key. Real-device visual/launch and host acceptance remain pending; no claim that emulator screenshots are native results.

Android now targets independent GitHub → FTP/FTPS deployment, even when the desktop is off. See [ADR 0006](adr/0006-standalone-android-deployment.md).

- Direct GitHub HTTPS read-only repository, branch, pinned commit history and changed-file review; no mandatory companion service.
- Store GitHub tokens and FTP/FTPS secrets in separate Android Keystore-protected stores.
- Added server profile management, separate protected FTP/FTPS passwords, folder mappings and read-only connection test using the shared transport and FTPS validation. Native/device acceptance pending.
- Added immutable ancestor→HEAD range, complete-tree checks, Git blob SHA/size verification, private staging before first upload, explicit mapped selection/overwrite confirmation, per-item results and direct history baseline only after complete range success. Limits: 20 MiB/blob, 150 MiB/batch, 500 uploads/2000 preview rows; no remote deletes, symlinks/submodules/executable mode or LFS publishing. Android device and real host acceptance pending. No automatic deletes or premature advancement of the successful baseline.
- Existing experimental Mobile Companion remains separate and unchanged in its underlying authorization contracts.

### Encrypted project vault sync (owner decision 2026-12-24)

- Optional RaayaHub sign-in on Windows and Android; end-to-end encrypted vault, no server-side access to project passwords or tokens.
- Client-only unlock and offline recovery, independent account authentication, device revocation, conflict-safe encrypted snapshots and explicit credential migration.
- Proposed only; no credential transfer or server API has been enabled. See [encrypted vault sync design](superpowers/specs/2026-12-24-encrypted-project-vault-sync-fa.md). The existing Project Workspace remains unchanged.

---

## Current acceptance recovery — 2026-12-01

The acceptance recovery cycle targets the user's observed Windows defects, not commit counts. UTF-8 Git process decoding, Desktop FTP/FTPS routing, protected FTP credentials and draft connection testing, read-only branch history, adaptive workbench panes, and a native ConPTY process adapter are implemented on the foundation branch. Android platform host has been aligned with its actual API/session interfaces and can render agent-authorized repository/profile/history responses.

Verification remains separate from implementation: Git CLI UTF-8 and branch-history scenarios passed in an isolated local Git repository. The .NET SDK, Android workload, Windows runtime, and live hosting credentials are not available in the development container; CI is unavailable. The new Windows and Android builds, automated .NET regression suites, live cPanel transfer, and full native terminal interaction are **UNTESTED**. See [acceptance recovery checkpoint](superpowers/plans/2026-12-01-workbench-acceptance-recovery.md). A full VT screen emulator and Android agent-provided file selection remain active work.

---

## Status Labels

### Core Baseline

Fundamental to the product and architecture.

### Active Development

Currently being implemented.

### Extension Candidate

Aligned with the product, but not necessarily scheduled.

### Experimental

Requires validation before becoming part of the stable product contract.

---

## Git & Repository

### Core Baseline

- Repository selection
- Branch and HEAD display
- Working Tree Changes
- Changes Since Commit/Branch
- Added / Modified / Deleted / Renamed / Untracked
- Machine-readable Git parsing
- File-level selection
- File-level review state

### Active Development

- Pull/Update orchestration with before/after HEAD capture and machine-readable delta detection
- Pending deployment range from the last successful deployed HEAD to current local HEAD
- IDE-style commit browser: repository/branch hierarchy, commit subject, author, author date/time, changed paths and commit diff in a dense master/detail workspace
- Commit metadata columns and filtering comparable to modern IDE Git-log workflows

### Extension Candidates

- Commit graph
- Patch/hunk selection
- Partial staging
- Git stash helpers
- Pull request comparison
- Remote tracking status
- GitHub/GitLab/Bitbucket integration

---

## Review Experience

### Core Baseline

- Diff viewer
- Approved / Excluded / Unreviewed states
- Independent deploy-selection state
- Clear changed-file summary
- Review warnings before deployment

### Extension Candidates

- AI-generated change summaries
- Risk flags
- Review notes/comments
- Session persistence
- Compare previous review sessions
- Large-change review workflows

---

## Terminal & Commands

### Core Baseline

- Integrated ConPTY terminal
- Repository-aware working directory
- PowerShell command execution
- Saved commands

### Active Development

- Replace the current output-plus-command-box surface with an IDE-grade interactive terminal experience
- Native prompt/input behavior, ANSI/VT rendering, selection/copy/paste, scrolling, keyboard shortcuts and resize propagation
- Keep repository-aware working directory and explicit process lifecycle

### Extension Candidates

- Multiple terminal tabs
- Command history UI
- Command groups
- Pre-deploy validation commands
- Conditional pipelines
- Post-deploy checks
- Per-repository command presets

---

## Deployment Planning

### Core Baseline

- Select changed files
- Add File
- Add Folder
- Deployment Queue
- Local → Remote mapping
- Multiple server profiles
- Dry Run

### Active Development

- Auto-populate Deployment Queue from pending Git delta
- Persist last successfully deployed HEAD per repository/server profile
- Merge Git-detected, generated/rule-based and manual queue sources with clear provenance
- Per-project deployment rules and generated build-output presets

### Extension Candidates

- Include/exclude patterns
- Mapping templates
- Remote existence comparison
- Content hash comparison

---

## Deployment Transports

### Core Baseline

- SFTP/SSH
- Password authentication
- SSH key authentication
- SSH host-key verification

### Active Development

- FTP transport for cPanel/shared-hosting deployment
- FTPS support where the hosting provider exposes TLS
- Server profile protocol selector so SFTP/SSH and FTP/FTPS share deployment planning/history contracts while transport-specific fields remain isolated
- Connection testing and actionable protocol-specific errors

### Extension Candidates

- SCP
- Hosting-panel APIs
- Custom transport integrations

New transports should implement the transport contract without leaking transport-specific behavior into the deployment domain.

---

## Deployment Safety

### Core Baseline

- Explicit remote-delete confirmation
- Upload-before-delete
- Block delete phase when required uploads fail
- Remote Root containment
- Structured logs
- Cancellation

### Active Development

- Never advance Last Successfully Deployed Commit on failed or incomplete deployment
- Make destructive operations generated from Git delete/rename explicit in Dry Run and confirmation

### Extension Candidates

- Remote backup before overwrite
- Rollback strategy
- Deployment verification
- Atomic deployment strategies where server capabilities allow
- Automatic retry policies

---

## Deployment History

### Core Baseline

- Deployment result log
- Deployment Snapshot model
- Repository / branch / HEAD context
- Per-item result

### Active Development

- Changes Since Last Deploy
- Server-profile-specific last successful deployed HEAD
- Record from/to SHA with deployment result and item outcomes

### Extension Candidates

- Compare deployments
- Restore previous deployment selection
- Server-specific deployment timelines
- Audit export

---

## UX / Desktop

### Core Baseline

- WinUI 3
- Dark-first developer-oriented UI
- Dense information layout
- Main repository workspace
- Changes / Queue / History / Servers / Commands navigation

### Active Development

Manual Windows acceptance on 2026-09-22 confirmed the application shell, repository context, commit diff surface and repository-aware terminal can render on a real Windows desktop. The following usability work is now part of the active workbench flow rather than deferred cosmetic polish:

- Make Pull/Update → pending deployment → Review → Dry Run → Deploy the dominant workbench path instead of making the user behave like a manual FTP client
- Fix clipped/truncated navigation labels and establish a resizable minimum-width navigation rail
- Improve visual hierarchy between repository header, navigation and active workspace
- Use resizable split panes for master/detail views instead of large fixed empty regions
- Add meaningful empty states for clean working trees, empty deployment queues and deployment history
- Prevent stale deployment failure/dry-run messages from appearing as the primary empty state
- Improve commit browser density and alignment using IDE-style metadata columns
- Make long diffs/logs readable with appropriate scrolling and monospace presentation
- Improve form density/alignment in Commands and Servers; avoid oversized unused list panes when empty
- Add disabled/busy/loading/error states to actions whose prerequisites are missing
- Preserve component-based views so these improvements do not turn the workspace into one monolithic XAML file
- Track RTL/Persian support without allowing it to block the main workbench flow

### Extension Candidates

- Theme customization
- Multiple repository workspaces
- Keyboard-first command palette
- Layout persistence
- Advanced accessibility options

---

## Contribution Policy for Roadmap Items

An Extension Candidate may move into Active Development when:

- a maintainer decides to implement it,
- a contributor proposes a sound design,
- a real user need validates the capability,
- it does not violate the core product direction.

Large changes should start with an issue/discussion and, when architectural, an ADR.

The roadmap is expected to evolve.
