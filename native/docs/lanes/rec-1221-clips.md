# Lane rec-1221, clips part: Clips core and the GIF first frame

Branch `native/rec-1221`. Rows CLIPS-001..114 and SHOT-419..432 in docs/parity/apps.md.
Written without a .NET SDK: until a cloud run is named here, nothing below was compiled or run, and no row is `tested`.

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

## To wire (App.xaml.cs, not this lane)

`ClipsFeature.Configure(new(Surface: <the clips surface>, DataRoot: Host.Paths.DataRoot));` before the features load.
Without a surface, Win+G stays Windows' Game Bar and the feature says so. Without DataRoot, thumbnails go to a temp folder.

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

## Left

- The panel and the gallery (every row marked `todo`, and the part named after `left:` in the half rows).
- `clips.fake` and the `MANTLE_CLIPS_*` variables are not ported; tests use `Host.FakeRecorder`, `Host.Folder` and `Host.Files`.
- The look-sync still does not use the GIF decoder yet.
