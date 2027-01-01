# Lane native-r8-idlecmp: the same-machine comparison, and the test-only beat

Branch `native/r8-idlecmp` (from native/main 63a89535). The full write-up is `native/docs/bench/idle-compare.md`.

## Same-machine comparison

Electron Mantle and native Mantle (Native AOT), from the same checkout. They run on one runner in one job, each in its
test mode with the parity stage's desktop and fixture window: 3 alternating rounds per theme, 45 s windows. CPU is
the sum of exact cycles over all of the app's own processes, as % of one core. Run 43841162265, medians (range):

| | Electron | native |
|---|---|---|
| light, hidden at rest | 1.229 % (1.191 to 1.387) | 0.651 % (0.634 to 0.654) |
| light, shown idle | 6.761 % (6.749 to 7.221) | 5.330 % (5.326 to 5.349) |
| dark, hidden at rest | 1.468 % (1.446 to 1.468) | 0.626 % (0.615 to 0.648) |
| dark, shown idle | 1.508 % (1.501 to 1.522) | 0.826 % (0.820 to 0.892) |
| private MB (all windows) | 526 to 567 | 110 to 123 |
| working set MB, hidden / shown | 181 to 198 / 287 to 370 | 108 to 109 / 122 to 144 |
| processes | 12 | 2 |

Not equal between the two, and said in full in the bench doc:

- Electron's `--test` shows its launcher as a visible window (0.04 % CPU).
- Electron's test mode skips some live-only work.
- Native's test-only UI beat still runs while the bar is shown.
- Windows trims Electron's hidden renderers' working set.
- It is one 2-core runner.

## Job 1: the test-only UI beat stops while the bar is hidden

`native/src/Mantle.App/Surfaces/Bar/Tasks/BarWindow.Tasks.cs` (commit 871d30bb):

- `StartTasks`, the `if (Host.Args.Test)` block: Hiding stops the beat, Revealed starts it, a non-hover run starts it at once, and a hover run waits for the first reveal.
- `StopUiBeat(why)` is new.
- `StartUiBeat(why)` is idempotent and logs.
- The queued ping returns when its slot was already cleared, so a ping queued before a stop is not read as late.

Log lines: `bar tasks: test: UI beat started (...)`, `... stopped (...)`, `... waits for the first reveal (...)`.
No change outside `--test`.

The full run on 871d30bb was run 43836580585: `NATIVE-CI: ok (17 ok, 0 skipped: )`.

The idle test's own numbers before and after (both runs on the charged-tick method, still the test's method on
native/main; its noise on one build is 0.14 to 1.42 %):

| | hidden at rest, light | shown idle, light | hidden at rest, dark | shown idle, dark |
|---|---|---|---|---|
| before, run 43825573669 (63a89535) | 0.208 % | 6.041 % | 0.312 % | 1.353 % |
| after, run 43836580585 (871d30bb) | 0.312 % | 6.145 % | 0.208 % | 0.729 % |

One pair of charged-tick readings cannot show a cost this small. The beat was about 4 UI-thread and 4 pool-thread
wakes a second (native/docs/lanes/idle.md on native/r7-idle). The comparison above runs with the beat stopped while
the bar is hidden.

## The idle test's dark hidden-at-rest readings (a second question, same lane)

The idle UI test's dark hidden-at-rest reading went over its 1.0 % limit on the stage (7eef59af: 1.667 %, hidden
again 0.937 %) and on two branches with the see-through glass. The guess was that the glass decodes the still or
works out its readability guard (NativeGuard.Rows) inside the dark window.

The probe was `native/tools/bench/idle-compare/dark-probe.ps1`. Run 43846660374 used branch native/r8-darkidle at
8d6d6cd5, which is the stage 7eef59af plus the probe only. It ran the UI suite, the idle test alone twice, and the
test's sequence by hand with per-thread cycles. It kept the test's own app logs.

- **Not reproduced.** In the suite: dark 0.625 %, light 0.521 % hidden at rest, on the test's charged-tick method;
  88 of 88 passed. The idle test alone passed twice.
