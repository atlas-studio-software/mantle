# Lane n-shot-core: the Core half of the screenshot tool (handoff)

## Done
- `Features/Screenshot/`: `ScreenshotFeature` (the capture), `.Heal` (Windows' own tool instead, giving the keys back and
  taking them again), `.Card` (commit, held frame, card), and the pure parts `ShotWords`, `ShotReplies`, `ShotCards`.
  `IRegionRecorder` is the seam for the recorder. OCR is wired through the existing `OcrService`.
- Tests: `Features/Screenshot/ScreenshotFeatureTests.cs`, `ShotPureTests.cs`.
- `docs/parity/apps.md`: 97 Native cells set, 80 `tested:`, 17 `ported:9429627c`.

## Runs
- Unit, 20261222-014213-bdaed5 at 9429627c: `NATIVE-CI: ok (2 ok, 0 skipped: )`, `STAGE unit: ok (2314 of 2314 passed; ...)`.
- UI, 20261222-022720-a88f16 at b24a8f67: `NATIVE-CI: ok (3 ok, 0 skipped: )`, `STAGE build: ok`, `STAGE smoke: ok`,
  `STAGE ui: ok (153 of 156 passed; ...)`. The other 3 are inconclusive on the runner (no battery twice, foreground taken
  once). That is before the overlay and card surfaces: it shows the feature loading by default breaks no UI test, not that
  a capture works in the app.
- Red and explained: 20261222-014905-6507f6 (49 of 156 failed) and 20261222-021930-3322d5 (6 of 6). Neither built the sidecar.

## Trap: a UI run needs the recipe
`cloudtest --no-install -- ci.ps1 -Stages build,ui` never builds `sidecar\bin\Mantle.Sidecar.exe` (the app log says "not there:
the platform will say so"), so windows, pins and the top bar never arrive and about 49 tests fail. Use
`cloudtest --recipe mantle-native-public -- "pwsh -NoProfile -File native/tools/ci.ps1 -Stages build,smoke,ui"`.
Its setup builds the sidecar and sets 1920x1080. `build,unit` is fine without it.

## Left
- App wiring, in `App.xaml.cs` beside the other `Configure` calls, before `FeatureSeam.Start`:
  `ScreenshotFeature.Configure(new(Clock: clock, Clipboard: .., OpenUri: .., OpenFile: .., ShowInFolder: ..));`
  Clipboard = an `IOcrClipboard` on the UI thread (the DataPackage pattern in `ToastsSurface.cs`). The openers answer null when it
  opened, else why not. Until then Copy text, Copy path, Open and Show in folder refuse with a reason.
- Settings rows: `mode` "Start in", `autoSave` "Also save every screenshot automatically", `saveDir` "Save screenshots to"
  (default label "Windows' Screenshots folder"). They are `ScreenshotFeature.Options`.
- Rows still `ported`, no cloud test named: SHOT-324, 363, 364, 366, 372, 386, 400, 412-418, OCR-003, 011, 013. For 363, 364, 366
  and 400 only the Core half; for 412 only the command.
- Never run: a real capture on a real desktop (live chord, real clipboard, real save, chord-to-overlay time).

## Contract notes (the full text is in the comments of `ShotContract.cs`)
- Say `surface {ok, windows}` once the windows exist. Before that the feature is not healthy and the keys stay with Windows.
- A second reveal for the same seq (second press, or a screen that was ready late) means: come forward again, report `shown` again.
- A lost keyboard is `cancel {lost:true}`. The 150 ms grace (SHOT-361) and take-back-once (SHOT-363) are the surface's.
- A card whose life ran out must say `cardDismiss`: its frame is held until then, or until the backstop.
- `--test`: the grab is synthetic, the clipboard copy is a dry run, saves go to `MANTLE_SHOT_TEST_DIR` or under %TEMP%, nothing is opened
  and the foreground is not asked. Also `MANTLE_SHOT_TEST_TIMEOUT_MS`, `_CARD_MS`, `_RETAKE_MS`, `_EXPECT`. `screenshot.start` then
  `commit` walks the whole road to a card.

## better: than Electron
- The frame goes out as soon as the grab answers; the foreground question runs beside it (Electron waits for it).
- A press during an automatic save starts at once; the old capture's frame is released and it shows no card.

## Trap: the frame folder
Live native and live Electron both use `%TEMP%\mantle-shot`; running both live, each clean-up could delete the other's frames.
`--test` uses `mantle-shot-test`.
