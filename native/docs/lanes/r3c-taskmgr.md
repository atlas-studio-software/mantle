# Lane r3c-taskmgr: Task Manager, RAM first (TM-001), the Core half

Branch `native/r3c-taskmgr`, off `native/r19-switch` 2fd76ee5. Round 3c of the round-3 plan (EM t_d688cc, CEO t_7bc234):
FUNCTION is ported from Electron master 6f5735bb `lib/features/_taskmgr-core.js` and `lib/features/taskmgr.js`, never its look.
No screen is drawn.

## What is Core-done

- `Features/TaskManager/TaskMgrCore.cs` (pure, _taskmgr-core.js):
  - `TaskSnapshot.Parse`: the linked sidecar's `taskmgr.snapshot` (sidecar/TaskMgr.cs:264-311). It is already in native: Mantle.Sidecar.csproj links `..\..\..\sidecar\*.cs`.
  - `BuildGroups` (:124-222): one row per app, memory = the sum of the private working sets, biggest first, ties by name in code-unit order (a stable sort, as JS's).
    - Launchers (Explorer, the service hosts, session 0, Windows' own, Mantle) never adopt their children.
    - A game is its own row; a younger parent adopts nothing (pid reuse).
    - Mantle's row = its main exe, that exe's children, its sidecar and what the sidecar runs. Native: the sidecar's parentPid is MantleNative.exe.
    - `better:` a parent loop ends instead of recursing without end.
  - `ProtectedWhy` (:77-89) and `ActionsFor` (:228-232): the protected rows' own words (Mantle, a Windows service, Explorer, Part of Windows, Lively, anti-cheat, Riot/League client, another Mantle); a game is closable, never trimmed.
  - Kinds: mantle, windows, app, background. Also Not responding (every window hung) and elevated (no path).
  - `CpuMap` / `MachineCpu` (:94-117), `MbText` ("1,234 MB", invariant culture), `Newer` (FILETIME strings), `IsGame` (game mode's KnownGames, RunExes, its "a game" names, VALORANT*).
- `Features/TaskManager/TaskMgrActs.cs` (taskmgr.js act / actOn / closeGroup / checkPending, :198-229, :367-444):
  - `ActAsync {key, action: close|force|trim, confirmed?, dryRun?}`, by pid + creation time through the sidecar's own `taskmgr.close` / `taskmgr.trim` / `taskmgr.endpid` (which refuse protected and game processes again).
  - Refused in words, nothing sent:
    - a row that is gone ("That row is gone (it exited or the list changed); nothing was done.")
    - an unknown action
    - a protected row ("Not closed: <why>" on the row)
    - a force without `confirmed` (needsConfirm "Do you want to force close <name>?", checked before a dry run)
    - a trim of a game
  - A second press while one waits gets "Already on it"; a force is still allowed while a close waits.
  - A --test Mantle is always a dry run.
  - A Windows-process row goes to `taskmgr.endpid` (Windows' own warning).
  - `Update(snapshot)` rebuilds the rows and checks the closes in flight: "Closed · freed about N MB", or after 7 s the row's "still running" words (window closed but kept running in the tray; ignored the close; still running after taskkill or Force close; "(n of its m processes did end)"). `Recent` keeps the last 6.
  - The log gets pids, counts and MB only.
- `GameModePlan.GameNames` (new public read of the existing private list, Never[1]): the task manager's isGame uses game mode's own names, as Electron's does (GP.NEVER[1].re).
- Tests: `TaskMgrCoreTests.cs` (8 facts) and `TaskMgrActsTests.cs` (8 facts). Written, not run.

## Not wired, and what waits

- No `[Feature("taskmgr")]` yet: taking Ctrl+Shift+Esc with no window would swallow Windows' own Task Manager for nothing. The screen lane adds the feature with the window, which:
  - samples `taskmgr.snapshot` only while on screen: 1.5 s focused, 3 s behind other windows, never while hidden (TM-076..078)
  - calls `TaskMgrActs.Update` on each sample
  - registers `taskmgr.act`
- Waiting on the Product Designer's spec: the window, the Processes table and its columns, menus and dialogs (the force confirm is drawn by the screen), the outcome strip, and the icons.
- Later rounds, all Core but bigger:
  - Get ready to game: `tickWhy`, `prepRows`, `planFree`, `reopenPlan`, Free up RAM
  - Details, Services, Startup apps, App history, Performance, Users

## Resolve table, commit 1

Usings: `System`, `System.Collections.Generic`, `System.Linq`, `System.Text.Json`, `System.Text.Json.Nodes`, `System.Text.RegularExpressions`, `System.Threading.Tasks`, `System.Globalization` (fully qualified, for CultureInfo.InvariantCulture) (BCL); `Mantle.Core.Features.GameMode` (GameModePlan); `Mantle.Core.Platform` (PlatformReply, PlatformOutcome); tests add `Mantle.Core.Features.TaskManager`, `Xunit`, and `using static` of TaskMgrCoreTests (its P / Snap / Desk helpers, internal). XAML keys: none.

| Used | Where it is defined |
|---|---|
| GameModePlan.KnownGames / RunExes / SameFile | src/Mantle.Core/Features/GameMode/GameModePlan.cs:71 / :77 / :111 |
| GameModePlan.GameNames (added here) | GameModePlan.cs:98 (reads the private Never[1] at :82) |
| PlatformReply(Outcome, Result, Error), .Ok, .Success, .Fail | src/Mantle.Core/Platform/IPlatform.cs:71, :73, :75, :77 |
| PlatformOutcome.Failed (tests) | IPlatform.cs:51 |
| the sidecar verbs taskmgr.snapshot / close / trim | sidecar/TaskMgr.cs:100 / :101 / :102 (snapshot fields :294-297, :307-308) |
| TaskProc, TaskSnapshot, TaskMember, TaskGroup, TaskActions, TaskGroups, TaskMgrCore (new) | src/Mantle.Core/Features/TaskManager/TaskMgrCore.cs |
| TaskRowState, TaskRecent, TaskMgrActs (new) | src/Mantle.Core/Features/TaskManager/TaskMgrActs.cs |

New names: no type or namespace called TaskProc, TaskSnapshot, TaskGroup, TaskMember, TaskActions, TaskGroups, TaskMgrCore, TaskMgrActs, TaskRowState, TaskRecent or TaskManager in native/ before this commit (searched; only the string "Mantle.TaskManager" in JumpListTests). The Windows set is `SystemNames`, not `System`, so it cannot shadow the System namespace.
