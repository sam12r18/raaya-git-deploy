# Windows project settings workspace

- Project gear in My projects and Project workspace opens a dedicated application surface rather than a scrolling ContentDialog. General/destination and deployment/test rules are separate cards; narrow windows stack the cards. The project path and fixed settings action/status area stay visible.
- Save is an explicit action. It validates test rules and exclusions, imports the selected local icon, saves the catalog for the pinned repository, reloads it and compares icon, destination ID/fingerprint, preview preference, normalized exclusion paths and test-rule fingerprints. A write failure and a subsequent verification/refresh failure are distinguished. The loaded destination is not silently rebound when no target is selected.
- Save keeps this page open with visible success or error; Back/Cancel returns to the original surface. Manage targets asks before discarding a modified draft. Project switching is disabled while editing settings; the populated advanced queue retains its active target.
- New untouched blank test-rule drafts cannot block saving unrelated settings due to delayed WinUI control notifications. Invalid edited rules still require correction, with the reason in the fixed status area, not only inside the expander.
- No deployment, network credential changes or transfer is initiated by saving project settings.
- Verification: structural regression checks (page, two panes and save/readback flow), XAML event matching, catalog persistence test for icon + exact binding + preview + exclusions + test rules. Native UI interaction requires a Windows run.

## Project names

- General & destination now includes **Project name**. Enter a local label up to 120 characters (including Persian), select Save settings, or choose **Use folder name** to restore the previous default. Existing catalogs without a label still use the repository folder name.
- The label appears in My projects, Project settings and the workspace header; the real repository path stays visible. Saving/reopening preserves the name independently from the canonical repository path, Git refs, destination, icon, tests, and publication history. Nothing is renamed on disk or uploaded.
- Catalog readback verifies the name with the rest of the selected settings. Local tests cover old catalogs, renamed projects with identical folder names, restoring the default, invalid labels and preservation of destination/publication evidence.

## My projects organization

- Project cards display each locally saved custom icon, with the original folder fallback when no image is configured or a file cannot be decoded. Recycled cards verify the current project before applying an asynchronous image load.
- **Manage groups** allows selecting one or more saved projects and assigning them to an existing group, creating a new named group, or removing them from a group. The list displays group names and project counts; ungrouped entries appear separately. Groups are local organizational labels, not new repositories or deployment destinations. Blank group removes the assignment; obsolete empty groups disappear.
- Group updates use one atomic catalog write with canonical repository paths, retaining project name, icon, project-specific test rules, branch information, target identity, publication history and order. Invalid or missing selections leave the catalog unchanged. Older catalogs remain ungrouped by default.
