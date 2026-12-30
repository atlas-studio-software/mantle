# Lane n-files-last: other apps' commands in Files, and a Files window kept ready

Rows: docs/parity/files-taskmgr.md FILES-017, 018, 202, 203.

## "More": a helper process

"More" in the right-click menu lists what Windows' own menu would add. Those entries are other programs' code and can hang or
crash, so they are never loaded into Mantle or its sidecar.

- **Shape: the same program with a hidden switch** (`MantleNative.exe --files-menu-helper`, the first line of `Main`). One file
  to build, sign, install and update; a small second program would need all of that again.
- `Mantle.Core/Features/Files/Menu/`: `FilesMenu` is what may cross, the limits, the filter and every sentence;
  `FilesMenuHelper` is Mantle's side (tokens, time limits); `FilesMenuChild` is the process as Mantle sees it;
  `FilesMenuHost` is the inside of the helper.
- **One helper for each opened menu.** It starts with "More", answers, and is ended when the menu closes, when its command is
  done, or after 60 s. The next "More" ends an idle one. At most four may still have a box open.
- **It also ends by itself.** "Still working in the background" keeps it for at most 60 s with nothing open (some programs
  never take that word back; Mantle's own limit is the same). An open box keeps it, but not one that was never in front for
  24 hours of the PC being awake.
- Mantle talks to it over its own standard streams, so nothing else can connect. Lines are limited, an answer that cannot be
  used ends the helper, and other programs' words are cut and stripped to plain text.
- **It dies with Mantle**, also when Mantle crashes (a job object). A box another program still has open from that menu closes
  too; a program the command *started* lives on. Else a left-over helper would hold the program file during an update.
- Never as administrator: Mantle does not start it then, and it refuses to run.
- A Mantle window is never the owner of another program's box: that would tie their input together, and a hung helper could
  hang Mantle. The helper has an invisible owner of its own and is allowed to come to the front.
- Commands Mantle has itself (open, cut, copy, paste, delete, rename, properties, ...) are filtered out in the helper and
  refused when asked for, so Mantle's own questions cannot be passed by.
- Log: counts and times only. Test runs list and never run a command.

| What happens | What the menu or the toast says |
|---|---|
| nothing to offer | Windows offers nothing else for this |
| Mantle is administrator | Not available while Mantle runs as administrator: ... |
| 10 s without a list | The other apps did not answer in 10 seconds, so Mantle stopped asking |
| it crashed | One of the other apps failed while its commands were read. Mantle is fine. |
| a command after the menu is old | "..." did not run: that command is no longer available; right-click the item again |
| a command and 15 s without a box or an end | "..." did not run: the app did not answer in 15 seconds, so Mantle stopped it |

## "Keep Files ready"

Off by default (keep-ready.json, `keepReady.files`). `KeepReadyWindow` in Core says when, `FilesSurface.Keep.cs` holds the window.

- One window, built and hidden, on top of the open ones. An open takes it and another is made 4 s later. A closed window is
  destroyed as always.
- It has no tab and no folder, asks Core nothing, watches nothing and runs no timer.
- Let go when: the switch goes off, Windows says memory is low (its own signal, not a timer; tried again after ten
  minutes, and not made under 512 MB or a twentieth free), Files is switched off, Mantle ends.
- A listed game in front takes nothing away: the one already there stays (low memory still lets it go) and none is made meanwhile;
  one that was due is made a minute after.
- Settings says "about 6 MB": the `FILES-SPARE` line measured 5.6 MB for the first one, and 0.4 to 8.7 MB beside an open window.
  The other windows' figures were Electron's (35 to 45 MB) and nobody has measured the native ones, so they say no number:
  add one to `KeepReady.Surfaces` when it is measured. Turn the row into `n/a` if `FILES-SPEED` shows no gain worth it.

## Tests

- Core, with made-up helpers and a clock moved by hand: `Files/FilesMenuTests.cs`, `Features/KeepReadyWindowTests.cs`.
- Cloud only, because they load the PC's own menu extensions: `A_made_up_command_is_listed_and_runs_and_mantles_own_are_refused`
  (`CiFact`) and `Mantle.UiTests/Files/FilesLastTests.cs`. Never run them on a PC in use.

## Not covered

- An entry of another program that hangs, crashes or opens a box: only made-up helpers do that so far.
- Real low memory and a real game with a window kept ready.
