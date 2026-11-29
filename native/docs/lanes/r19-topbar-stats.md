# Lane r19-topbar-stats (2026-11-28)

The owner, running native r19 live: the dark island behind the top bar's stats (CPU / RAM / GPU / NET / PING) goes,
"like the old Mantle". A single exception from the CEO: the Mantle Engineer makes this Mantle.App change (it is
normally the Windows Desktop Engineer's area).

- The stats have no island. `TopBarSurface.Islands.cs` `OnGround` hosts them in `topbar.stats`, a bare grid in the
  island's place and size (IslandH, VAir, PadX), so the menus room and the tools island do not move. It has no
  LevitatePanel, so no frost, dim, film, separation or hover sheen. Its background is clear, it has no radius, and it
  is still hit-testable.
- The ground under the stats stays the picture x (1 - Dim) (look-sync v2 "The ground has no raise"). The stats keep
  LvBarInk / LvBarInk2 and warn LvBarWarn. Nothing else helps them read: no tint, shadow or halo.
- Electron's readability for the bare bar is not a text treatment. It is a raise of the whole strip: a tint solved so
  ink-2 reads >= 4.5:1 over the brightest pixel, floored at --lg-fill-bar .50 (ui/topbar/topbar.css,
  ui/topbar/topbar.js solveTint), and look-sync v2 forbids that on native's ground. Any readability aid waits for the
  Product Designer's spec and the Engineering Manager.
- Two islands remain: the menus and the tools. The right-hand buttons island waits for the Product Designer's verdict.
- Tests: TopBarIslandsSpecTests (two islands; a bare stats host with no levitated layers), the UI tests
  TopBarIslandsTests and GlassSurfacesTests (topbar.stats in place of topbar.island.stats; no "levitate top bar stats
  island" line).
