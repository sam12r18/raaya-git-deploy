# Standalone Android: immutable range review and upload

- Select an explicit ancestor base and current branch HEAD, verify the ancestry and exact Git object SHA. Fetch complete recursive trees; fail closed if truncated or malformed.
- Compute added/modified/removed paths. Never download or upload protected .env/.git paths, symlinks, submodules, LFS pointers, oversized blobs or paths not covered by configured mappings; removed/renamed old paths are visible skips, not deletes.
- Preview exact path, operation, immutable blob SHA and remote mapping. User selects uploads and explicitly confirms selected count and actual target. No remote traffic until confirmation, apart from separate read-only connection test.
- Recheck branch HEAD and target fingerprint/credential reference before transfer. Stage and SHA-verify every selected Git blob into app-private temporary files before first upload. Shared FTP transport/executor and result history. No baseline advancement on skipped, subset, cancelled or failed transfer.
- UI uses direct Android GitHub history to select base, target, files, preview and confirm. Real non-production host acceptance and signed APK remain separate.
