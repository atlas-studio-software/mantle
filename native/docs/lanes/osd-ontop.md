# Lane notes: volume and brightness pop-up, Always on top

Parity rows: launch.md `OSD-*`, apps.md `ONTOP-*`. The halves share one edit, `say` in `GlassLayer.Moved`: joining only
Always on top needs that too. The Electron source is the spec.

## Volume and brightness pop-up: what was missing

- **The open panel** (`Core/Features/Osd/OsdApps.cs`, `App/Surfaces/Osd/OsdSurface.Apps.cs`): each app that plays sound
  with its own level and mute. Read when it opens and every 1.5 s after an answer; closed, no timer runs.
- **Brightness** (`BrightWatch.cs`): the sidecar's watch goes on and off with the feature; off puts every Windows pop-up
  it parked back. A screen with no brightness is said as that.
- **A pop-up that breaks gives the keys back** (`OsdPage.cs`): each show must be answered with what was drawn. No answer
  in 2 s: the volume keys are Windows' own again, the window is made again, and an answer takes the keys back.
- **The level** (`OsdRange.cs`) and **the place** (`OsdSurface.Place.cs`): over the bar, gliding with a bar that comes and
  goes. The window is only the pane and its 18 DIP shadow margin, so it needs no window shape (Electron's was large).
- `GlassLayer.Moved(say: false)`: a glide moves the glass many times a second and must not write a log line each time.

## Always on top: what was missing

- `ontop.toastGone` takes the pop-up down at quit; `toastError` in `ontop.state` says why a pop-up could not be drawn.
- A pin that lands while the feature is being switched off comes straight off again.
- A fault in Mantle's own call reached the screen as its raw text (`ScopedPlatform` turned a throw into the reply
  `"<verb> threw: ..."`). `ScopedPlatform` now answers in plain words for every feature (`PlatformWords.Fault`); the log
  gets the kind and the codes, never the text.
- The pop-up (`OnTopToastSurface.cs`) follows the design: glyph, words, reason or hint; it is raised at every show and
  its window is destroyed after 30 s unused.
- The 2 s check runs on a `TimeProvider` and only while something is pinned; a test moves the clock by hand.

## Traps

- `FireChord` works in `--test` only; a Core test of the live path uses `RouteChord(chord, "hook")`.
- `--test` never pins a real window (the sidecar is passive). The UI tests draw a made-up result:
  `MANTLE_TEST_ONTOP_SHOW={json}`; `MANTLE_TEST_ONTOP_DRAWFAIL=1` makes one draw fail.

## What only a real run can show

- UI tests written, never run: `UiTests/Osd/OsdPanelTests.cs`, `UiTests/OnTop/OnTopToastTests.cs`.
- By hand: the volume keys with the pop-up killed; the brightness keys on a laptop (Windows' own pop-up parked and put
  back); a full-screen game; a second display and a display change; a click on the shadow margin reaching the app below.
- By hand: Win+Ctrl+T on an app run as administrator, a hung app, a Store app and an app that puts itself on top.
