# The look and the desktop layer, finished (lane n-look)

113 rows of `docs/parity/shell.md` were open: 57 `LOOK-`, 56 `DESK-`. Most of the code was there; the rows had never been checked.

## What was missing and is built now
- **The shared look in trouble is said on the desktop** (LOOK-063, 064). A damaged, too new or unreachable look file shows the on-top
  pop-up once, until the look is fine again. It is kept for a pop-up that starts later (`Look/LookFallback.cs`).
- **What the wallpaper share is doing has words** (LOOK-094, 098..100, 110): shared, waiting for a video, kept during a game, not
  shared and why, and the same for Windows' wallpaper and the lock screen (`Look/DesktopShareState.cs`). No path is ever in them.
- **A made-up Windows mode for test runs** (LOOK-020): `theme.testWindows` takes the real follow road and is refused in every other run.
- **`--no-desktop` makes no layer** (DESK-014). It used to be read by nobody. The reason is the desktop's state.
- **A layer that had to be put back is logged once** with the kind of window that got in front, never a program's name (DESK-007).
- **The right-click menu comes in like every pop-up** and logs its times at each open, with a word when it was slower than 50 ms
  (DESK-116, 123). A hook that could not be taken off for a game says so.
- **The same theme is told once** (LOOK-024). Picking the mode that is already on, or the look moving because a theme was shared, made
  every surface repaint a second time (`LookShell.Tell`).

## Tests that need no real desktop
`DeskAttachTests` runs the helper's own attach code (`sidecar/Desktop.cs`, compiled in) on a made-up window tree: Windows 11, the older
desktops, a video player's window, an attach that does not take, Explorer starting again. No real window is touched.

## What stays different, and why
- **No shared top-band darkening** (LOOK-112..131). Version 2 of the look dropped it: each app keeps its own text readable, and the
  user's own Dim is what the bars get. `LookHost.TopGuard` and `GuardGlass` had no caller and are gone (motion.md).
- **The panes paint the wallpaper's own file, sharp.** No screen picture is taken or sent, so the rows about its edge, its transport
  and its failures have nothing to be about.
- **A game takes the layer away**, and the wake makes a new one. Electron kept the page and stopped its parts.
- **No live picture in the Mission Control tile** (DESK-036, open). It needs a web page running all day. The tile says whether the
  dashboard answers.

## Needs a cloud run (`mantle-native-public`)
- `DesktopSurfaceTests`, `GlassTests`, `GlassSurfacesTests`, `ThemeTests` again: this lane touched the menu, the layer's start and the
  on-top pop-up.
- `ThemeFlipTests`, `OlderSurfacesThemeFlipTests`, `GcThemeTests` (LOOK-026) and `WebWallTests` (DESK-065..068).
- Pictures of the panes and the menu beside the design, light and dark (DESK-023, 025, 054, 055, 075, 114, 116).

## Needs a live run
Only when the user says so: the layer on the real desktop at full size, clicks, drags, Win+D and Alt+F4 on it, the look 1.5 s after a
wallpaper change, Shift+right-click, a click outside the menu, two right-clicks in a row, Explorer starting again, a hook Windows
drops, and the 50 ms to the menu (DESK-001, 008, 105, 117, 122, 123, 126, 127, LOOK-106).
