# Lane r19-topbar-stats (2026-11-28)

The owner, running native r19 live, sent two screenshots. The dark islands behind the top bar go: first the stats
(CPU / RAM / GPU / NET / PING), then all three (the menus with the app's name and its menus, the stats, and the
buttons). Everything is drawn straight on the bar, "like the old Mantle". This is a single exception from the CEO: the
Mantle Engineer makes this Mantle.App change, which is normally the Windows Desktop Engineer's area.

- No islands. `TopBarSurface.Islands.cs` `OnGround` puts each group in a bare grid: `topbar.menus`, `topbar.stats`,
  `topbar.tools`. Each grid keeps the island's place and size (IslandH, VAir, PadX, the 12 DIP sides, the 6 DIP gaps),
  so no control moves.
- A grid has no LevitatePanel, so it has no frost, dim, film, separation or hover sheen. Its background is clear, it
  has no radius, and it still takes clicks.
- No file in `Surfaces/TopBar` makes a LevitatePanel now, and the log says "groups (...)" where it used to say
  "islands (...)".
- The ground under the groups stays the picture x (1 - Dim) (look-sync v2 "The ground has no raise").
- The words keep LvBarInk / LvBarInk2 / LvBarWarn. A button keeps its own hover and open fills (LvBarFillHover,
  LvBarFillOn).
- Nothing else helps the words read: no tint, shadow or halo.
- Electron's readability for the bare bar is not a text treatment. It is a raise of the whole strip: a tint solved so
  ink-2 reads >= 4.5:1 over the brightest pixel, floored at --lg-fill-bar .50 (ui/topbar/topbar.css, ui/topbar/topbar.js
  solveTint). look-sync v2 forbids that on native's ground. Any readability aid waits for the Product Designer's spec
  and the Engineering Manager.
- The geometry is still the prototype's (12 DIP sides, 6 DIP gaps, 20 DIP buttons with 8 DIP padding, 16 DIP glyphs).
  It is not yet Electron's (8 px sides, 10 px between the left and right, 22 px buttons with 9 px padding and a 6 px
  radius, 14 px glyphs, 2 px between the items on the right). Moving to Electron's geometry waits for the PD's spec.
- Tests:
  - TopBarIslandsSpecTests: no LevitatePanel and no island ids; three bare hosts in the islands' place.
  - LevitateLiftTests: TopBarSurface.Islands.cs is no longer a Levitate host.
  - The UI tests TopBarIslandsTests and GlassSurfacesTests: the topbar.menus / .stats / .tools ids, and no
    "levitate top bar" line.

## Per-item ink (2026-11-28, the CEO via the EM t_72eab1; look-sync DRAFT topbar-ink 9905d43)

