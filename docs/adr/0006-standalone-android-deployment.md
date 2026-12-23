# ADR 0006 — Standalone Android deployment

**Accepted 2026-12-23 by the product owner:** Android must operate independently even when the desktop is off, without a companion service.

- GitHub HTTPS REST API is the first Git source. Browse authenticated repositories, branches, immutable commit SHAs, commit history and changed files; do not pretend a mobile GitHub API read is a local `git pull`. Native clone/worktree and other Git providers are future extensions.
- Android keeps its GitHub token and FTP/FTPS credentials in separate app-private Keystore-backed stores. A fine-grained GitHub token needs Metadata and Contents read access only for chosen repositories. No GitHub token is sent to FTP hosts or arbitrary endpoints, and no FTP secret is sent to GitHub. Companion credentials remain separate.
- Reuse the shared mapping/plan/safety contracts and existing FluentFTP transport where supported. Prefer explicit FTPS with normal TLS validation and the established safe pin policy; plaintext FTP is an explicit choice, never TLS fallback.
- Deployment uses immutable Git objects downloaded into private staging, Git blob hash/size verification, an exact reviewed Local → Remote plan, explicit confirmation, transfer result and history. No arbitrary file paths, symlink traversal, secret files, implicit deletes or baseline advancement on incomplete runs.
- Compare deployment ranges independently of the most recently viewed commit. A failed or partial transfer does not become a successful baseline.
- Existing Windows and experimental companion contracts stay intact. The direct Android UI becomes the Android launcher; companion code remains for compatibility and is not required for direct mode.

## Incremental delivery

1. Direct GitHub sign-in with isolated protected token, repository and branch browse, commit history and changed-file review. Read-only; no FTP upload yet.
2. Saved FTP/FTPS profiles and read-only connection test, protected credentials, root/mapping management.
3. Choose immutable base/head, build and review a complete changed-file queue, safely stage and verify content, then publish selected files after explicit confirmation; record history/baseline. Destructive operations deferred until separate explicit policy and testing.
4. Actual signed APK and Android device acceptance, including real authorization revocation and an authorized non-production FTP target.
