# Commit publication evidence (desktop)

Publication comparison receives the exact project-scoped effective destination. Verification and catalog write require its saved connection ID and destination fingerprint (transport, host, user, port, remote root, and mappings); raw connection defaults must not substitute for the project paths.

Observed host comparison results and manual operator declarations are stored separately per project, exact commit SHA, connection ID, and destination fingerprint. Loading the project or changing a Git ref/HEAD does not erase historical evidence. An inconclusive comparison retains earlier observed state and marks it stale. Legacy observed evidence without a connection ID is associated only when its fingerprint matches the current saved binding.

Use **Publication…** (selected commits) or a commit's badge to check the host, mark an explicit declaration, or remove that declaration. Manual marking is a local statement, not an upload, verified host check, or deployment baseline; a newer conclusive host result takes precedence. Remove affects only the manual declaration. No other commits, projects, or destinations are inferred.