- Readability on the bare bar is the ink alone. Core `TopBarInk` is pure and tested in TopBarInkTests.
- Each item (menu title, stat, tool, note, "»"), keyed by its automation id, reads the ground under its own x-range.
  The ground comes from `InkGround`: each column's darkest and brightest pixel over the item rows, taken once from the
  decoded picture (`GlassPic.TopRow`), multiplied by (1 - the tint's alpha byte), i.e. by (1 - Dim).
- It wears the light ink (the dark theme's LvBar*) or the dark ink (the light theme's), whichever has the higher worst
  contrast over its inks: ink and ink-2, plus warn for a warn word. It changes side only for a gain of 0.5:1 or more.
- It is decided again on `GlassLayer.Relaid` (the picture, its tint, the theme, a move, plain), on a layout change, and
  when a stat turns warn. It is never decided at rest. A re-drawn item reads its last side (`Ib(id, lg)`).
- Nothing is painted behind an item. No contrast promise: `InkBelowLog` logs the items under 4.5:1 by id, on each change
  and at most once a minute.
- Pictures: `TopBarInkShotsTests` crops the bar over fog-flow.jpg (bright) and night-fjord.jpg (dark), both from the
  repo's public assets/backgrounds, in both themes at Dim 0.20, into native/out/ui/topbar-ink-<bright|dark>-<theme>.png.

## Geometry: Electron Mantle's top bar (2026-11-28, the CEO for the owner via the EM t_c3f11b / t_8d3d81)

The owner: "don't have it there like the old mantle". The prototype's numbers are retired. Every number below is from
~/mantle origin/master **6f5735bb** (`ui/topbar/topbar.css`, `ui/shared/glass-light.css`), read only, and lives in
`Surfaces/TopBar/TopBarIslands.cs`. Electron's page zoom is the monitor's scale, so a CSS px of its bar is a DIP here.
Electron's band is 28 (`topbar.css:14 --tb-h`), the same as native's `TopBarRules.BarDip`. So no number had to change
for native's band, and none rounds differently from Electron's in DIP. Physical-pixel rounding at 125 % / 150 % is
WinUI's layout rounding, as it is for Chromium (not checked side by side).

| Number | Native before (bd374472, prototype) | Native now | Electron master 6f5735bb |
|---|---|---|---|
| band | 28 | 28 | topbar.css:14 `--tb-h: 28px` |
| side padding | 12 | 8 | topbar.css:33 `#bar padding: 0 8px` |
| gap menus to stats | 6 | 10 (the stats host's left margin) | topbar.css:32 `#bar gap: 10px` |
| gap stats to tools | 6 | 2 (the tools host's left margin) | topbar.css:124 `#right gap: 2px` |
| gap between titles | 4 | 0 | topbar.css:123 `#left` (no gap) |
| gap between stats | 4 | 2 | topbar.css:124 `#right gap: 2px` |
| gap between the tools | 4 | 2, plus the timer's 4 | topbar.css:124; :304 timer `margin-left: 4px` |
| host height / place | 24 at 2 DIP | 28 at 0 (the whole band) | topbar.css:122 `#left, #right height: 100%` |
| button height | 20 | 22 | topbar.css:130 `.t height: 22px` |
| vertical centring | 2 + 2 DIP inset | (28 - 22) / 2 = 3 above and below | topbar.css:32 `align-items: center` |
| title padding | 0 8 | 0 9 | topbar.css:130 `.t padding: 0 9px` |
| button radius | 8 | 6 | topbar.css:130 `var(--lg-r-ctl)`; glass-light.css:187 (and :331 in dark) `--lg-r-ctl: 6px` |
| Mantle mark padding / size | 0 8 / 16 | 0 8 / 14 | topbar.css:137 `.t.glyph padding: 0 8px`; :138 `svg 14px` |
| tool padding / width | 0 6 / fixed 28 | 0 7 / auto (7 + 14 + 7 = 28) | topbar.css:303 `.t.tool padding: 0 7px` (beats :137 by order); :138 |
| tool glyph | 16 | 14 | topbar.css:138 |
| "»" padding / size | 0 8 / 14 | 0 8 / 14 | topbar.css:136 `.t.more padding: 0 8px; font-size: 14px` |
| app name, menus: size | 13 | 12.5 light / 13 dark | topbar.css:22 `body font-size: 12.5px`; :280 dark `13px` |
| app name weight | SemiBold | SemiBold (600) | topbar.css:134 `.t.bold font-weight: 600` |
| app name max width | 240 | none (Fit gives way) | topbar.css:134 (no max-width); :116-121 |
| stat padding / key to value | 0 8 / 5 | 0 8 / 5 | topbar.css:145 `.st padding: 0 8px; gap: 5px` |
| stat value figures | tabular (Tabular(), 1239a718) | tabular, now pinned | topbar.css:145 `.st font-variant-numeric: tabular-nums` → Tabular() |
| stat key | 11, 600, .02em | 11, 600, .02em | topbar.css:148 |
| stat value size | 12 | 12.5 light / 13 dark | topbar.css:149 `.st .v` (no size; the body's :22 / :280) |
| "stats paused" | 12 / 0 8 | 11.5 / 0 8 | topbar.css:156 `.paused font-size: 11.5px; padding: 0 8px` |
| the note | 11.5 | 11.5 (unchanged) | topbar.css:160 `.warn font-size: 11.5px` |
| item rows the ink reads | 2 to 26 DIP | 3 to 25 DIP | the buttons' rows (topbar.css:130 + :32) |

- WinUI takes 12.5 as a FontSize, so the stat value is Electron's 12.5 / 13. Nothing forces 12.
- The pins are in TopBarIslandsSpecTests `The_numbers_are_Electron_Mantles_top_bar_on_master` (one assert per number,
  with its line) and `The_menus_stats_and_tools_sit_on_the_ground_with_Electrons_sides_gaps_and_buttons` (the host and
  TopBarSurface.cs use them).
- They replace `The_prototype_numbers_are_top_css` and `Native_fits_the_islands_to_its_28_DIP_band_with_the_prototypes_inset`
  (ProtoAir, ProtoIslandH, ProtoBtnH, Between, PadX, InnerGap, BtnPadX 8, ToolW, Radius, BtnRadius 8, TitleFs, StatValFs,
  Icon, BoldMaxW, BtnInset, VAir, IslandH, BtnH(band)).
