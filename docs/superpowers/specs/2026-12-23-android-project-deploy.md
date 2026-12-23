# Approved Android project-centered deployment
Reference: interactive Persian prototype reviewed and explicitly approved by owner on Dec 23.
- Start at saved projects. Project name, repository, branch, bound host and ahead count.
- Project header back/name/hamburger only. Menu: projects, this project's settings, transfer history, light/dark/system.
- Read-only GitHub: Fetch discovers remote heads/commits; Pull establishes immutable local reviewed snapshot; switch existing branch; no mobile commit/push or local edit. Clearly distinguish remote and pulled heads. Saved per-project GitHub PAT and host credentials encrypted on device.
- Commit timeline; multi-select arbitrary commits; file details modal. Upload directly to bound host, with optional preview off by default. Deduplicate same path using newest selected commit touching it; no implicit changes from unselected commits. Skip protected .env/.git, deleted or unsupported files and unmapped paths; log exact causes without blocking eligible work. No special .env override.
- FTP, explicit FTPS and SFTP/SSH password or encrypted PPK/OpenSSH key; preserve verified FTPS/SSH identity. Explicit approval on first plain FTP configuration. Persist distinct project-to-host mappings.
- Unknown publication badge: tap, confirm compare with server; background exact content/hash comparison, no writes. All eligible matches = published; some = partial; no matches = not published; uncertain read/network = unknown; excluded paths reported separately. Target/repository/branch/commit specific evidence; no false claims from an old transfer.
- Background progress under header and/or upload button; dismissible result toast 10 seconds, no extra confirmation for ordinary eligible upload. History contains paths, successes, skipped/failed causes.
- Android only. Windows local changes/commit/push handling is a separate follow-up, not part of this phase.
- No live deployment as development test; use fake hosts and isolated test data.
