# Lane notes: native-r18-topbar-islands (the top bar in the islands look)

Branch `native/r18-topbar-islands`, from `native/r17-combined` (4d8bae8e). Spec: look-sync CONTRACT v2, "The ground has no
raise" (the top bar's strip is the picture x (1 - Dim) and nothing else; readability raises are for islands only), and
the approved prototype apps-r3/mantle-bar `panels/top.css` / `top.js` and `look.css` (light-mantle's top files are the
same). Only the top bar changes; the dropdowns keep their look. `MANTLE_TEST_GLASS=electron` keeps the strip as it was
(the Electron screenshot pairs).

## 1. The ground (commit 1, can merge alone)

| File | What |
|---|---|
| `Mantle.App/Shell/Glass/GlassTint.cs` | pure: `For(shared, ground, raise)`: the ground gets exactly the shared Dim (words "the ground: Dim only, no raise"), the guard is not asked; anything else gets `raise()` (NativeGuard.ForWindow) as before. `Rgb(ground, dark, ...)`: the ground is rgb(9, 10, 11) in both themes (it was black until 12-29: the apps lay this, so black drew a line under the bar), others keep the wash colours (dark rgb(9, 10, 11), light white) |
| `Mantle.App/Shell/Glass/GlassLayer.cs` | a `bool ground = false` constructor option; `Tinted()` goes through GlassTint |
| `Mantle.App/Surfaces/TopBar/TopBarSurface.cs` | `MakeGlass` passes `ground: true` (the only caller that does) |

The log line: `glass top bar: painted the desktop still (...): ...; tint dark 0.30 (the ground: Dim only, no raise)`.
Before, a bright still raised it over the bar's 140 DIP band (e.g. 0.30 to 0.64), a seam against every app's frame.
Every other GlassLayer user (pop-ups, the top bar's menus, OSD, toasts, GlassBox users) is unchanged.

## 2. The islands (commit 2)

`TopBarSurface.Islands.cs` builds three `UiaGrid` islands in the strip, each with one `LevitatePanel` whose `Layers` it
adds in order (as `BarWindow.Islands.cs`): `topbar.island.left` (the Mantle mark, the app's bold name, its menus),
`topbar.island.stats` (the stat cells, or "stats paused", and the note), `topbar.island.tools` (timer, notes). Placed
(`Place(hwnd, el, dark)`) on every island size change, window move, show and theme; down on hide, released on destroy;
the hover sheen from the pointer. Numbers in `TopBarIslands.cs` (pure, pinned by `TopBarIslandsSpecTests`):

| Prototype (top.css / look.css) | Native |
|---|---|
| band 12 from the top and sides, islands 32 tall, buttons 28 | sides 12; Core's band is 28 DIP (`TopBarRules.BarDip`, the app bar it reserves), so islands 24 tall at 2 DIP from the top (2 DIP of ground above and below), buttons 20 (2 inside the island, as 28 in 32) |
| gap 6 between islands, island padding 0 4, gap 4 | the same |
| `.btn` padding 0 8, radius 8; `.tb-tool` 28 wide; island radius 12 | the same (12 on a 24 DIP island is a full round end) |
| type: titles 13, stat key 11 / 600 / .02em text-2, value 12; glyphs 16; bold name max 240 | the same, both themes |
| inks: text, text-2, fill-1 hover, fill-2 open, the accent | `LvBar*` through `IslandsInk` (LvBarInk, LvBarInk2, LvBarWarn, LvBarFillHover, LvBarFillOn), the islands accent for the focus ring; a disabled title is text-2 (never text-3) |

The light bottom line is drawn only over the plain fill (no still); over the picture the ground is nothing but the
dimmed picture.

## 3. Tests

- Unit: `GlassTintTests` (the ground on a bright still is exactly Dim and the guard is not asked; a non-island user on
  the same still keeps the raise; the colours; only TopBarSurface passes `ground: true`), `TopBarIslandsSpecTests`
  (every number against its CSS line, the host's layers and inks), `LevitateLiftTests` (the host list now has
  `TopBarSurface.Islands.cs`).
- UI: `TopBar/TopBarIslandsTests.cs` (the three islands by id, their place in the band, every control in its island,
  the light and dark inks; the electron face has none), `Glass/GlassSurfacesTests.cs` (both themes over a fixture still:
  the ground words at exactly Dim, never "raised to", black at Dim on screen where no island is, each island's frost).

## Not matched / not done

- The prototype's 12 DIP of air above the band and its 32 DIP islands: the band is Core's 28 DIP (changing it is
  `TopBarRules.BarDip` and the app bar's reserved size, Mantle.Core, not this lane).
- The float shadow under the islands (`--float`): the window is the 28 DIP band, so it would be cut at its bottom.
- The islands' first-load rise and the show / hide slide (`.tb.off`): the bar keeps its own show and hide.
- The dropdowns (`.tb-dd`, radius 14, rows 36) keep the earlier menu look.
- Never seen on screen: checked only by the cloud runs' UIA, logs and pixel checks.
