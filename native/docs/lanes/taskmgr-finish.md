# Lane n-tm-finish (2026-12-26): the Task Manager's last joins

The pages were built in separate lanes. This one joined them to each other, to the launcher, to Mantle Settings and to the
administrator helper. Rows: `docs/parity/files-taskmgr.md`, LAU-195 in `launch.md`, SETM-139 in `settings-mantle.md`.

## Joined up

- **App history is kept with no window open.** `TaskMgrFeature.InstallAsync` calls `StartHistory()`: every five minutes with
  no window, every minute with one, nothing while a game rests the feature or it is switched off (TM-414).
- **Switch to** works from the real window. `TaskMgrFeature.Window.cs` `Allowed` lets through `taskmgr.*` and the three verbs
  that list and raise windows (`layouts.windows`, `topbar.window`, `taskview.activate`), and nothing else (TM-419).
- **"Get ready to game" in the launcher** opens the task manager on that page, during a game too (LAU-195).
- **Opening again** shows the last window's list and memory at once (`TakeLastSeen` / `KeepLastSeen`). It is one copy in
  memory, taken once and dropped when the feature stops. App history records nothing from it, and a process asked for by
  another page waits for the window's own first list (TM-011).
- **"Free up RAM when a game starts"** is one switch. The game page saves it through the feature host, so an open Mantle
  Settings window follows, and the other way round (SETM-139).
- **Full account name** and **history for all processes** now have their pages; a change shows at once (TM-223, TM-224).
- **Memory dump**: Processes and Details share one flow, `DumpBody.WriteAsync` in `Pages/ProcessesDo.cs`.
- **UI tests** wait for the rail item of a page to say "open" (`TaskRun.On`). They used to wait for the page's name in
  `taskmgr.title`, which always says the window's own title.

## Known gap

- None. Open file location opens Mantle Files, and File Explorer with the reason when Files cannot (TM-141).

## Only a real run can show

- The administrator helper: its set-up, its one Windows question, the network column, Windows' own App history, and every
  action Windows refuses without it. Tests use a stand-in (TM-395, 402, 416, 421).
- Switch to raising a real window, a packaged app's too, and the task manager minimising after it.
- The first picture of a second opening: old list there at once, no flash when the new one arrives.
- App history growing over a day with the window closed, and Windows' Properties sheet coming to the front.
- Every `Mantle.UiTests/TaskManager` test: built here, never run here.
