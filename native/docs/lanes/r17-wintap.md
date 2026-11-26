# Lane r17-wintap

The trial build (64b12d57) never took the Win key on a live start: the bar's pip said "Windows key not taken" and the
state line said "Win key: not started yet" for good.

## Cause

- The only `hotkey {winTap:true}` in native was RestCoordinator.WakeNow (RestCoordinator.cs:211-225 at 64b12d57): it
  ran only when the launcher was made again after a rest for a game.
- The live start (App.OnReadyAsync: ShellGuard.ApplyLiveAsync, then FeatureHost.ApplyLiveAsync) sent the taskbar
  calls and the features' `{chords, observe}` (FeatureHost.cs:239-245), never `winTap`. So HotkeyPiece stayed at
  ShellState.NotStartedYet (ShellState.cs:137).
- Electron asks on every sidecar start: main.js applyLive step 4 (`hotkey {winTap:true}`, or `false` while resting).
- A second gap under it: nothing in native listened to the hook's tap event (`{ev:"hotkey", name:"win"}`, sidecar
  Program.cs:78). A hook asked by a wake would have eaten the tap: neither Windows' Start nor Mantle's launcher.

Nothing in native/docs or PLAN.md defers this on purpose: KEY-003 and LAU-258 were todo.

## The fix

- RestCoordinator.ArmWinTapAsync(why): App.OnReadyAsync calls it after the features' keys on every sidecar start of
  a live run, unless ShellGuard is quitting. It asks once. It does not ask in a test run (the piece says "test mode: the
  Win key hook was not installed"), while resting (the wake asks), with no launcher, or while the sidecar cannot be
  asked (RestOptions.Blocked = the platform's BlockedReason, the gate ShellGuard uses). It is serialised with the
  rests and wakes, so a reply never lands after a rest gave the key back.
- One ask for the start and the wake: AskWinTapAsync (the piece from the reply: installed, not installed, failed).
- The tap: RestCoordinator hears `hotkey {name:"win"}` and calls RestOptions.OnWinTap; the app toggles the "launcher"
  surface on the Alt+Space road (SurfaceControl.ToggleFromKey, key "the Win key"). Never in a test run, while resting
  or while closing.
- SC-126: HookHealth (lib/hook-health.js). On every resume and unlock (App.OnWake, live only) it sends
  `hotkey {op:"rearm", why}` with a 2 s timeout. The hook word (`switcher`, `op:"hook"`) puts a failed re-install in the
  Win key piece, and the next healthy word brings back "a tap of the Win key opens the Mantle launcher (the keyboard
  hook was put back)".

## Giving the key back

- Restore: ShellGuard.Restore sends `hotkey {winTap:false, altTab:false, winKeys:false, chords:[], observe:[]}`
  (now pinned by ShellGuardTests.SAFE005_SAFE010_SAFE013_...). MarkRestored sets the piece to "the Win key opens the
  Windows Start menu again".
- Crash or kill: the hook lives in the sidecar's process. Every sidecar exit road (stdin EOF when MantleNative dies,
  parent death, Ctrl+C, an unhandled exception) runs SafetyRestore, which calls Hotkey.Uninstall (sidecar
  Program.cs:38-41, :1857), and Windows drops a low-level hook when its thread ends anyway. Nothing new holds the key.
- A rest gives it to Windows' Start (unchanged).

## Tests

- RestCoordinatorTests (6): a live start asks once and sets the piece; not-installed and failed replies; a test run
  never asks or routes a tap; no launcher, a blocked sidecar or a closing Mantle never ask; start, rest, a start
  while resting (no ask), wake (asks again, the piece is back); the tap route only for name "win".
- HookHealthTests (4): the rearm's args and 2 s timeout (80-character cap); a blocked or failing rearm is one log line;
  a failed re-install holds the piece until a healthy word; back without the tap says so.
- ShellGuardTests: the restore's hotkey call has winTap, altTab false and no chords.

## Not covered

- No UI test: the ui stage runs `--test`, where the hook is never asked, so the bench cannot see the hook state.
- No test of the real keyboard hook on a runner (it needs a live run).
