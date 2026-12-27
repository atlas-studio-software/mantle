# What a switch from Electron Mantle to native Mantle keeps, rebuilds and loses

Read this before switching. The row behind each line is in brackets (`docs/parity/ship.md` DATA/BOOT, `core.md` the rest).
Checked with made-up files, a made-up registry and dry runs. Your real files were not opened, and no real switch was made.

**Kept as it is** (native uses the same files, so going back to Electron keeps them too)
- Notes (`Documents\Mantle Notes`), wallpapers, theme and look, every on/off switch, each feature's settings (DATA-002 to 008, 027, 031).
- Google Calendar sign-in, a running timer, the Alt+Tab settings, protected media apps, saved ping tests, Task Manager's app history (DATA-003, 014, 016, 020, 023, 028).
- What Windows looked like before Mantle changed it: taskbar, pop-ups, game mode, memory changes. Native can undo what Electron did (DATA-001, 017, 018, 022).
- Pinned clipboard items: the same shared code opens the file, but no test here opens an existing pin (DATA-021).
- Screenshots, recordings and clips stay where they are (DATA-025, 032, 033). Electron's log stays; native writes its own beside it (DATA-012).
- The yes to the first start: an installed native Mantle reads the record Electron wrote and does not ask again (DATA-009, BOOT-009; see install.md).

**Rebuilt by itself**: small pictures for Files and Clips, the calendar's offline copy, the Files window's first view (DATA-024, 025, 029).

**Lost, starts at the default** (Electron keeps these inside its own browser data, which native does not read)
- "Desktop widgets" goes back to shown; switch it off once and it stays off (DATA-044).
- Task Manager's columns, widths, sorting and graph choices (DATA-045).
- Unpinned clipboard history: it is only ever in memory, so any restart empties it (DATA-021).

**Not there yet**
- Mantle Player is built and uses the same library list, covers and small pictures as Electron. It does not register itself with Windows yet (the button only shows what it would add), so "open with" entries your Electron copy made keep starting that copy (DATA-026, 039).
- Updating by itself: Mantle says when a newer version is out, and you run its setup by hand (CORE-031, updates.md). Restart Mantle is built, see shell-ends.md.
- First start: an installed copy shows the warning and asks about starting at sign-in; that window was never seen on a real screen. Any other copy never asks, there the switch script makes the sign-in task (DATA-009, BOOT-009, install.md).
- An open pop-up now keeps Esc from the app in front (KEY-029); not yet tried by hand with a real app.
- The memory line is in the log 30 s after a start and every 30 min, none while Mantle rests for a game (CORE-020, LOG-019).
- A shared look that cannot be read is said in the result pop-up and in Settings (WIN-008, motion.md).

**How Windows is put back**
- Switching: Electron puts Windows back and quits, that is checked, its sign-in task is turned off, then native's is made. A step that fails stops the rest.
- Never two at sign-in: native's task is not made while Electron's is on. Electron's task is only turned off, so `switch-back.ps1` can turn it on again (BOOT-006, DATA-037).
- If native dies: Ctrl+Alt+Shift+Backspace while it still answers; else double-click `restore-windows-native.cmd` in the `tools` folder beside MantleNative.exe, which needs no Mantle; else Ctrl+Shift+Esc, restart Windows Explorer.

**Seen by nobody yet; needs the cloud or your desktop**
- A real kill, then a look at the real taskbar; Explorer restarting under native; a real sleep, wake and screen change (SAFE-001, 008, 025 to 033; CORE-016, 017, 021 to 023; WIN-020, 021).
- The real sign-in task and its removal (BOOT-006, 007). The administrator helper's real set-up, which needs your yes (BOOT-011 to 013, DATA-036).
- Marks left by a helper program that died, and a real dump file (DATA-019, 034). Window kinds and who has the keyboard are cloud tests (WIN-001 to 013, KEY-027, 028).
