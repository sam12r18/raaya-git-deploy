# Android visual polish — 2026-12-24

Native Android UI polish aligned with the approved HTML prototype (2026-12-24): light/dark palette, compact branded header and project cards/search, meaningful empty states, chronological commit rail, selected cards, separated settings tabs and form sections, theme-aware dialogs and a bottom-aligned menu. Bundled unmodified Vazirmatn Regular/SemiBold (SIL OFL; system fallback). Invalid project fields identify the field, errors are shown in Persian, and failed form saves preserve entered data; no changes to credential storage or transport authorization. 127 Android Core tests passed (5 new field-error tests failed before the patch; all 6 new cases pass). Native ARM64 Release AAB and bundletool universal test APK 1.0.6/build 7 built and signature/archive/font assets verified with the previous test key. Real-device visual/launch and host acceptance remain pending; no claim that emulator screenshots are native results.

## Device acceptance checklist
- Install in place using the same test app ID/signature; download to the phone first. Do not remove the installed app or clear data.
- Confirm fresh launch, no-project state, menu/icons, light/dark/system themes; add a synthetic project with invalid/valid metadata and check the visible field guidance without losing entries.
- Confirm cards, list search, commit selections, file type and change badges and bottom actions on a narrow phone. Opening/closing dialogs should not mutate settings. Upload only an owner-controlled test target after explicit selection.
- Test packaging uses AAB → bundletool universal, consistent with the older APK; prior launch crash root cause remains unproven. No device/emulator available here.
