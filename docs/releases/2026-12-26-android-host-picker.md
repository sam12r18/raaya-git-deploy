# Android project host picker — 2026-12-26

The user's Android project settings screenshot showed a blank native Spinner under the shared host heading. The Spinner used a system dropdown item without the application's themed text/selection controls. A clean preview installation can also have zero saved host profiles.

- Replace the Spinner with a themed native selection control. Current/selected connection shows the display name, protocol, host, port and username (never credentials). Tapping opens a scrollable picker with explicit selected badge and accessible row names. Closing without selecting changes nothing.
- If no saved host exists, show a clear empty state and an Add host connection action. The project destination save is disabled until a saved connection has been explicitly selected or already matches the project's saved connection ID; no automatic fallback to the first/single host.
- Choosing a different host retains the existing root/mapping draft for manual review and hides the old saved-destination test. Actual saving still reloads and validates the exact selected shared connection and writes only the current project destination. No authentication, transport, permission or deployment policy changed.

Checks: source guard reproduced the old Spinner and passed for the new picker; Android.Core 232 tests succeeded, including exact selection/no implicit fallback and distinct host/account identity summary. Native ARM64 APK build and signer verification are separate release steps; actual device rendering remains to be accepted.
