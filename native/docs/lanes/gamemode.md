# Game mode (rebuilt 2026-12-26)

A quiet helper. It knows when a game on its list is open, applies what the user chose for that game while it is in front, and
puts it back. A new install chooses nothing, so nothing on the PC or in Mantle changes. Electron's game mode (easing other apps,
freeing memory, lifting Energy saver, resting Mantle, stepping the top bar aside) was deleted, not switched off.

## Rules that must stay true

1. It never slows, trims, pauses, closes or moves a process, and never changes a priority or an efficiency mode.
2. No window of Mantle's closes, no key goes off and nothing gets slower because a game is open. The bar comes up at the edge.
3. Nothing pops up, sounds or takes the focus when a game starts or ends: one log line, the quick-settings row, the page.
4. A game is a program on the list, by exact file name. `javaw`/`java` count only with a window title starting "Minecraft".
   Launchers and anti-cheats are on a "never" list and cannot be added. Full screen or graphics load decides nothing.
5. The value from before is on disk before a change. Only a value that is still the one Mantle set is put back.
6. A failure is said with its reason in the row and on the page.

## Where things are (`Mantle.Core/Features/GameMode`)

- `GameList.cs`: the built-in games, the never list, exact names, Java. `GamePresence.cs`: which game is in front, with the 1.5 s
  guard for a short switch away. A game that ended is over at once.
- `GameKinds.cs`: THE TABLE of what can change. Now: `power` (per game: Change nothing, Best performance, Balanced) and `hold`
  (all games: Mantle's own pop-ups wait). A new kind is one row there with its own read, write and check.
- `GameRestore.cs`: `<data root>\gamemode-restore.json`, v2. A v1 file's power values are still put back; a file that cannot be
  used is kept aside and said.
- `GameModeFeature.cs` (settings, commands, the look at what is open), `GameModeFeature.Settle.cs` (the one place that applies and
  puts back, one run at a time; a failure is tried again every 30 s, 20 times).
- `GameModeView.cs` + `Mantle.App/Surfaces/Bar/GameMode/GameModeRow.cs`: the row. `Settings/Sections/Gaming/GameModePage.cs`: the page.
- `Features/GameWatch.cs`: the one watch. `Now` = known, open games, the one in front, pop-ups held, the list. Everybody else
  listens here; nobody reads the process list for games again.

The look: `gamemode.scan` every 3 s, every 12 s while the focus events come in, at once after a focus change. Off = no looks.

## Settings (`features\gamemode.json`)

`on`, `games` [{exe, name}], `hidden` [exe], `profiles` {exe or `*`: {kind: value}}. The old `auto` counts as the switch until `on` is
there; `liftSaver` and `boost` are ignored. None of the three is ever written.

Commands: `gamemode.state`, `set {on}`, `hold {on}`, `add {exe, name?}`, `remove {exe}`, `restore`, `profile {exe, kind, value}`,
`programs`. Event: `gamemode.state`.

## Who listens

| Who | What a game in front does |
| --- | --- |
| Bar edge (`RevealGate`) | the edge works over a listed game, also in full screen; a hidden pointer or a full-screen video still blocks it |
| Pop-ups (`ToastQueue`) | wait over a full-screen window as always; over a game in a window only when the user asked for it |
| Timer | rings; its notice shows at once, or waits until the game is left when the user asked for pop-ups to be held |
| Esc of an open pop-up (`GameOrRest`) | the key reaches the game too; the pop-up still closes on it |
| Windows kept ready (`KeepReadyWindow.Game`) | none is made ahead meanwhile; one already there stays |
| Spotify | one that died during a game comes back after it; Mantle never closes it. The auto-pause protocol is untouched |
| Hot corners | off over a full-screen game, as before |
| Task Manager | its own "free up before a game" (off by default) starts and ends with the game |
| Top bar, clips, recorder, wallpaper, updates | nothing |

## Tests

- Core, all with fakes: `GameMode/*Tests.cs`, `Features/GameWatchTests.cs`, `Features/Settings/GameModePageTests.cs`,
  `BarShell/RevealGateTests.cs`. No test lists real processes or writes a real setting.
- `--test` is a dry run: nothing is sent to Windows and the restore file is neither read nor written.
  `MANTLE_GAMEMODE_TEST_GAME=<exe,...>` counts programs as games in front while they are open.
- Cloud UI: `Mantle.UiTests/GameMode/*`, the game tests in `BarFrame/Hover*.cs`, `TopBar/TopBarLifecycleTests.cs`. Esc needs
  `--test-popwatch`: quick settings has no focus, so Esc reaches it through the pop-up watch only.

## Left

- Nothing has run against a real game or a real power mode.
- `RestCoordinator` (Mantle resting) has no caller but `--test-rest` any more.
