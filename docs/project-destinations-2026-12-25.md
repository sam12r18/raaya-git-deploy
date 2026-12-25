# Shared host connections and project destinations — Windows & Android

A saved host connection owns endpoint, protocol, username, credential reference and TLS trust. Windows and Android project settings own the remote root and repository-relative folder mappings. One connection may be selected by many projects. The connection editor no longer edits project folders; it retains old path fields only as legacy migration evidence. New connections start with account root and no project mapping. Host-only tests read the account root; project destination tests read the explicitly saved project root.

## Compatibility and safety

- Windows: a previous binding is captured only when its saved target fingerprint exactly matches the existing profile. The project's destination snapshot thereafter derives an effective target from the shared raw connection. Missing or changed endpoint/fingerprint blocks deployment until explicit rebinding. Android: copy an exact established project/host path from matching publication/history evidence, or a uniquely bound legacy profile without contrary evidence. Shared/ambiguous legacy defaults are shown as a draft, not used to transfer until saved in Project settings.
- Destination fingerprint computation is unchanged (host/user/transport/port/root/mappings). Publishing, review, baseline and history remain scoped by repository/project and exact fingerprint. Project-specific targets cannot be saved as connections. FTPS checks raw saved endpoint, protocol, account, credential reference and existing TLS pin before using the derived project paths; automatic pin persistence updates the raw connection only. A changed target cannot reuse a queue or prior publication evidence automatically. Windows connection deletion/endpoint change explains impact on linked projects; no remote file is removed by deleting a connection locally.
- Android routes all actual uploads through a project-scoped store; stale project, repository, branch, revision, exclusions, connection or destination cannot be reused. Legacy standalone range-upload entry is routed through Projects, preserving the explicit review flow. No live host test or migration on the owner's device was run.
- In Windows and Android, blank mappings retain the root-only behavior. Explicit rules are normalized and unmapped paths remain blocked. Neither credentials nor Git tokens are copied into project records.

## Saved commands (Windows terminal)

New commands default to the selected local project; an explicit Global selection exposes them in all projects. Old device-local commands without scope remain global. The manager and picker filter on the actual repository root, not name; stale project/picker selections are cleared and execution revalidates scope plus existing prompt, session and directory guards. No command runs merely because a project is opened or a record saved.

## Acceptance

1. Save one connection, bind two distinct synthetic project roots/mapping sets, reopen each project and verify the resolved remote path and fingerprint differ. Edit one project and confirm the other remains unchanged. Verify prior history and exact legacy migration keep their fingerprint; ambiguous legacy project asks to save explicitly.
2. On each platform, preview a synthetic selected file without upload; verify unmatched mapping, wrong project, changed connection, stale selection and queue are blocked. Host connection editor should show no path inputs. Do not exercise production files or credentials during acceptance.
3. On Windows, save an innocuous project command and a Global command; switch projects and verify filtered display and no stale automatic execution. Previous commands should still appear as Global.
4. Structural guards, xUnit tests, Windows release/Android build and real device UI acceptance are separate checks. No actual host or user device was changed in development.
