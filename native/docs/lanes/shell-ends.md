# Restart Mantle and the leftover shell rows

## Restart Mantle (CORE-030, 031)

- **The road.** `Restarter` starts the next Mantle first, with the same arguments plus `--after-exit=<pid>.<start time>.<try>`.
  That one opens the old process, says "waiting" through a named event, and waits. Only then does the old one quit, by the
  normal exit road. No answer in 15 s, no program file or a refused start: the next one is ended, Mantle keeps running and
  the answer is `ok:false` with the reason.
- **Why not Electron's hidden PowerShell.** The waiter is the program that must come up anyway, so its answer proves that
  the way back works. There is no script, no window, and no scheduled task is read, made or run.
- **Exactly one.** The number and the start time together name the old process, so a reused number is never waited for.
  The old one stands its crash supervisor down as in every quit. The next one goes on after the old one ended (or after
  45 s, and then the single-instance claim decides). A second press is refused while one is arranged and after the quit
  was asked. A quit or a sign-out during the wait wins: the next one is ended.
- **Started by the sign-in task.** The old one exits 0, so the task's restart-on-failure stays quiet. The next one is
  then outside the task, the same as after a restart by the crash supervisor. At the next sign-in the task starts it again.
- **Paused, or a game is on.** Restart is allowed. An update restart is refused while paused or shutting down.
- **`--test`.** Restarts only itself, on its own profile.
- **An update.** `Restarter.ForUpdateAsync(why, exePath)` has no caller: native only says that a newer version is out and
  never installs it (updates.md). Whoever calls it must have the new program in place first, because the waiter already
  runs from that file.
- `--after-exit` is taken out of the arguments when read, so it is never handed on to a later start.

## Left-over supervisors (SC-100)

- Only when the stand-down could not be written. `Supervisor` ends the one it knows, then looks at the running copies of
  the sidecar program: at once, after 0.8 s and 3.3 s, and at the end of the quit. Nothing waits for it.
- Ended is only the same program file with exactly `--supervise=<this process>`, read and ended through one open handle.
  The next Mantle's supervisor names another process, so a restart is safe. Anything unreadable is left alone and logged.
- Not a hidden PowerShell as in Electron: that one outlives Mantle, and the number may then belong to the next one.

## Esc in a pop-up (KEY-029)

- While a pop-up is open the sidecar keeps a bare Esc from the app in front (`hotkey popwatch`, 8 s, renewed every 2.5 s).
  `EscLease` owns that; `PopupWatch` takes a share per open pop-up, so the clipboard, volume and alarm cards have it too.
- Let go: on close, in a game, when the window is gone or its thread hangs (at the next renewal), and by the sidecar itself.
- Clicks still come from Mantle's own hook. If the sidecar cannot do it, Esc still closes and the app hears it too.

## Memory line (CORE-020, LOG-019)

- `MemoryLine`: 30 s after start, then every 30 min, one waiting timer. A game rest takes the timer away.
- Private memory and working set of Mantle, the sidecar and the crash watcher, plus the managed heap. Unknown is said, not 0.

## How long Settings and Task Manager take to open (NOTE-906..911)

- `OpenTiming` (the line) and `OpenWatch` (two frames, one timer, both gone once the line is written). Times count from the ask.

## Jump list switch and the window's glass (SETM-086, SETM-154)

- `JumpListFeature` is the switch only: off, the bar's menu says so and still offers Close; Windows is asked for nothing.
- About > Window: the Settings window's own painted state, read on every ask; a solid window says why, never a path.

## Choice for the owner

- An administrator start stays an administrator start after a restart (as in Electron).
