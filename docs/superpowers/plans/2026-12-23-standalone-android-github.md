# Standalone Android: first direct GitHub slice

Owner approved independence; see ADR 0006. Keep the existing foundation branch and Windows/companion behavior.

1. Add fake HTTP tests for fixed GitHub origin, bearer authorization, pagination, immutable SHA history and exact commit changed-file review. Reject malformed repositories/SHAs and missing tokens. Verify authentication, cancellation, no redirects and partial file limits.
2. Add a platform-neutral DirectGitHubClient using authenticated GET only, no response-provided URLs, repository/branch/history/changed-files models. Preserve status and previous filenames; missing diff patch is not an empty change.
3. Use a distinct Keystore alias/preference namespace for GitHub tokens, never overwrite companion token.
4. Implement standalone native launcher: connect/restore, disconnect, repository selection, branch selection, 30 most recent commits pinned to selected head, changed files and diff. Reload on navigation explicitly; read-only. Retain the old companion host (not launcher).
5. Update roadmap/README, build Android.Core tests and Android platform in CI. Record test limitations and deliver next FTP/FTPS phase separately.

Follow-up is profile/secure FTP access and exact reviewed uploads, not a local clone, arbitrary command execution, or a new backend.
