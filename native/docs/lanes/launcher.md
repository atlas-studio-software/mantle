# Lane notes: native-launcher (R3-3), part 1

## What is here

- `Mantle.Core/Features/LauncherIndex/`: the index, ported from `lib/launcher-index.js`: Start Menu `.lnk`
  walk (two roots, depth 8, dedupe, noise, stand-ins through a port of `lib/pinned.js`'s `.lnk` reader), Store
  apps (`Get-StartApps` parse, AUMID check, Mantle Player stand-in, 10 min cache, 4 s first-build wait, late
  merge), PowerShell profile functions and aliases, the Settings table, Mantle's own rows, power rows from
  `powercfg /a`. `SettingsTable.g.cs` is generated from Electron (see below).
- `Mantle.Core/Features/Search/`: `search()` and its scorers, `capByGroup`, the URL row, and
  `ui/launcher/groups.js` (groups, web row, Tab jump).
- `Mantle.Core/Features/Run/`: `apps.index`, `apps.search`, `apps.launch` (`LauncherCommands`, generated
  registration) on `LauncherService`, and the launch plans. `--test` is always a dry run.
- `Mantle.App/Surfaces/Launcher/LauncherSurface.cs`: `[Surface("launcher", AtStart = true)]`, its own window
  (not the bar's pop-up framework: the launcher is centred on the primary display, not anchored to the bar).

## The spec is Electron's own output

`native/tools/parity/launcher/make-golden.cjs` runs Electron's real `lib/launcher-index.js` and
`ui/launcher/groups.js` in plain node on a scratch fixture: a two-root Start Menu with 85 shortcuts written byte
for byte, a profile, a fake `powercfg /a`, a fake Store list. HOME, APPDATA and ProgramData point at the scratch
folder, and `child_process.execFile` is stubbed, so nothing is spawned and no user data is read. It writes:

- `tests/Mantle.Core.Tests/Search/LauncherGolden.g.cs`: the fixture, Electron's `build()` rows and sources, and
  `search()` + groups for 1,220 queries (every query in the Electron tests plus prefixes, words and edge cases);
- `src/Mantle.Core/Features/LauncherIndex/SettingsTable.g.cs`: `SETTINGS`, `MANTLE_SETTINGS` and the 144 pages
  the Settings section modules claim.

`node native/tools/parity/launcher/make-golden.cjs --check` exits 1 when Electron has moved on (`GOLDEN DRIFT`).
**Asked of the coordinator:** run it in CI (it needs only node and the repo) so an Electron change to the
ranking or the table fails the native build until the golden is regenerated.

## Asked of other lanes

- **native-r3-core-4 (host):** create a `LauncherService(IndexInputs.ForWindows(), test: Host.Args.Test, log)`
  on the host thread, register `LauncherCommands.Register(bus, new LauncherCommands(service))`, and warm it with
  `service.IndexAsync()` at start (LAU-017). The surface needs `apps.search` / `apps.launch` / `apps.index` on
  the bus and the `theme` event.
- Win tap / Start button / Alt+Space toggle: the host's `toggle "launcher"`. Win+S / Win+R modes are part 2.

## Deviations (proposed)

- Settings claims come from a generated snapshot (`SettingsTable.g.cs`), not by running
  `ui/settings/sections/*.js` at run time (LAU-149, LAU-151): native has no section modules.
- Mantle Settings / Task Manager / Files / Player are not native yet, so their rows open Windows' own page or
  app and say why (Electron does the same when Mantle's is off). Revisit when those windows land.
- URL rows: Electron opens them in Quartz; native part 1 refuses live with plain words (part 2).

## Part 2 (lane native-r3-launcher-2)

- **The AOT cast bug** (`surface launcher: could not be made (at start, hidden and parked): Specified cast is not
  valid.`): the tree came from `XamlReader.Load` + `FindName` casts. In the AOT build an element handed back as a plain
  `object` is wrapped by its runtime class name, and a class the trimmed app cannot find (TextBox and ScrollViewer are
  in no compiled XAML) comes back as a bare COM object, so `(TextBox)` throws. Fix: every element is made in code with
  typed references (`LauncherSurface.Build`, rows as a `Row` record, no `FindName` per selection); brushes are read from
  Tokens.xaml per theme (`LauncherTokens`) and set on a theme change; the TextBox's own hover/focus states are turned
  plain by lightweight styling. UIA ids: `LauncherUia.cs` gives the panel (Group), `results` (List), each row (ListItem,
  ItemStatus "selected") and `hint` real peers, as Electron's roles.
- **Host wiring** (App.xaml.cs, one commented block before `StartSurfaces`): `LauncherService` + `LauncherCommands`
  (`apps.index`/`apps.search`/`apps.launch`), `IndexAsync()` at start. A `--test` run uses
  `IndexInputs.ForTestRun(MANTLE_TEST_LAUNCHER_DIR)`: only that scratch fixture (make-golden.cjs's layout, plus
  `powercfg.txt` / `store.txt` fakes), never the machine's Start Menu, profile, Store list or powercfg; unset = only the
  built-in rows. Plus one line in `OnLaunched`: the bar's `Closed` runs `Quit(...)` (the ONE shutdown): with the
  launcher parked, the bar is no longer the last window, so WinUI's last-window exit never came (UI test
  `Close_and_kill_leave_no_process_behind` caught it).
- **TestQuiet:** a `--test` launcher is `WS_EX_NOACTIVATE` and is shown with `AppWindow.Show(false)`; quiet (no
  `MANTLE_TEST_VISIBLE=1`) it is also layered alpha 0 and click-through. `MANTLE_TEST_LAUNCHER_KEYS=1` (with
  `MANTLE_TEST_VISIBLE=1`, runner only) lets a UI test give it the keyboard (activated like live, query focused).
- **Search timing:** a lone keystroke searches at once; keys within 12 ms of each other are folded into one search 12 ms
  later (Electron's queueSearch waits 12 ms on every key; a WinUI timer rounds 12 ms up to a 15.6 ms tick, which put
  native behind Electron on the first run). The log has `first frame with rows N ms after the open` (every open) and,
  in `--test`, `typed "q": n row(s) on screen N ms after the keystroke` (TextChanged to the next
  `CompositionTarget.Rendering` after the rows).
- **UI tests** `tests/Mantle.UiTests/Launcher/LauncherTests.cs` (scratch fixture: 4 bare `.lnk` files in both roots).
- **Open speed against an older commit:** `tools/parity/launcher/ab-open.ps1 -Base <full sha>` builds both on one runner and
  starts them in turn; two `launcher` stage runs on two runners differ by more than a change does. Run 50961045469 (1bc40644
  against 7dfbcac1, 48 opens each): first frame median 9.4 / 9.4 ms, rows ready 7.5 / 7.3, key to rows 7.0 / 6.9.
- **Parity:** `tools/parity/launcher/run-launcher.ps1` (+ `electron-launcher.mjs`, `uia-set.ps1` written at run time):
  golden `--check`, optional `-Ui` (launcher + surface-host UI tests), then per theme Electron then native with the
  same fixture and query (`steam`), 5 opens each, the query set letter by letter, the page grabbed, SSIM, pair image
  `native/out/parity/launcher/<theme>/launcher-pair.png` (Electron above, native below), `LAUNCHER-PARITY` /
  `LAUNCHER-LATENCY` / `LAUNCHER:` lines. A `--test` Electron launcher is a FRAMED window (title bar + menu), so its
  page (innerWidth x innerHeight) is what is grabbed.
- **make-golden.cjs:** `--fixture=<dir>` writes only the fixture; `--check` compares row ids by first appearance
  (an id hashes the row's full path, and the fixture is in a fresh temp folder each run, so the old check always
  drifted). **For the coordinator:** add `node native/tools/parity/launcher/make-golden.cjs --check` to ci.ps1's
  `unit` stage (node only, ~2 s); today it runs only inside run-launcher.ps1.

First numbers (run 42388736155, 1920x1080 at 100 %, query `steam`): SSIM light 0.8295, dark 0.5864 (not masked).
Open-to-first-frame median native 6.9 / 7.1 ms vs Electron 49.2 / 18.2 ms (light / dark); keystroke-to-rows median
native 19.9 / 15.4 ms vs Electron 17.1 / 15.2 ms (that run still had the 12 ms timer on every key; the leading-edge
change is in the next commit). Electron's open is measured from `mantle.call('launcher.show')` in its page (IPC,
main's prepare and backdrop, show); native's from `Show()` on its UI thread (the second start's pipe and the host hop
are not in it). The SSIM is confounded: a `--test` Electron launcher is a framed OPAQUE window, so its 10 px margin is
black and, in dark, its pane sits over black ("The see-through effect is off: Mantle could not picture the screen
behind this window" in its footer); native's pane is see-through over the wallpaper. A fair next step: a second pass
over a solid black desktop.

## Part 4 (lane native-r4-launcher)

- **Keystroke latency.** Before (run 42388736155 era, 2026-11-07): light native 26.9 / 28.0 / 31.8 / 10.8 / 29.0 ms per
  keystroke (median 28.0) vs Electron 18.7; dark 16.5 / 14.1 / 15.6 / 9.1 / 29.5 (15.6) vs 17.4. The split (~10 vs ~28)
  was one frame: TextChanged is posted after the edit, then `apps.search` hopped to the host thread and back, then every
  row was made anew (~100 elements and ~10 brushes a row). Now: the search starts in **TextChanging** (synchronous with
  the edit); the host's index is searched on the UI thread (`LauncherSurface.Service`, set in the host's launcher block:
  `LauncherService.Search` reads one immutable snapshot, thread-safe; the bus stays the fallback before the index exists);
  rows and headings are **pooled** and refilled in place; token brushes are cached. After (run 42770736122): light
  16.4 / 5.6 / 5.7 / 5.3 / 2.9 (median 5.6) vs Electron 22.1 / 19.4 / 19.7 / 16.9 / 15.7 (19.4); dark 16.9 / 5.8 / 5.9 / 5.6 /
  3.2 (5.8) vs 21.6 / 18.3 / 17.3 / 16.1 / 15.7 (17.3). Native's clock now starts at TextChanging (earlier than before).
  The test log line adds `(search N ms, rows N ms)`.
- **The intermittent "Down did not move to row 2"** (run 42767060451): a second search for the same text (a burst's
  first key searched at once and read the whole text; the debounce then searched it again) landed after the arrow and
  reset the selection. Now a repeat of the queued text is not searched, an answer for the query already on screen keeps
  the selected row, and an arrow / Tab / Enter first runs any search the debounce holds. UI test
  `A_key_right_after_typing_acts_on_the_rows_for_what_was_typed` (5 rounds, Down with no wait after the last letter);
  `tools/parity/launcher/repeat-keys.ps1 -Times 5` ran both keyboard tests 5 times: 5 of 5 (run 42770736122).
- **Icons and glyphs.** `LauncherService.IconSource` (host block: an `IconResolver` on the sidecar's `icon` / `app`, its own
  cache) fills every non-Mantle app row 8 at a time after the index is published; rows never wait for icons (better:
  Electron's build waits up to 4 s), an open re-asks rows still without one, and the apps source says
  "icons unavailable: ..." only when the sidecar could not be asked. Store icons are asked like the rest (Electron probes
  one first: not ported). `LauncherGlyphs` draws Electron's GLYPH table from its own SVG path data (a small SVG path
  parser into PathGeometry) and the footer's warning triangle. Decoded pictures are cached per data URL.
- **Glass.** `LauncherLook`: light = the screen behind the pane captured before show (`Native/Backdrop.Grab`), blurred
  12 px + saturate 1.5 off the UI thread, faded in over 150 ms; dark = the Windows wallpaper (SPI_GETDESKWALLPAPER) decoded
  once per file and display, cut as Fill, blurred 5 px, dimmed a fifth; no picture = the footer line "The see-through
  effect is off: ..." with the reason as its tooltip. The light `--lg-shadow` is one bitmap per size (three Gaussian
  layers, empty under the pane). Unfold on open (left half to whole from the centre hinge, 289 ms on
  cubic-bezier(.4,0,.1,1), a dim on the leaf fading over the last 15 %), fold on close (340 ms on (.9,0,.6,1), then the
  hide; a 490 ms timer if no frame lands); Windows' "Animation effects" off = 120 ms cross-fades. Not drawn: the leaf blur.
- **Focus line** sits on the divider's own row (it was 1 px below) and shows while the query has focus (Electron's
  inactive --test window shows it too).
