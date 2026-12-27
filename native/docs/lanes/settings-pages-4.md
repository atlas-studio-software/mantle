# Settings pages, lane 4: Time & language, Accessibility, Privacy & security, Windows Update

SETW-487 to 707. Page data, reads and writes in Core only; the kit draws them. Nothing here has been looked at on a screen.

## What is where (`src/Mantle.Core/Features/Settings/`)

- `Sections/Time/`: `DateTimePage` (with the by-hand clock editor and the two extra clocks), `RegionPage`, `TypingPage`, `SpeechPage`.
- `Sections/Accessibility/`: `Access.cs` holds what every row shares (one read, one write, the tools); `AccessVisionPages`, `AccessInputPages` hold the 14 pages.
- `Sections/Privacy/`: `PrivacySwitchPages` (switches and what is only shown), `PrivacySecurityPages` (Windows Security, encryption, Find my device), `PrivacyPermissionPages` (one builder, 25 permissions).
- `Sections/Update/`: `UpdatePage` (headline, check, pause), `UpdateMorePages` (history, advanced, Insider), `UpdateWords` (codes to plain sentences), `UpdateKit` (reads, names, sizes, days).
- `Kit/HashKey.cs`: the "k" + base36 key Electron gives list items, so links to one item keep working. `Kit/ShortDate.cs`: a date and time in the user's own format. Both are new; no kit member was changed.
- Tests: `TimePagesTests`, `AccessibilityPagesTests`, `PrivacyPagesTests`, `UpdatePagesTests`.

## What surprised us

- The update list must be read again when a check ends, and only then. The list read remembers when it was asked for (`asked`); while the last check finished after that, its pace is 250 ms, so it is read once more.
- After a pause the kit reads every read of the page again, the list included; Electron read the status only. The list is offline, so this costs a little time and no network.
- The two ends of the active hours are one write: the other end always goes along.
- "Paused until ..." is an option of the pause dropdown and does nothing when chosen.
- `Mantle.Core.Look` is a namespace, so page files need `using Look = Mantle.Core.Features.Settings.Kit.Look;`.
- The kit's PlainWords rewrites sentences with "sidecar" or "did not answer". Electron's "The sidecar did not answer this format" is "Windows did not report this format" here.
- Lines of text that Electron hung on a card are rows of their own: `time.region.languagesWhy`, `time.speech.why`, `update.main.pendingWhy`, `update.advanced.optionsWhy`, `update.advanced.optionalWhy`, `accessibility.magnifier.note`.

## What is left

- Done since: Google Calendar (SETW-511 to 518) is on Date & time, after the additional clocks (`CalendarGroup`).
- SETW-523: the preview "(a test run: shown, not applied)" is not built. It only ever shows in a test run.
- Done since: SETW-589, 595, 696. A row that can't be pressed has no administrator shield (`RowView.Shield`, in the kit).
- SETW-689: Electron's test hook `MANTLE_TEST_UPDATE_CHECK_CODE` is not built; the unit tests hand the code in.
- All rows marked `ported:uncommitted` need a look on a screen: the text size preview and the clock editor first.
