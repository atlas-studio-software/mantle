# Lane notes: the top bar, the hot corners and what follows the bottom bar (native/n-topbar)

Rows: TOP-*, CORN-* (docs/parity/shell.md), BAR-125..131, 350, 351 (docs/parity/bar.md), SHOT-404 (docs/parity/apps.md).
Built and unit-tested. The UI tests are written and built, never run.

## Was missing, now built

- Full-screen video: the strip stays over it, latched to that window. Music in another app never counts (`TopBarVideo`).
- Hidden by hand always wins, and Win+Alt+T still brings the bar back when Windows refuses the strip
  (`ChordsWhenUnwell`, a feature option in the host; Electron loses the shortcut there).
- The readings, the ping test and the commands. `ping-tests.json` keeps fields it does not know. A broken file is set
  aside, never overwritten.
- The strip as a menu bar for a screen reader, and a theme change with a menu open.
- Hot corners: the missing settings rules, and Esc in the row's details.
- One rule for everything in the bar's corner (`BarFollow`, `BannerGlide`): banners, screenshot card, volume and
  brightness, record panel, Always on top, layouts. Each is placed as if there were no bar, rises with it and rests over
  the hidden pill. An open pop-up of the bar lifts the banners and the small pop-ups. Other moves slide in 240 ms.
- The layouts pop-up opens on the pointer's display.

## Stays

- CORN-104: the welcome tour is not built, so its corners block has no place.
- The screenshot card and the record panel are not lifted by a pop-up of the bar. The panel closes on a click outside,
  and the card stays under a pop-up opened over it.

## Needs a real run

- UI tests: Mantle.UiTests.TopBar, .Corners, .Osd, .OnTop, .Layouts, .Toasts, .Screenshot.ShotCardTests, .Clips,
  .Glass, the quick settings and the game mode row, with CrashProbeTests.
- By eye: the followers with the real bar, reduced motion, two displays, a full-screen video, Explorer restarted.
