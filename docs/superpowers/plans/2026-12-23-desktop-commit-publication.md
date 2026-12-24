# Desktop commit publication comparison
- Compare exact committed regular-file blobs against the project's saved target, not working copy bytes.
- Keep the comparison read-only. Exclude protected, unmapped, deleted and unsupported entries; preserve unknown for unreliable reads.
- Scope results to destination fingerprint and exact commit. Display result and check time; allow explicit re-check.
- Respect bounded remote reading, report progress, and test using real Git fixtures and fake remote reads.
- Do not deploy to actual hosts or modify local files as part of comparison.

Implementation: exact Git tree blob metadata, SHA-1/SHA-256 object comparison against bounded FTP/FTPS/SFTP reads; explicit Yes/No, progress bar, per-commit last checked badge, scoped local result storage; normal direct upload invalidates previous observations. No host files written during comparison. Portable infrastructure tests: 78 passed (including exact older commit bytes despite newer HEAD, mapped paths, protected/unmapped skips, partial/unknown results, persisted scope and SFTP host-key verification). Windows-native build must still pass CI.


## 2026-12-24 Windows follow-up
- Native extended commit row selection (Ctrl/Shift) has no selection checkbox. The latest-selection reconciler leaves the commit list interactive while the paths query runs; it reads the final selected SHA set and the Changed paths tree retains the distinct union and per-commit provenance. Upload is gated until the displayed paths match the selection. Stronger light/dark selection colors preserve contrast. Real Git topological order and `%P` parent SHAs generate the connected graph lanes; cut-off parents continue below the history window.
- An explicit Check host button compares selected commits read-only, including files uploaded by another client. Individual badges remain recheckable. Project/profile identity is checked by exact destination fingerprint and saved ID rather than object instance; result state is persisted in the bound project catalog. FTP/FTPS verification prefers exact MLST metadata, otherwise matches the exact basename in the requested parent listing, checks exact size and uses bounded binary reads. Ambiguous/nonregular or unreadable files remain Unknown with diagnostic counts; protected or unmapped paths remain skipped. No production host mutation or credentials read in tests.
- Portable .NET infrastructure 83/83 incl real merge, listing normalization and external upload compare; portable presentation 124/130 (same six known baseline Linux path/concurrency failures), new latest-selection regression passed. Theme contrast checks passed, previous startup navigation static test still fails unchanged route ordering. Windows native CI and actual device/FTPS acceptance pending.
