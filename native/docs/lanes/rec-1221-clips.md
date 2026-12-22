# Lane rec-1221, clips part: Clips core and the GIF first frame

Branch `native/rec-1221`. Rows CLIPS-001..114 and SHOT-419..432 in docs/parity/apps.md.
Written without a .NET SDK; built and tested in cloud run `20261222-043332-d8229d` at 32299411 (build ok, unit 2391 of 2391, ui 42 of 43 passed, 1 inconclusive: no sound device there). A row is `tested` only when passed tests cover all of it; the others say which part no test covers.

## What is built

`Mantle.Core/Features/Clips/`:

- `ClipsMp4.cs`: the lossless MP4 cutter and the quick reader of length and size (from `_clips-mp4.js`).
- `ClipsCore.cs`: pure rules (from `_clips-core.js`): names, days, sizes, routes, who may be recorded, panel place, trim names.
- `ClipsFiles.cs`: the seams. `IClipsFiles` (disk, folder watch) and `IClipsSurface` (the two windows, for the surface job).
- `ClipsEngine.cs`: Win+G, recording state, microphone, rest, start and stop.
- `ClipsLibrary.cs`: the other half of the engine: list, thumbnails, trim, copy, share, delete, undo, the watch.
- `ClipsFeature.cs`: `[Feature("clips")]`, the commands, and `ClipsFeature.Configure(Host)`.

`Mantle.Core/Imaging/GifFirstFrame.cs`: the first frame of a GIF as pixels (from `lib/gif-frame.js`). Nothing calls it yet.

## Rules that must stay

- Mantle records nothing itself. Record asks the sidecar for ONE Win+Alt+R (`record.keys`). `ClipsCore.RecordPlan` refuses for a
  game, exclusive full screen, rest, the desktop and Mantle; the sidecar refuses the same cases again. Keep both.
- A `--test` Mantle always sends `dryRun:true`, and never reads the user's Captures folder.
- Idle and rest cost nothing: no timer, poll or watch unless a recording runs, the gallery is open or Win+G is lent out.
- A clip's name is a window title, so it never goes into a log line.

## Wiring

App.xaml.cs, block `clips wiring (lane rec-1221)`: `ClipsFeature.Configure(...)` with the surface bridge, the data root and, in a
`--test` run only, three seams from the environment. Without a surface, Win+G stays Windows' Game Bar and the feature says so.

## Commands (`clips.*`)

A failure is `ok:false` with the reason as the error and as `why`.

| Command | Arguments | Reply |
|---|---|---|
| state | | `rec{on,since,pending,by,why} app plan{can,how,why,game} mic screenrec now last{name,kind,title,at,thumb}` |
| record | | the state; also `stopping`, `dryRun`, `would` |
| mic | on | `mic dryRun note` |
| panel | via | `to` (panel or gamebar) `ms cold seq why` |
| painted | seq, how | `ms` or `stale` |
| size | h | |
| close | why | |
| open | name, from | `made` |
| win | op (close, min, max) | `maximized` |
| list | filter | `folder items[] groups[{label,names}] counts{all,video,image} recording watching watchWhy` |
| thumbs | names (60 at most) | `thumbs{name:path} whys{name:reason}` |
| trim | name, startMs, endMs | `name lossless reencoded why startMs endMs ms` |
| copy, share | name | |
| delete | name | `undo` (a token, or null) |
| undo | token | `name` |
| folder | | |

Events: `clips.state` (the state; on an open also `open:true` and `seq`), `clips.hide {why}`, `clips.changed`,
`clips.focus {name}`, `clips.encoding {name,pct}`.

## The two windows

`Mantle.App/Surfaces/Clips/`: `ClipsSurface` (`[Surface("clips")]`) owns `ClipsPanel` (Win+G) and `ClipsGallery` (`.List`: the
list; `.View`: one open clip). `ClipsBridge` is the engine's `IClipsSurface`, `ClipsRange` a slider UI Automation can read and set,
`ClipsUi` the shared drawing. Neither window exists while closed; the panel's is kept 90 s, the gallery's is destroyed at once.

Ids: `clips.rec.` card app close rec clock status hint warn mic micnote region last nolast open; `clips.gal` and `clips.gal.` folder
min max close all video image banner empty grid card.N day.N toast undo back prev next title meta bigplay play time seek trimstart
trimend triminfo save reset copy share show delete note bad. (`clips.gal.view` is a plain Grid with no automation peer: use `back`.)
ItemStatus carries a filter's count, a slider's time, and `picture` once a card or a screenshot has one.

There is no drawing for Clips. Choices made from the approved floating look:

- Panel: one card, bottom right, hairline edge; the whole window moves for the lift, so the glass goes with it. The recording dot
  dims with the clock's tick instead of an animation. The last clip's time turns into its date after a day.
- Gallery: maximized is the work area less 12, so it still floats. Window buttons are Mantle's 32 x 32, with no red close.
- Card chips are `LgFillPop` with `LgInk`; the stage is `LgGround`; the recording chip has an `LgDanger` dot; the scrub line and the
  chosen card's ring are `LgAcc`; a reason something failed is `LgWarn`.
- Opening a clip puts the focus on Play (Back for a screenshot); closing fades in 120 ms and gives the focus back to its card.
- Each filter has its own empty words. The player is muted in `--test`.

## Tests

Core: `ClipsFeature` tests, with `Host.TestBin`. UI: `Mantle.UiTests/Clips/` (`ClipsKit` is the shared base; `ClipsPanelTests`,
`ClipsGalleryTests`, `ClipsViewerTests`). Movies come from the sidecar's `clips.synth`; no encoder or decoder is Inconclusive.

| Variable (`--test` only) | What it does |
|---|---|
| `MANTLE_CLIPS_TEST_FOLDER` | the folder listed instead of an empty one under %TEMP% |
| `MANTLE_CLIPS_TEST_BIN` | where Delete moves a clip and Undo takes it from, instead of the Recycle Bin |
| `MANTLE_CLIPS_TEST_FAKEREC=1` | Record waits for a file the test grows; no key is ever sent |
| `MANTLE_REC_TEST_SHOW=1` | the panel is not left out of screen captures |

`--test-chord=Win+G` opens and closes the panel, `--test-surface=show:clips` the gallery. `--test-popwatch` turns on Esc and the
click outside, `--test-popwatch-away` the other app. Run:

    cloudtest --recipe mantle-native-public --timeout 60 --artifacts "native/out/ui/ui.trx,native/out/ui/clips*.png" -- "pwsh -NoProfile -File native/tools/ci.ps1 -Stages build,ui -UiFilter 'FullyQualifiedName~Mantle.UiTests.Clips'"

## Left

- CLIPS-010: in a game rest every surface is destroyed, so Win+G falls back to Windows' Game Bar. Seam: a keep-on-rest option in
  `SurfaceSpec`.
- CLIPS-032: corner banners do not move out of the panel's way.
- CLIPS-061: the launcher's Clips row (`mantle:clips`) opens nothing; `LauncherService.Launch` knows only settings and taskmgr. Seam:
  an `OpenClips` func wired to `clips.open`.
- `GifFirstFrame`: the look-sync does not use it yet.
