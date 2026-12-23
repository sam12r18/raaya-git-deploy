# Implementation and verification

1. Persist local project catalog and exact target binding; test independent projects and target changes.
2. Add project list and direct commit workspace; retain legacy advanced surfaces.
3. Reuse reviewed transfer execution in an isolated queue; do not mutate a pending advanced queue.
4. Add safe exact-upstream push and local change access; run synthetic Git tests.
5. Compile and test the Windows app in Windows CI, and inspect on a real Windows desktop before releasing. Portable Linux tests do not establish native WinUI visual correctness.
