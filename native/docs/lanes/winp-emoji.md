# Lane n-winp-emoji: the Win+P pop-up and the emoji panel

Branch `native/n-winp-emoji`. Rows PROJ-001..062 (docs/parity/apps.md) and EMO-001..050 (docs/parity/launch.md).
The emoji catalogue, search and saved picks are older: see `r9-clipemoji.md`.

## What is built

- `Mantle.Core/Features/Project/`: `ProjectCore` (rows, words, place, tile: pure) and `ProjectFeature` (Win+P, reads, the switch, the keep question).
- `Mantle.App/Surfaces/Project/`: `ProjectSurface` (window, made on the key and closed after), `.Keys`, `.View`, and `ProjectUia`.
- `Mantle.Core/Features/Emoji/EmojiFeature`: Win+. and Win+;, the key watch, typing or copying a pick, the per-app row.
- `Mantle.App/Surfaces/Emoji/`: `EmojiSurface` (window, kept 2 min), `.View` (search row, tabs, foot), `.Grid` (cells), and `EmojiUia`.
- Quick settings: the Project tile opens the pop-up, else Windows' own panel, and says which.

## Rules that must stay

- Displays are switched only by the helper (`sysdisplay.*`); no `SetDisplayConfig` in native code. The 15 s way back is the helper's timer. Mantle never puts back a second time; with no word from the helper it reads and says what is so.
- A press is never lost: when the pop-up cannot open, the feature presses Windows' own Win+P, and the chord goes back to Windows.
- The emoji panel never takes the keyboard while the helper watches the keys. Only without the watch does it take it, and hand it back.
- A pick is typed once. If that fails it is copied and said, never sent twice.
- No picked emoji, search text or app name goes into a log. Per-app picks are by exe file name, in `features/emoji.json` only.
- Only the cells in view exist (`EmojiSurface.Grid`), and they are reused. A cell is never made per item.
- The display watch of the pop-up is a `DisplayArea` watcher. Do not use `ShellWatch`: its window has the same title.

## Wiring

`App.xaml.cs` has one `Configure` line for the pop-up. Both surfaces are found by their `[Surface]` attribute.
Skin-tone dots are the tokens `LvEmojiTone0..5` in `Theme/Levitate.xaml`. The emoji names' licence is in CREDITS.md.

## Tests

Core: `Mantle.Core.Tests/Project`, `/ClipEmoji`. UI: `Mantle.UiTests/Project`, `/Emoji`. Ids: `project.row.<mode>`, `project.keep`, `emoji.cell.N`, `emoji.q`.

| Variable (`--test` only) | What it does |
|---|---|
| `MANTLE_TEST_PROJECT` | made-up displays stand in for the helper; nothing is sent |
| `MANTLE_TEST_PROJECT_KEYS` | `1`: the pop-up takes the keyboard; `refused`: it acts as if Windows refused |
| `MANTLE_TEST_EMOJI_KEYS=1` | the emoji panel takes the keyboard itself |
