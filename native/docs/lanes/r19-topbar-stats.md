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
