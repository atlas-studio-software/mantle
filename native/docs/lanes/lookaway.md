# Lane notes: Look away (blur the screen when he looks away, off by default)

Parity rows: apps.md `LKA-001..059`, settings-mantle.md `SETM-071, 088, 125, 126`. The Electron source is the spec.

## How it is built

- `LookAwayFeature.Sync` is the one place that decides: pause or watch, open or close the camera, blur or show, which timers
  run, what the state line says. `LookDecider` holds the rules and knows no clock, camera or window.
- `LookCamera` owns the camera on its own thread, over `ILookSource`: `WindowsCamera` (App) in a live run, `StillsCamera` in a
  test run. A test run cannot reach a real camera.
- `FaceFinder` runs the BlazeFace short-range model (Apache 2.0, `Model/LICENCE.md`) in plain C#. The file is inside
  `Mantle.Core.dll` and checked by its hash. No package, no web page, no network. Only numbers leave it, never a picture.
- The blur is `ScreenCover` (the unfold cover). Any key or mouse movement ends it there, so a dead look-away leaves no blur.
- Off, locked, asleep, a call, a full-screen app or a game: the camera is let go first, and the line says so only once it is.
  Where Windows' camera-use record can tell, it has the last word; else "The camera did not let go".

## Traps

- **A refused reveal must wait.** The decision keeps saying "show it" while the cover is up, and `Sync` runs after every
  answer. Asking again at once never ended: no timer in between, two log lines a round, 10 GB in a test run. Now it asks once a
  second and logs once. Guard: `A_cover_that_will_not_go_is_asked_once_a_second_not_without_end`.
- The test loop's 15 s guard cannot stop work that never yields. Run these tests with `--blame-hang-timeout 60s`.
- The feature host waits 30 ms once after a switch (its keys). Count timers with `LookBench.NothingTicks`, not at once.
- Only a picture ends the longer waits (10, 30, 120 s), not "the camera is on": one that breaks each time stays at 120 s.
- `now.txt` can change between two reads. `LookStills` keeps the name it read last, for the picture and for a failed read.

## What only a real run can show

- **Never opened: a real camera.** `WindowsCamera.cs` is compiled only: formats, the light going off, unplugging, another app
  taking it, privacy switched off, and Windows' camera-use record.
- **Never seen: the window.** 4 UI tests are written and built, not run. Owed in the cloud, after a push:
  `cloudtest --recipe mantle-native-public -- "pwsh -NoProfile -File native/tools/ci.ps1 -Stages build,smoke,ui"`
  and read `Mantle.UiTests/LookAway/LookAwayWindowTests` in its results.
- **Never tried on a person:** glasses, a dark room, a camera at the side, reading low on the screen, a second display, and
  whether 1.5 s and "Clear turn" feel right. The face finder has only been checked on 5 stills and changed copies of them.