- **Parity.** The dark pass now runs over a solid black desktop (`-DarkDesktop solid`, default; `wallpaper` for the old
  pass): the fair pass. The script resets the runner desktop (tools/desk/desk.ps1 -Reset) before each theme (run
  42769793275 had the runner's own console over both launchers) and reads run-ui's `UITEST:` line. Run 42770736122:
  SSIM light 0.8359, dark 0.7935 (pairs looked at: the Files group is the main gap in both; the native caret shows in dark).
  Open-to-first-frame median native 24.1 / 3.9 ms vs Electron 45.6 / 29.1 (light now includes the screen capture).
  Final full CI on native/main 960bc48 (run 42772697675, `NATIVE-CI: ok (10 ok)`): launcher SSIM light 0.8586, dark
  0.8170; keystroke-to-rows median native 5.7 / 5.9 ms vs Electron 16.3 / 16.8; open 30.3 / 4.4 vs 47.4 / 29.7.
  Run 42775195512 (UI 6/6, keyboard tests 6 of 6 rounds) scored lower (0.7903 / 0.6669) because a Windows "System
  Properties" paging-file dialog stood over both launchers on that runner (seen in both pairs; not a launcher gap):
  desk.ps1 -Reset does not close it.

## Part 5 starts here

Gaps (not masked): the **Files** group (Electron shows it with "Windows Search is turned off..." on the runner: needs the
sidecar `search.files` and the group status lines, LAU-069/070); the leaf blur of the unfold; the light picture's ~4 fps
refresh while open; the dark readability guard (LAU-035); click-through during the fold and the keyboard hand-back
(LAU-026/029). Then: query memory (90 s), search/run/quick modes, power rows with confirm, file rows, calculator,
keyboard-refused note, blur-closes, profile command launch in Windows Terminal, URL launch through Quartz; UI tests for
PageUp/PageDown, Tab, a held Enter, scroll-into-view, reduced motion.

## Part 6 (lane n-launcher-surface): what it does, not how it looks

The gaps of part 5 are closed except Run mode. Decisions live in `src/Mantle.Core/Features/Launcher/` (pure, unit tested);
the surface's partial files only carry them out:

| File | What |
| --- | --- |
| `LauncherSurface.Modes.cs` | apps / search / quick mode, the box's words. **Run mode's seam:** `SetMode` and `LauncherMemory`'s mode names; nothing else knows about Run |
| `.Keys.cs` | the keyboard check, its note, the hand-back, the outside-click watch, the background index rebuild, re-centring |
| `.Notes.cs` / `.Files.cs` / `.Acts.cs` | the footer and notes; the Files group; launch, copy, open, power rows |
| `.Clear.cs` | `ClearRoom`: right after every show (and a move while up) the window's own surface is filled with black (alpha 0): white left in it showed as bands in the shadow's room. A fill before the show does nothing, a hidden window has no surface |
| `BarWindow.Start.cs` | the Start button |

Behaviour worth knowing:

- **The Start button's press closes an open launcher before its click arrives** (the launcher loses the keyboard). `SameClick`
  keeps that click from opening it again (Electron: `lib/surface-gate.js`).
- **Without the keyboard** a click outside and Esc are read from the key state every tick, low bit included, or a quick tap
  between two ticks is missed.
- **Win+S over an open launcher keeps what is typed** (as Electron does); the 90 s of the query memory is a unit test.
- **The same action on the same row fires once per 500 ms** (`FireOnce`): a test that presses Enter twice has to wait.
- **"Nothing matches" cannot be reached on screen:** the web row is always there for typed text.
- **No screen picture exists in the islands look,** so the rows about taking, hiding from, waiting for and guarding one are n/a.

Test traps: `Mouse.MoveTo` (a cursor jump) reaches WinUI as no pointer event, so tests use the rig's `PointTo`; the box's
placeholder is read from its help text; without a sidecar the footer always says the helper stopped.

## Part 7 (lane n-launcher-run): the Run line (Win+R)

| File | What |
| --- | --- |
| `Mantle.Core/Features/Run/RunLine.cs` | what a typed line means: variables, program and arguments apart, folder / address / Settings page / file; the history merge; completions; Windows' error codes in words. Pure; the disk is handed in |
| `.../Run/RunExec.cs` | carries a decision out: dry run, `run.resolve` and `run.exec` on the sidecar, the wait for the administrator prompt |
| `.../Run/RunFeature.cs` | the module `run`: `run.history`, `run.complete {typed}`, `run.exec {line, admin}` (Electron's names and shapes), Win+R, and the probe that gives Win+R back to Windows |
| `Mantle.Core/Features/Launcher/RunPage.cs` | what the launcher shows in Run mode: rows, footer, notes, a failure that comes back once |
| `Surfaces/Launcher/LauncherSurface.Run.cs` | draws it |

Behaviour worth knowing:

- **Win+R goes back to Windows' own Run box** when Run is off, when the launcher cannot open, and when the sidecar is too old
  to know `run.exec`. Passing trouble with the probe (a timeout, a restart) keeps it.
- **A run closes the launcher at once.** An answer that is a failure opens it again with the line and the reason, once; if the
  launcher is open in another mode by then, the failure waits for the next Run.
- **`--test` starts nothing** and never reads Windows' own Run history, so a test's screenshots cannot hold a person's lines.
- **The log holds the kind of line and the outcome, never the line** (Electron logs more).
- **A folder opens in File Explorer, with a note,** until Mantle Files is in the native build; then the same code uses that.

Test traps: a name shared with another Core namespace only shows on the runner (`RunKind` was taken by `Mantle.Core.Args`);
the wait on a sleeping share is a `ManualTime` timer, so a test has to wait until the timer exists before it moves the clock.
