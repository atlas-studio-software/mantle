# Lane n-capture: screenshots, clips, copy text, auto-pause and the helper's rows, finished

Ledger: `apps.md` (SHOT, REC-045..053, CLIPS, OCR, AUTO) and `sidecar.md` (SC). No window was opened, no screen photographed, no
sidecar started and no sidecar file changed. The UI tests and the sidecar's own JS checks were not run.

## Was missing, now built

- **A window belongs to a screen, not to a place in a list** (`ShotScreens.Fit`). When a screen comes or goes, every overlay on a
  screen that stayed is kept.
- **Screens that change under an open capture** are fitted 600 ms after it closes (`ShotRefit`); before, that change was dropped.
- **A picture that cannot be shown says why** on its own screen and in the log: wrong size (both sizes named), wrong format, file
  too short. Never the file's name.
- **A `--test` Mantle stays out of the real clips folders**: a test folder that is not under the temp folder is refused, and
  the log says so. `clips.debug` also gives `opens`, `made`, `openMs` and `awayChecks`.
- **Half a character in a window's title** no longer costs the whole window list (`LoneSurrogates`): it becomes one replacement mark.
- **The supervisor's launcher** (`Lifecycle/Supervisor.cs`): a late callback of an old run is ignored; an exit heard before the
  answer waits up to 3 s for it, so no second supervisor is started; not leaving the process tree, adopting one already there and
  an unreadable answer are each said in the log; a stand-down that could not be written also stops the copy a late answer names.

## Already there, now settled in the ledger

Record from the overlay, copy text, the auto-pause protocol (no name or value changed) and most screenshot rows. The `better:`
rows say what differs from Electron. `n/a:` SHOT-333, SHOT-350, SC-017 (`morph` is never asked for), SC-127 (`popwatch` is never
asked for; native has `Shell/Popup/PopupWatch.cs`).

## Stays, and why

- **SC-100**: Electron's last sweep (`killSupervisorsOf`) is native now, see `shell-ends.md`.
- **SHOT-419**: the look-sync still of a GIF wallpaper uses the GIF decoder since lane n-motion (motion.md).
- **No fake recorder verb** (`clips.fake`) and no RAM figure in `clips.debug`: tests use a stand-in recorder and drive the clock.

## The two cloud tests that failed on 12-21, judged by reading only

- `Window_mode_rings_the_window_under_the_pointer_...`: the test was wrong. A `--test` overlay never takes the foreground, and the
  second and third capture were sent keys without a click first. It now clicks the mode that is already on. No check was loosened.
- Record a region: the test that failed was rewritten in 4ae98fe9. The one there now
  (`Record_a_region_opens_the_screenshot_overlay_with_Record_on`) shows no fault by reading. Open: whether the runner's taskbar or a
  missing recorder matters there.

## Needs a real run

- UI tests: `ShotOverlayTests`, `ShotCardTests`, `ClipsPanelTests`, `ClipsGalleryTests`.
- Two screens with different scales; a screen plugged in or out while the overlay is open.
- The real Win+Shift+S and the clips shortcut; the overlay taking the keyboard and giving it back (a test run leaves that check out).
- The overlay with an administrator prompt or an administrator's window in front.
- A real recording from the overlay, looked at, and a recording with sound that auto-pause reacts to.
- A real crash with the supervisor watching: one restart, one supervisor, Windows' own taskbar back when Mantle does not return.
- The sidecar's own checks named in the SC, OCR, AUTO and CLIPS rows (`sidecar/test-*.js`, `lib/supervisor*.test.js`,
  `lib/elevate.test.js`, `lib/features/_taskmgr-elevated.test.js`).
