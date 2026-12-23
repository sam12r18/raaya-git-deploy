# Windows project workspace

The desktop and Android should share a project-centered workflow, without reducing Windows to a read-only Git client.

* Start with saved local projects, each with its branch/synchronization summary and explicit saved host binding. A project may have no destination; never pick an arbitrary server.
* Open the commit workspace directly. Fetch, browse, switch, pull, local changes and push are reachable in the same workspace; retained review/terminal/advanced deployment tools are secondary.
* Multiple selected commits use the existing reviewed current-HEAD deployment semantics. Ordinary uploads use the bound target directly; optionally require the existing review dialog. A changed destination identity invalidates the binding. Sensitive paths retain mandatory authorization; missing mappings are reported, not uploaded; remote deletions are not performed by this action.
* Local edits must never be silently discarded; existing staging, commit, fast-forward and switch guards remain. Push uses the current exact commit and configured upstream, never force.
* Display operation progress and a dismissible ten-second result. Actual transfer details remain in history.
* No change to a real target, migration, credentials or automatic upload. The Android-style live remote comparison badge is a separate desktop enhancement (not implied by local transfer history).
