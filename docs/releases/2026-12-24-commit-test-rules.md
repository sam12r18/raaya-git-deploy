# Windows: run selected-commit tests locally

The existing Project workspace keeps its branch/commit/changed-path layout and host checks. Its new **Run tests…** button opens a review dialogue. **Project settings → Test rules** configures up to ten named runner rules, without modifying Git or server/mapping settings. One rule contains a repository-relative working folder, relative test folder, literal suffixes, and a specific .NET project/solution when applicable.

Examples (not automatically saved or executed):

| Runner | Working folder | Test folder | Suffixes | Command |
|---|---|---|---|---|
| Laravel | `.` or `api` | `tests` | `Test.php` | `php artisan test <each matched file>` |
| Node | `.` or `web` | `tests` | `.test.mjs`, `.test.js`, `.test.cjs` | `node --test -- <matched files>` |
| .NET | `.` | `tests` | `Tests.cs`, `Test.cs` | `dotnet test <configured .csproj/.sln/.slnx> --no-restore` |

Select one/many commits, wait for their paths to load, choose rule, review files/arguments and confirm. If no changed tests match, check **Run full configured test rule** deliberately (bounded tracked HEAD files only). The .NET runner always runs the configured test project/solution; the matched files explain why it was chosen. The checkout must be clean; incoming/unreachable commits require an explicit switch/pull first. No command from commit text, no shell, no dependency installation, no host transfer. A runner records its actual exit code. Changes to HEAD or tracked worktree/config during execution make evidence Unverified; cancellation is Cancelled, nonzero exit is Failed, exit 0 Passed. This is a local check for the observed HEAD, not immutable/environment-reproducible CI proof or proof that a particular test count ran. The UI shows the last run for exact HEAD+selected commits+current rule, and Terminal → Test output → Test history lists project-local evidence (40 retained records, latest 20 displayed); stdout is live, not persisted. Stop tests cancels the managed local process; each command has 15 minute timeout and total UI run has 30 minute timeout. Existing shell tabs remain available after the test run.

## Laravel prerequisites and limits

Create a **local** `.env.testing` containing literal unique values `APP_ENV=testing`, `DB_CONNECTION=sqlite`, `DB_DATABASE=:memory:`. Leave DB URL/host/port/user/password blank and remove any secondary DB credentials and `APP_CONFIG_CACHE` overrides. Remove cached config only via your own normal local maintenance procedure, not the application. PHPUnit XML and `.env.testing` must not override safety settings with production values. The guarded runner injects testing/SQLite and array cache/session/mail, sync queue and log broadcasting; it does not inherit arbitrary application/credential environment variables. MySQL-only tests are not supported by this conservative built-in guard. Use trusted code in a dedicated local test environment. Test code may deliberately access other files, network or services; this is **not** a sandbox or absolute proof of DB isolation. Review and approve each invocation. Node/.NET tests also require trusted isolated environments.

## Verification

Source-focused xUnit tests exercise changed-file deduplication, explicit whole rule, path/dirty/unreachable rejection, Laravel safety, nonzero/cancel/unverified outcomes, actual Git checkout, actual Node process including space in filename and non-inherited environment, and separate project/HEAD/selection evidence. Native Windows compilation and physical UI checks are separate. Manual check: configure a Node rule on a clean disposable Git project, select a commit with .test.mjs, review and cancel once (no process), then confirm, verify Terminal output/exit and history, switch projects and verify no stale evidence. Do not test any production DB.