- **By hand, by cycles, window A (the test's 15 s).** Light 0.502 % and dark 0.433 %. The next 30 s: light
  0.402 %, dark 0.516 %. The per-thread profile is the same in both themes. The UI thread was 27 to 32 ms, DWM's
  in-process compositor 13 to 15, the mantle host 6 to 7, the hover poll 4 to 4.5 and the sidecar pipes about 1.5.
  No pool thread did decode-sized work.
- **The glass does no pixel work in this test.** The test's own app logs, light and dark, say:
  "glass: no desktop still: Mantle hasn't shared a desktop wallpaper yet". A --test run's desktop layer is parked,
  so nothing records a still: no decode, no guard. The dark log has nothing from the glass between start and the
  reveal.
- **The reported numbers are whole ticks.** The test reads charged CPU, which comes in whole 15.625 ms ticks.
  1.667 % of 15 s is 16 ticks, 1.354 % is 13, and 0.937 % of the 5 s "hidden again" is 3. Lane native-r7-idle
  measured that method at 0.139 to 1.423 % on one build, against 0.38 to 0.65 % by cycles. Its fix (cycles over
  45 s) is on the unmerged native/r7-idle branch.

Conclusion: no dark-only burner was found, and the glass is ruled out for this test. The high dark readings fit
the charged-tick method's scatter. One thing is not ruled out: an intermittent cause that this run did not hit. No
Shell/Glass change was made.

## What wakes a hidden Mantle (lane n-speed)

Read from the code, not measured: every timer, poll, wait with a timeout and pushed message that can run while the bar
is hidden and nothing happens. The measured column is from native/docs/lanes/idle.md (45 s, per thread, before these
changes). **The new numbers are not known yet: nothing here was built or run on the machine it was written on.** An
idle-compare run settles them (`native/tools/bench/idle-compare/run.ps1`).

The last numbers before these changes (a cloud runner, 2026-12-29, the published build, the start finished, 15 s with
the bar **up**, app and sidecar together): 0.833 % of one core in the light look (125 ms) and 0.521 % in the dark (78 ms),
private working set 154 and 157 MB (app 117 and 118, sidecar 37 and 39). CPU is counted in steps of 15.6 ms, so 15 s is
good to about 0.1 %. The hidden bar was not measured in that run: these are no "after", and no reading of the promise.

### In the app, biggest first

| What | Where | Period before | Needed while hidden? | Now |
|---|---|---|---|---|
| Hover poll (the pointer at the bottom edge) | `Surfaces/Bar/Frame/BarWindow.Frame.cs` StartPoll, `PointerPark.cs`, Core `Features/BarShell/HoverRest.cs` | 80 ms: 12.5 wakes/s, measured 10 to 12.5 ms per 45 s | Yes, but only when the pointer moves | The thread sleeps until Windows says the pointer moved (an event hook on that thread), after 1 s without a move. The first move is looked at at once, then 80 ms again. A safety look every 500 ms. A move no event told of puts the 80 ms poll back for 60 s; a refused hook puts it back for good, with one log line. Shown (60 ms) and game rest (250 ms, no hook) are unchanged, so the edge works over a full-screen game as before |
| The test-only UI beat | `Surfaces/Bar/Tasks/BarWindow.Tasks.cs` | 250 ms, a UI-thread and a pool-thread wake each; `--test` only, already stopped while hidden | No: a real run has none | `MANTLE_TEST_NO_BEAT=1` leaves it out for the whole run; `idle-compare/run.ps1` sets it for native, so shown figures are honest too |
| Electron's data files ("checking every 2 s") | Core `Data/MantleData.cs` | 2 s | A change must be seen | A file watcher (120 ms after the last event), a safety check every 60 s; every 5 s only while a folder is missing or cannot be watched |
| Top bar numbers | `sidecar/TopbarStats.cs`, held by Core `TopBarStatsGate` | 1 s, pushed | Only by the top bar, which is visible | No change: an unchanged sample ends at the gate and draws nothing (one heartbeat in 5 s); off for a game or a full-screen video |
| Desktop clock | `Surfaces/Desktop/DesktopSurface.cs` StartClock | 1 s, on the second | It shows seconds; stopped when windows cover it | Same beat, less work: the date line (three regular expressions) is worked out once a day, not once a second |
| Desktop tile numbers | same file, `_statsT` | 5 s | Stopped when covered | No change |
| Game mode's look at running programs | Core `Features/GameMode/GameModeFeature.cs` | 12 s while window events arrive (3 s without them) | Yes: it is the backstop for a game that starts without a window event | No change |
| Is the old auto-pause helper back? | Core `Features/AutoPause/AutoPauseFeature.cs` ArmCoexist, `AutoPauseNet.cs` | 15 s: one file read and four connections that are refused | Yes, two programs must not fight over Spotify | Still 15 s, but only a port something listens on is asked (one read of Windows' own list). On an ordinary PC: no connection at all |
| Is the sidecar alive? | Core `Platform/ProcessPlatform.cs` | 15 s | Yes | No change |
| Google Calendar | Core `Features/Calendar/GcalFeature.cs` | one-shot waits, minutes | Only when connected | No change |
| The bar's clock | `Surfaces/Bar` `_clock` | once a minute while hidden | Keeps the first frame of a reveal right | No change |
| Memory line in the log | the app's `MemoryLine` | 30 s after the start, then 30 min | Barely | No change |

Checked, and at rest they do not run at all while the bar is hidden: live glass, the notification panel's 30 s ticker,
the calendar panel, downloads and media ticks, quick settings (2 s, only while open), the auto-pause meter (250 ms, only
while media plays), window previews, snap, on-top (only while a window is pinned), the keyboard helpers of open
pop-ups, corners, the look and theme followers (events), the exit watch (only at the end), the crash watcher's 10 s look
(only one adopted from an earlier start; otherwise it waits on a handle).

Not a timer, and still a cost: Windows' compositor thread inside the process (2.7 to 3.2 wakes/s, 32 to 41 ms per
45 s) draws the frames of the visible top bar and desktop clock. It follows their one change a second.

### In the sidecar (shared with Electron Mantle, not changed here)

Both apps pay for these, so they do not separate the two in a comparison; they do count toward the total.

| What | Where | Period | Remark |
|---|---|---|---|
| **New Windows notifications** | `sidecar/Notifications.cs:221` (PollMs), loop at 292 | **100 ms: 10 wakes/s, all day** | The most frequent waker left. Its own remark says about 0.06 ms a look, which is about 0.06 % of one core: most of the 0.1 % promise by itself. The cloud log of 2026-12-29 shows it running there: Windows refuses Mantle its own change notices (access denied; the file says because Mantle is not a packaged app), so an ordinary install polls too. By that remark it is about 9 of the 78 to 125 ms above; not measured by itself. The period is a constant with no command to change it. Only making it slower would make banners late (100 ms is what lets them start early); a change notice on the notification database's log file plus a slow check would end it |
| Top bar numbers | `sidecar/TopbarStats.cs:182` | 1 s | see above |
| Pointer clip at the edge, taskbar kept hidden | `sidecar/EdgeClip.cs:62`, `sidecar/TaskbarHide.cs:311` | 1 s each | live run only; a safety net |
| Window list | `sidecar/Windows.cs:52` | 2 s | a safety net behind window events |
| Is Explorer still the same process? | `sidecar/Osd.cs:394` | 5 s | |
| Desktop clicks | `sidecar/DeskClick.cs:77` | 20 s | |

A test run does not start the live-only ones, so a comparison on a runner reads lower than a real day by those.

### Native's own helper (lane helper59: `native/src/Mantle.Sidecar/native-edits.xml`, `sidecar/` itself unchanged)

Measured by `native/tools/helper-rest/grow.ps1 -Live` on the cloud PC, whose notification area has one icon. Private memory
after a full collection, in the second of two blocks of reads:

| The tray's buttons, read every 15 s while no icon moved | a read | memory kept per read |
|---|---|---|
| before: the managed UI Automation client | 3.9 ms | 3.8 KB (3.5 KB in the run before), so about 20 MB a day by arithmetic |
| now: the COM client, one kept on the thread that reads | 3.8 ms | none (2,000 reads: -136 KB in all) |

Both readers gave the same icon: place, length of name and runtime id. After its client was killed, the next read made a new
one by itself. A click still uses the managed client, as it needs the live button. Not covered there: an island with an
InputSite pane (this cloud PC has none, so the whole island is searched), and a PC where the COM client cannot be made (the
managed one is used then, and the log says so once).

### What holds it (Core tests, fake clock)

`BarShell/HoverRestTests.cs` (7), `WatcherTests.cs` (7 new, `At_rest_the_files_are_checked_once_a_minute` among them),
`Features/Desktop/DesktopRulesTests.cs#The_date_line_is_worked_out_once_a_day_and_not_once_a_second`,
`Features/AutoPause/AutoPauseSafetyTests.cs#A_port_nothing_listens_on_is_not_asked_and_a_list_that_cannot_be_read_asks_them_all`.
The event hook itself (`PointerPark.cs`) has no unit test: it needs a real pointer.
