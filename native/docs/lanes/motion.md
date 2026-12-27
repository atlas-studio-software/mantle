# Lane n-motion: the shared opening motion and the last small rows

Ledger: UNF-099 to 104, TV-027/038/042, EMO-003/050 (`launch.md`), WIN-008, LOG-018, TRAY-009 (`core.md`), LOOK-064/067
(`shell.md`), SHOT-419, APW-080, MAXF-059 (`apps.md`).

## The hinge

- One class, `Shell/Levitate/HingeMotion.cs`, opens and shuts the launcher and Task View. The launcher had its own copy; Task View
  had none. The numbers and the rule "a newer movement wins, each answers once" are in `Mantle.Core/Look/Hinge.cs`, with tests.
- **It plays only in the Electron look** (`DesktopGlass.ElectronLook`, a test run). The look a user gets keeps what it had: the
  launcher's pop-over and Task View's Levitate lift, the same as Alt+Tab.
- Composition runs it: no frame loop of our own, nothing at rest. A close that gets no frame answers by a timer at 490 ms.
- "Animation effects" off in Windows: a 120 ms fade, nothing moves.
- Left out against `ui/shared/unfold-live.js`: the blurred strips on the moving edge (WinUI has none that is free at rest), the
  short fade at the start of an opening, the 15 % wait before a close starts to cut, and five of the dim's eight stops.

## The pop-up for things Mantle says unasked (WIN-008)

- `Look/ToastQueue.cs`: a shared look that cannot be used, and the notice after a crash. One at a time, each for its whole time.
- It waits while a game runs or a full-screen window is in front, asks again every 5 s, and says once in the log that it waits.
- It is dropped if it is no longer true by then. The crash notice falls back to the tray balloon if the pop-up did not draw.
- A reason never shows a folder (`ExitTrace.NoPaths`).

## The small rows

- **Tray line after a crash** (TRAY-009): goes when its hour is over, and uses the pop-up's word when that one was shown.
- **GIF wallpaper** (SHOT-419): the look-sync still is the first frame, by Mantle's own decoder. A broken GIF gives its reason and no
  new still; the file of the last still stays in the folder.
- **Now-playing app id** (TOP-278): a question that throws or takes over 5 s is given up and said in the log, and can be asked again.
- **Removed**: `LookHost.TopGuard`, `GuardGlass` and the guard's grace timer. Nothing called them. `LookGuard.Use` stays; only its
  tests call it.

## Owed

In the cloud, `--recipe mantle-native-public`, one UI filter:

`FullyQualifiedName~TaskViewSurfaceTests|FullyQualifiedName~UiTests.Launcher|FullyQualifiedName~OnTopToastTests|FullyQualifiedName~EmojiPanelTests|FullyQualifiedName~CrashProbeTests`

`AppPowerLiveTests` (APW-080) is not a UI test: `src/Mantle.Sidecar/check.ps1` runs it there. On any other PC it is inconclusive.

No test: the look of the hinge itself (its frames), a GIF wallpaper all the way to the still, the crash notice in the pop-up, the
emoji window going away in a game, and Maxfold's motion on a real window.
