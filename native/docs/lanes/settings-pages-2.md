# Lane settings-pages-2: System > Display, Sound and Storage

Ledger SETW-146 to 302 (`docs/parity/settings-windows.md`). Core only: what each page reads, shows and writes. No window is
drawn here; the Settings window draws the kit's rows. The kit itself is described in `settings-kit.md`.

## What is where

- `Mantle.Core/Features/Settings/Sections/System/`
  - `DisplayPage.cs`: brightness and night light (the bar's own `qs.get`/`qs.set`), the schedule, one card per screen, arrangement, graphics.
  - `DisplayChange.cs`: keep or revert. The sidecar holds the timer; this works out what to show from its events and from `sysdisplay.get`.
  - `AskedStep.cs`: an answer whose own reading is taken as the row's new value.
  - `SoundPage.cs`: both directions, the microphone test, the mixer, the device list, the properties of one device, mono and calls.
  - `StoragePage.cs`: drives, the scan, temporary files (tick, review, confirm), Storage Sense, large files, the read-only advanced part.
- `Mantle.Core/Features/Settings/Kit/UsedBar.cs`: the one addition to the kit, a used-space bar as row data.
- Tests: `Mantle.Core.Tests/Features/Settings/{Display,Sound,Storage}PageTests.cs`, on a fake road. None asks the real sidecar.

## What surprised

- `Readings.SetValue` does not redraw. The next read, push or write end does, so "Stopping the scan…" comes with the next progress event.
- A display change can end while nobody listens. `ReadDisplays` writes into each answer which change was known when it was asked,
  so an answer without it means that change has ended; an older answer that arrives late does not.
- `qs.get` can fail as a whole while brightness and night light are good. Only an answer without those two parts is a failed read.
- The reasons in `SysStorage.cs` begin with "Read only here:" already; those in `SysDisplay.cs` and `SysSound.cs` do not.
- A confirmed cleanup uses its plan up. A test run does not, so Confirm stays.
- Row ids: the switch is `system.display.gpu.autoHdr` (capital H). Mixer rows use `GroupDef.Key`, which writes `_` where Electron wrote `-`.

## Different from Electron on purpose

- Confirm is disabled until there is a plan, instead of answering a click with a sentence. The plan's words stand at Confirm, not at Review.
- "1 file" in the singular; storage pools that cannot be read say "Not known".
- The administrator shield on a device's properties is always drawn; Electron drew it only where Windows refuses a plain write.
  The plain write is still tried first.

## What is left

- To do in the ledger: SETW-233 ("Properties" picks the device, but the kit cannot scroll to the row).
- `ported:uncommitted`, with no test that covers the whole row:
  - rules of the sidecar or of the old main process: 164, 175, 189, 192, 193, 194, 219, 252, 267, 282, 283, 302. The sidecar is unchanged.
    The two allow-lists have no copy here: a page names its own commands and nothing else can reach it.
  - partly the sidecar's: 239, 248, 301. The page's half is tested.
  - partly tested: 148 and 250 (a part that throws while drawing), 152 (dragging sends one at a time: a kit rule), 167, 174, 188, 191, 227.
  - different on purpose: 237, 274, 277. Drawn by the App: 179.
- Not tried on a real PC: nothing here has met a real sidecar answer. First looks: a change of resolution with two screens, a
  device that asks for the administrator, a cleanup with Windows Update files ticked.
