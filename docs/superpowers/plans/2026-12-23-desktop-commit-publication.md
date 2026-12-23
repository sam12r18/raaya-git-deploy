# Desktop commit publication comparison
- Compare exact committed regular-file blobs against the project's saved target, not working copy bytes.
- Keep the comparison read-only. Exclude protected, unmapped, deleted and unsupported entries; preserve unknown for unreliable reads.
- Scope results to destination fingerprint and exact commit. Display result and check time; allow explicit re-check.
- Respect bounded remote reading, report progress, and test using real Git fixtures and fake remote reads.
- Do not deploy to actual hosts or modify local files as part of comparison.

Implementation: exact Git tree blob metadata, SHA-1/SHA-256 object comparison against bounded FTP/FTPS/SFTP reads; explicit Yes/No, progress bar, per-commit last checked badge, scoped local result storage; normal direct upload invalidates previous observations. No host files written during comparison. Portable infrastructure tests: 78 passed (including exact older commit bytes despite newer HEAD, mapped paths, protected/unmapped skips, partial/unknown results, persisted scope and SFTP host-key verification). Windows-native build must still pass CI.
