# Mantle Player

State: the player and its window are built. The logic is tested in Core; the UI tests are written and wait for their first cloud run (the ledger rows say which).
Code: `src/Mantle.Core/Features/Player/`. Tests: `tests/Mantle.Core.Tests/Features/Player/` (`PlayerKit` is a whole player with made-up files).

## What a file is
- `PlayerReader.Read(path)` gives its parts: `.Probe()` (container, tracks, length), `.Tags()` (title, artist, cover).
- `PlayerVerdict.Of(probe, windows)` says whether it plays, in part, or not, and why. `ErrorWords` words an engine failure. `WindowsCodecs` asks Windows.
- `PlayerSubtitles.Beside(video)` and `.Load(path)`: `.srt` and `.vtt` next to the video.

## What the window uses
- `PlayerModel(backend, engine, window, clock)`. `Changed` names the parts to draw again (`PlayerPart`). `StartAsync` once, `CloseAsync` when it closes.
- The window implements `IPlayerEngine` (Windows' media player) and `IPlayerWindow` (size, full screen, file picker). It hands events back through `EngineOpened`, `EnginePosition`, `EnginePlaying`, `EngineEnded` and `EngineFailed`, always with the token `Load` was given: an old token is ignored.
- What to show: `NowShown`, `Cant`, `Notice`, `Toast`, `Menu`, `Session`, `SubtitleLine` (next change at `SubtitleNext`), `MusicEmpty`, `VideosEmpty`, `LibraryNote`, `DropText`, `SaveDialog`, the `...Title` and `...Text` words.
- What a press does: `PlayPause`, `Next`, `SeekDrag` then `SeekDrop`, `ToggleMenu`, `Key(vk, ...)` with a `KeyPlace`, `VideoClick`, `DropAsync`, `ToastAction`, `Stirred` on mouse movement.
- `PlayerWindowRules`: sizes and places of the normal and mini windows.

## The window (`src/Mantle.App/Surfaces/Player/`)
- `PlayerSurface` holds `PlayerShell` (the feature's `IPlayerShell`) and makes one `PlayerWindow` when something opens the player. Closing destroys it.
- `PlayerEngine` is Windows' `MediaPlayer`. Its events come back on the model's thread with their token. Closing waits until the file is let go of (3 s at most).
- `PlayerSession` tells Windows' media overlay the title, artist and cover, and hands its buttons to the model. A test copy tells nothing.
- `PlayerWindow` is the frame; `.Chrome` title bar, rail, cards over the rest; `.Transport` the bar; `.Views` the five views; `.Keys` the keyboard. It decides nothing: `Render(parts)` draws what the model says changed.
- Minimized it draws nothing; what changed meanwhile is drawn when it is back. The time moves on the engine's own events.
- Inks: `Lv*` as every window. `PlStage`, `PlOnStage`, `PlOnStage2`, `PlOver`, `PlCue`, `PlOverEdge` in `Theme/Levitate.xaml` are the picture's: near-black ground and white ink in both themes.
- A file handed to a window that closes before it started opens in the next one. After two windows in a row that never started, the file is let go of and the health line says why.
- UI tests: `tests/Mantle.UiTests/Player/`. They make their own tones and a flat-colour film. Automation ids: `src/Mantle.App/AUTOMATION.md`.

## The feature
- `PlayerFeature(Host)`: `App.xaml.cs` passes an `IPlayerShell` in `Host.Shell` (show, close, load, library changed, window actions). That line switches on the launcher row, the bar pin, Files' Open with and `--open=player --play=`.
- `PlayerBackend` is the `IPlayerBackend` the model gets. All `player.*` commands go through it, on one thread. Options: `folderQueue`, `resume`.
- Places are saved 15 s after the first change, at once on pause, close and stop. They live under `places`: Electron used `resume` for both the places and the switch, so each wrote over the other. Electron's old places are still read.
- The last window place is `bounds` (`x`, `y`, `w`, `h`, screen pixels), kept by `player.place`.
- Saves to `features\player.json`, `player-library.json`, `player-covers/`, `player-thumbs/`. No file name or path goes to the log.
- A test run reads only `MANTLE_PLAYER_TEST_ROOTS`, and Show in Files and Open with only say what they would do.

## Default apps
- `PlayerDefaults` works out the entries, the undo and the roll-back against `IPlayerRegistry`. Only a made-up registry exists: every call from the feature is a preview.

## Owed
- The first cloud run of the UI tests: filter `Mantle.UiTests.Player`.
- One try on a real screen: a film with its sound, Windows' media overlay and media keys, the Open and Open with boxes, a drop, the mouse arrow going away in full screen, a second screen.
- Default apps: a real registry writer and the Settings card, on the owner's word.
- Built-in subtitle tracks are named, not shown, as in Electron.
