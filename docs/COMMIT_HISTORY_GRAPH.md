# Commit history graph

The visible history uses Git's date-order: descendants precede parents and independent branches are interleaved by commit time when ancestry permits. The lane graph uses exact parent object IDs, not inferred dates; a line leaving the final row continues beyond the visible history window. Deployment ranges and checkout behavior are unchanged.

History row bands distinguish ancestry from host publication: Local means reachable from the selected local branch or the corresponding local branch (including local-only ahead commits); Incoming means the selected remote-tracking ref contains a commit not reachable from the corresponding local branch. If that comparison cannot be established, the row is neutral Unknown. For a truncated remote-only walk, visible ambiguous rows are checked against the exact local SHA. The bands are translucent, use labels even without color, and are disabled in high contrast. Publication remains the separate host evidence badge.
