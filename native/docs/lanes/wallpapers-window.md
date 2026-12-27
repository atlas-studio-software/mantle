# Wallpapers window: how it is drawn

`src/Mantle.App/Surfaces/Wallpapers/` draws what the model (`Core/Features/Wallpapers/Window`, see `wallpapers.md`) holds in `Show`, and
passes on what he does. Glass, frame, caption buttons, focus ring and controls are those of Files, Task manager and Settings (`LevitatePanel`,
`TaskUi`, `SettingsSurface.SliderStyle()`). No colour of its own: the pictures are the only colour, and the accent marks what is on or first.

| File | What |
|---|---|
| `WallpapersSurface.cs` | the window: open, place, theme, close; joining the model |
| `.Frame.cs` | title strip, news, tabs, chips, the empty library, the stacked layout, keys |
| `.Grid.cs`, `.Pictures.cs` | cards that are used again; pictures at the size shown, off the UI thread, let go when out of sight |
| `.Details.cs`, `.Editor.cs` | the side: the picked one, its settings, when it pauses, From Lively |
| `.Acts.cs`, `WallpaperFileBox.cs` | the menu, dropping files, the file boxes, the browser |

## Opening it
Everything sends `wallpaper.open` with `{via}`: the desktop's menu, the tray, the launcher's row, Settings > Personalization.
`wallpaper.window {action: close|minimize|maximize}` is its buttons; `wallpaper.list` is the listing. One window; its place and size are kept.
It is not on the bar or in the switcher, like Mantle's other own windows (SWI-036). Closing lets go of the model and every picture.

## Sizes chosen here (px at 100 %)
- Window 1100 x 720, at least 760 x 480 (Electron's). Corners 8, header 56, 12 of air round the content.
- Between the grid and the side 16; side 340. At 880 or less the side goes under the grid, without its large picture.
- Cards: at least 196 wide, 12 apart, 6 inside; picture 16:9; 46 under it for the title and one line. The tick is 20.
- Buttons, fields and lines 32; tabs and switches 28; chips 26. Hex field 92, colour 40 x 28. Menu 180 to 340 wide.
- Words: 14 the title, 13 what he reads, 12 what is beside it, 11 a card's second line, 16 a name, 20 the drop card.
- Pictures: 3 are read at once, in widths of 48 px steps, so a small resize reads nothing again.

## Tests
- `tests/Mantle.UiTests/Wallpapers/WallpapersWindowTests.cs` on `WallsWindow`: opens it over a made-up library. Pictures `walls-*.png`.
- In a test run no file box opens: `MANTLE_TEST_WALLS_FILES` (`|` between paths) and `MANTLE_TEST_WALLS_FOLDER` are the answer, and no
  browser opens. The log has `grid: N cards, N drawn, N made, N pictures held`.

## Left
- Dragging files in from another window has no UI test; the model's half has Core tests.
- The window's icon is drawn (`assets/icons/mantle-wallpapers.svg` and `-small.svg`) but `mantle-wallpapers.ico` is not made
  yet: run `node tools/make-icons.js` on a PC with playwright, then link the `.ico` in `Mantle.App.csproj` like the others.
  Until then the window says in the log that it has no icon.
- Web wallpapers: `wallpapers-web.md`.
