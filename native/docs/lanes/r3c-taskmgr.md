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

## Commit 2: the App half (the window), from the Product Designer's spec

Spec: apps-r3/native/TASK-MANAGER.md (proto/designs b1854f3). FUNCTION is from Electron master 6f5735bb `lib/features/taskmgr.js` and `lib/features.js`, never their look. EM t_632eec gave the defaults: the chord on, the spec's words win, the bar's icon road, Trim hidden, the place kept in the feature's settings.

### What it adds

- **Core** `TaskMgrFeature`, `[Feature("taskmgr", "Task manager (free RAM for games)", true, Chords = ["Ctrl+Shift+Esc"], Rest = true)]`. This is Electron parity: taskmgr.js:1551-1556 (on by default, the chord, rest: true), lib/features.js:33 (exactly Ctrl+Shift: Esc, Ctrl+Esc and Alt+Esc stay Windows'), :41 (the chord table), taskmgr.js:50 (CHORD).
  - The chord opens the window, or brings it to the front. The host takes the chord only while the feature is on, healthy, live and not resting.
  - Game hand-back (taskmgr.js:15-16): Rest = true. A game start stops the feature, the window closes (`taskmgr.close {why:"a game started"}`), and the host gives Ctrl+Shift+Esc back to Windows' Task Manager until the wake.
  - Without a window (`Host.Window` false) it is unhealthy with `NoWindow`, so the chord stays Windows'.
  - Commands:
    - `taskmgr.open {via}`: refused with the spec's words when the feature is off;
    - `taskmgr.view {visible, focused, minimized}`;
    - `taskmgr.closed`;
    - `taskmgr.sample` (F5, Try again);
    - `taskmgr.act` (`TaskMgrActs.ActAsync`);
    - `taskmgr.place` (get, or set {x,y,w,h} DIP in the feature's settings, key "place").
  - Sampling: only while visible (taskmgr.js schedule :160-174): 1.5 s focused, 3 s behind, none when minimised or hidden. A window that just came on screen samples at once. `EveryMs` is the rule.
  - Icons (taskmgr.js pumpIcons :176-194): 6 new apps per sample, through the host's `Icon` (the shared `IconResolver` on the sidecar's "icon" verb). A miss is kept too, so each app is asked once. They go out as `taskmgr.icons`, which is replayed.
  - The model (`taskmgr.model`, replayed) is hand-built JSON (`ModelJson`; Core is IsAotCompatible, so no reflection serializer). Names are in the model for the window to draw; the log gets pids, counts, MB and states only.
- **Core** `TaskMgrLook` (pure):
  - the labels;
  - "11.2 of 16 GB in use" from the snapshot's `mem` (sidecar/TaskMgr.cs:272), warn from 85 %;
  - the row's sub line and UIA name;
  - the outcome line, its ink and its buttons;
  - the force line;
  - find;
  - `Rows` (biggest first, a closed row kept 4 s after its processes are gone).
- **Core** `LauncherService.OpenTaskMgr`: the "Mantle Task Manager" row (`mantle:taskmgr`) opens Mantle's window. If it can't, the row opens its old target and the log says why. (The same shape as r3a's OpenSettings; the two touch the same method, so a merge needs both hunks.)
- **App** `Surfaces/TaskManagerWindow/TaskMgrSurface(.List).cs`, `[Surface("taskmgr", AtStart = true)]`. It is a listener only; the window is made on each open, and Close destroys it.
  - A real top-level window titled "Mantle Task Manager", in Alt+Tab and on the bar's list. It uses OverlappedPresenter with the system border and no title bar: the system's resize grips, resizable, min and max allowed.
  - Its client area is ONE island, radius 20, with the Levitate layers lined up on every move and resize.
  - The header (minus Minimise and Close) is the drag area (`InputNonClientPointerSource` Caption).
  - Close, Alt+F4 and the bar's Close sink out, then destroy the window.
  - Place: the saved place if it still lies on a display, else 640 x 560 centred on the work area with the pointer. The minimum 520 x 420 is held on resize. Maximise becomes the work area less 12 all round, and a second maximise goes back. The place is saved 500 ms after the last move or resize.
  - Header 56: the title (16/600 LvFontDisplay), the reading (13, tabular) over a 120 x 4 meter (LvBarFillOn track, LvBarInk2 fill, LvBarWarn from 85 %), and Minimise and Close at 32 (Close hovers LvBarDown).
  - Find 36: inset 12, radius 8, on LvBarFillOn, with its clear at 28. Column heads 28: "App" and "Memory" are words.
  - Rows 48, radius 8:
    - the icon 20, or the 20 x 20 radius-5 letter tile;
    - the name (13/500) over the sub line (12);
    - the memory (13, tabular);
    - the 136-wide actions cell: Close and Force (Force's text LvBarDown) on hover, keyboard focus, or always on a touch screen; otherwise the outcome line.
    - Hover LvBarFillHover; the focused row LvBarFillOn.
    - Rows are keyed, so the same element stays per row and focus survives a sample. Order is memory only; nothing animates.
  - Force confirm: the row turns 88 tall with the line "Force close <name>? Anything unsaved in it is lost.", "Force close" (LvBarDown at .18, text LvBarDown) and "Cancel". Focus goes to Cancel, and Esc cancels.
  - States:
    - 8 placeholder rows if the first sample is over 300 ms;
    - the error box ("Mantle couldn't read the running apps", the reason, Try again, Open Windows Task Manager);
    - "No app matches “<text>”" with Clear.
  - Foot 32: "Updates every 1.5 s" and "Open Windows Task Manager" (`topbar.taskmgr`).
  - Keys:
    - Ctrl+F goes to the field. Down from the field enters the list, and Up from the first row goes back to it. Esc in the field clears it.
    - Up/Down, Home/End and PageUp/PageDown move between rows.
    - Delete = Close, Shift+Delete = Force (the confirm). F5 samples.
    - Esc elsewhere does nothing.
  - UIA: the list is a List. Each row is a ListItem named "<name>, <memory>" with ItemStatus = its outcome. The outcome line is a polite live region, raised when it changes.
  - Motion: LiftIn on open while the whole window fades in, a fade of the whole window on close (`WindowFrame.Arrive`/`Leave`);
    reduced motion is a 120 ms fade.
- **App** `App.xaml.cs`: `TaskMgrFeature.Configure(Window: true, Clock, Icon: an IconResolver on the sidecar, MantlePid)` and `launcher.OpenTaskMgr`.

### Spec over Electron (Core b0906ba5's words changed here, with their facts)

| Where | Electron's words (b0906ba5) | Now (the spec's) |
|---|---|---|
| TaskMgrCore.MbText | "532 MB" / "1,234 MB" | "312 MB" under 1 GB, "1.42 GB" from 1 GB (the rounded MB at 1024) |
| ProtectedWhy, Mantle | "Mantle itself: close Mantle from its tray menu" | "Mantle can't close itself here" |
| ProtectedWhy, a Windows service / Explorer / Part of Windows | three long lines | "Windows needs this" |
| ProtectedWhy, anti-cheat | "A game's anti-cheat: closing it stops the game from starting" | "Anti-cheat: close the game first" |
| ProtectedWhy, Lively (not in the spec) | "Lively, your wallpaper app: Mantle never closes it" | "Your wallpaper app: Mantle leaves it running" (decision) |
| ProtectedWhy, a game's client (not in the spec) | "A game's client (Riot Client, League): …" | "A game's client: Mantle leaves it running" (decision) |
| ProtectedWhy, another Mantle (not in the spec) | "Another Mantle (its sidecar runs here)" | "Another Mantle: close it from its tray" (decision) |
| TaskMgrActs, a closed row (Recent) | "Closed · freed about N MB" | "Closed · freed 310 MB" |
| TaskMgrActs, force needsConfirm title | "Do you want to force close <name>?" plus a text line | "Force close <name>? Anything unsaved in it is lost." (text null) |
| TaskMgrActs, a refused close's row state | Why = "Not closed: <reason>" | Why = the bare reason. The row reads "Refused · <reason>", or "Refused" with no reason (the no-colon rule). The command's answer keeps "Not closed: <reason>". |

Unchanged on purpose: the still-running reasons stay in `TaskRowState.Why` (the row shows the spec's "Still running · it may be asking to save"). Trim's words are unchanged: Trim stays in Core, and the v1 window does not offer it.

### Decisions on spec gaps

- **The window's frame:** OverlappedPresenter with the system border and no title bar. That gives the system's own resize grips (outside the island, not drawn 8 DIP grips) and its shadow. The island has no float-shadow bitmap: a real window can't keep a click-through shadow room round itself.
- **Maximise:** the work area less 12 all round. A second maximise (Win+Up, a double-click on the header) goes back to the size before.
- **The sub line:** "N processes" for more than one, else the exe's file name. The snapshot carries no publisher.
- **Find:** the app's name, its file name, or exactly one of its PIDs. A digit doesn't match inside a PID.
- **A closed row:** the window keeps the row's last look for its 4 s after its processes are gone (`_kept`), then it leaves.
- **Touch:** a screen with touch points (GetSystemMetrics SM_MAXIMUMTOUCHES > 0) always shows Close and Force.
- **Esc in the confirm cancels.** Enter on the focused button is the Button's own.
- **"Open Windows Task Manager"** runs `topbar.taskmgr` (Taskmgr.exe directly, so it opens even while Mantle holds the chord). With the top bar feature off, it says so in the log.

### Not built (named so nobody assumes it)

- The list's 24 DIP edge fades: no opacity mask in WinUI, the same gap as Settings and notes.
- The 8 DIP drawn grips: the system's own resize borders are used.
- The float shadow: see the frame decision.
- The publisher on the sub line (not in the snapshot).
- Trim, Get ready to game, and the other pages (not in v1, by the spec).
- A UI test for the window.
- Electron's keep-ready warm window: Close destroys it, by the spec.

### Check at the first run

- `InputNonClientPointerSource` Caption on a window whose presenter has a border and no title bar.
- The system border colour off (DWMWA_BORDER_COLOR none) with the clear backdrop.
- The corners outside radius 20.
- The resize minimum held through AppWindow.Changed.
- Maximise caught and turned into the work area less 12.
- The meter fill's width.
- Icons decoded by `BarLook.Pic`.

Tests (written, not compiled or run):
- TaskMgrCoreTests: 2 facts changed (protected words, MbText).
- TaskMgrActsTests: 4 facts changed (the protected answer and row state, the force title, Closed · freed, the refused row's bare reason).
- TaskMgrLookTests: 5 facts, new.
- TaskMgrFeatureTests: 7 facts, new.

### Resolve table, commit 2

Usings, Core: `System`, `System.Collections.Generic`, `System.Globalization`, `System.Linq`, `System.Text.Json`, `System.Text.Json.Nodes`, `System.Threading.Tasks` (BCL); `Mantle.Core.Commands` (CommandResult) in TaskMgrFeature.cs. Tests add `Mantle.Core.Features`, `Mantle.Core.Features.TaskManager`, `Mantle.Core.Keys` (ChordTable), `Xunit`, `System.Reflection`, and `using static` TaskMgrCoreTests.

Usings, App: `Mantle.App.Native` (Win32, TransparentBackdrop); `Mantle.App.Shell.Levitate` (IslandsInk, LevitatePanel, LevitateMotion); `Mantle.App.Surfaces.Launcher` (LauncherGrid, LauncherStack); `Mantle.Core.Features.TaskManager`; `Mantle.Core.Look` (ThemePayload); `Mantle.Core.Look.Levitate` (Track, Motion, LevitateTokens); `Microsoft.UI.Dispatching`, `Microsoft.UI.Input` (InputNonClientPointerSource, NonClientRegionKind), `Microsoft.UI.Text`, `Microsoft.UI.Windowing` (OverlappedPresenter, OverlappedPresenterState, DisplayArea, DisplayAreaFallback, AppWindow, AppWindowChangedEventArgs), `Microsoft.UI.Xaml` (+ `.Automation`, `.Automation.Peers`, `.Controls`, `.Documents` Typography, `.Input`, `.Media`), `Windows.Graphics` (RectInt32, PointInt32, SizeInt32), `Windows.System` (VirtualKey).

XAML keys: LvBarInk, LvBarInk2, LvBarWarn, LvBarOk (Theme/Levitate.xaml:53 / :73), LvBarDown, LvBarFillHover, LvBarFillOn, LvBarFillPressed, LvFontDisplay.

| Used | Where it is defined |
|---|---|
| TaskMgrFeature (new): Chord, Host, Current, Open, View, EveryMs, Model, ModelJson; commands open / view / closed / sample / act / place; OnChord | src/Mantle.Core/Features/TaskManager/TaskMgrFeature.cs:33, :45, :52, :129, :161, :172, :222, :281; :88-:100; :110 |
| TaskMgrLook (new): Tone, Refused, Closed, ForceLine, NoMatch, Memory, MemoryOf, Sub, Label, Outcome, Matches, Rows; TaskRowView / TaskMemView / TaskModelView | TaskManager/TaskMgrLook.cs:28, :47, :49, :52, :54, :57, :71, :80, :83, :87, :102, :115; :10 / :14 / :17 |
| TaskMgrCore.ProtectedWhy, WindowsWhy / MantleWhy / AntiCheatWhy (new), MbText, BuildGroups, TaskSnapshot.Parse, TaskGroup | TaskManager/TaskMgrCore.cs:117, :131, :257, :159, :24, :43 |
| TaskMgrActs (ctor, Built, StateOf, Update, ActAsync), TaskRowState | TaskManager/TaskMgrActs.cs:55, :66, :69, :72, :121, :12 |
| LauncherService.OpenTaskMgr (new), its use in Launch | src/Mantle.Core/Features/Run/LauncherService.cs:171, :188 |
| LauncherService.SidecarOf | LauncherService.cs:151 |
| IconResolver (ctor), ForAsync | src/Mantle.Core/Features/Icons/IconCache.cs:89, :106 |
| IFeatureContext.Platform / OnChord / Health / Enabled / OnEnabled / Settings / Broadcast / Replay | src/Mantle.Core/Features/IFeature.cs:124 / :131 / :138 / :141 / :144 / :147 / :153 / :156 |
| IStore.TryGet / SetAsync, StoreWrite | src/Mantle.Core/Data/IStore.cs:46 / :52, :19 |
| HostClock.Time / Later | src/Mantle.Core/Features/HostClock.cs:28 / :42 |
| ChordTable.IsChord, "Ctrl+Shift+Esc" in the table | src/Mantle.Core/Keys/ChordTable.cs:27, :20 |
| CommandResult (Success, Fail) | src/Mantle.Core/Commands/ICommandBus.cs:63 |
| FeatureStop (Rest) | src/Mantle.Core/Features/IFeature.cs:89 |
| topbar.taskmgr (Windows' Task Manager) | src/Mantle.Core/Features/TopBar/TopBarFeature.Commands.cs:130 |
| sidecar taskmgr.snapshot "mem" | sidecar/TaskMgr.cs:272, :307 |
| Track, Motion.SinkOut / LiftIn, LevitateTokens.Ease | src/Mantle.Core/Look/Levitate/Motion.cs:44, :66 / :75; LevitateTokens.cs:161 |
| LevitateMotion.Play / Reduced, LevitatePanel, IslandsInk.Token / Color / AccentBrush | as in r3b-notes.md's table (Shell/Levitate) |
| BarLook.Pic (the bar's picture road) | src/Mantle.App/Surfaces/Bar/Notifications/BarLook.cs:119 |
| FrameNative.GetCursorPos | src/Mantle.App/Surfaces/Bar/Frame/FrameNative.cs:10 |
| Win32 (ShowWindow, SW_SHOW, SetForegroundWindow, GetDpiForWindow, DwmSetWindowAttribute, DWMWA_*, DWMWCP_DONOTROUND, Get/SetWindowLongPtr, GWL_EXSTYLE, WS_EX_*, SetLayeredWindowAttributes, LWA_ALPHA) | src/Mantle.App/Native/Win32.cs (as in r3a-settings.md's table) |
| GetSystemMetrics(SM_MAXIMUMTOUCHES = 95) (new, a local DllImport) | TaskMgrSurface.List.cs (Touch) |
| TaskRow / TaskRowPeer (new; ContentControl, ListItem) | src/Mantle.App/Surfaces/TaskManagerWindow/TaskMgrSurface.List.cs (end) |
| test kit: Rig, FakePlatform.Answer / Calls, Host.RouteChord / Wanted / RestAllAsync / WakeAllAsync / SetEnabled, Events.Published, Hub.Piece | tests/Mantle.Core.Tests/Features/HostTestKit.cs:254-; Platform/FakePlatform.cs:44, :36; as NotesFeatureTests uses them |

New names: no other TaskMgrFeature, TaskMgrLook, TaskRowView, TaskMemView, TaskModelView, TaskMgrSurface, TaskRow or TaskRowPeer in native/ (searched). The App namespace is `Mantle.App.Surfaces.TaskManagerWindow`, not `.TaskManager`, so it can't collide with `Mantle.Core.Features.TaskManager`.

## Commit 3: the Product Designer's fixes (t_420e84 / t_eb6cee)

The owner said YES (via the EM): Ctrl+Shift+Esc opens Mantle Task Manager, on by default, with the game hand-back. Kept as built.

- **T1, T3: kept as built** (the PD said ok). T1 is the protected wording (Lively, a game's client, another Mantle). T3 is the sub line: "N processes", else the exe name.
- **T2, corners:** the system border, grips and shadow stay, but the window now asks DWM for `DWMWCP_ROUND` (was `DWMWCP_DONOTROUND`). `Win32.DWMWCP_ROUND = 2` is new.
  - The island radius goes from 20 to 8 (`TaskMgrSurface.Radius`, the LvRadiusCtlL value). One constant feeds the panel, the panel grid and `LevitatePanel("taskmgr", r)`, so the Levitate layers follow.
  - This replaces the commit-2 notes "radius 20" (:93) and "the corners outside radius 20" (:163).
- **T4, touch:** `GetSystemMetrics(SM_MAXIMUMTOUCHES)` and its DllImport are gone.
  - `_root` takes PointerPressed and PointerMoved, handled ones too, and keeps `_lastTouch` = whether the last pointer in the window was touch.
  - Close and Force show always only while `_lastTouch` is true; a mouse or pen brings back hover/focus. Rows repaint only when it flips.
  - A window made again starts as not touch. This replaces commit 2's "Touch" decision (:145).
- **The outcome on line 2** (the PD's own spec error: the cell is 136 wide, but 5 of 9 lines measure 151-236 px):
  - The outcome TextBlock now sits in the words stack under the name. When there is an outcome it stands in place of the sub line (sub collapsed); otherwise the sub line shows.
  - It is in its own ink (LvBarOk / LvBarWarn / LvBarInk2 by tone, unchanged), one line with an ellipsis, and the whole line is its tooltip.
  - The 136 cell (`ActionsDip`) holds only Close and Force, still shown on hover/focus when offered. The outcome no longer hides the buttons, and the buttons no longer hide it.
  - The polite live region moves with the text; ItemStatus is unchanged.
  - Core: `TaskMgrLook.SecondLine(sub, outcome)`.
- **The foot follows the real rate:** "Updates every 1.5 s" while focused, "Updates every 3 s" behind. The constant `TaskMgrLook.Updates` is replaced by `TaskMgrLook.UpdatesLine(focused)`, which reads `TaskMgrFeature.FocusedMs` / `BehindMs` (one source). The App sets it at build and in `View()`, which runs on every activation change.
- **`_list` Padding 12,4,12,4** (was 12,0,12,4): the top 4 keeps the first row's focus ring from being clipped.

Tests: `TaskMgrLookTests` +2 facts (the foot words for both rates and that they are the feature's own; line 2 = outcome else sub), now 7. Lane facts: Acts 8, Core 8, Feature 7, Look 7 = 30. Written, not compiled or run.

### Check at the first run (commit 3)
- T2: DWM's 8 scales with DPI (at 150 % DWM rounds about 12 physical px while the island's 8 DIP is also 12). Look at 100 % and 150 % for a gap or a double edge at the corners.
- T4: a touch tap shows Close/Force on all rows; moving the mouse afterwards hides them again except on hover/focus.
- Line 2: "Still running · it may be asking to save" ellipsizes at 640 wide; Narrator reads the outcome once.
- The foot switches between 1.5 s and 3 s when the window loses and regains focus.

### Resolve table, commit 3

| Used | Where it is defined |
|---|---|
| TaskMgrLook.UpdatesLine / Secs / SecondLine (new) | src/Mantle.Core/Features/TaskManager/TaskMgrLook.cs:134 / :136 / :140 |
| TaskMgrLook.OpenWindows (the const line, Updates removed) | TaskMgrLook.cs:33 |
| TaskMgrFeature.FocusedMs / BehindMs / EveryMs | src/Mantle.Core/Features/TaskManager/TaskMgrFeature.cs:40 / :172 (same namespace) |
| CultureInfo.InvariantCulture | System.Globalization (TaskMgrLook.cs:3) |
| Win32.DWMWCP_ROUND (new) | src/Mantle.App/Native/Win32.cs:60 |
| TaskMgrSurface.Radius = 8 | src/Mantle.App/Surfaces/TaskManagerWindow/TaskMgrSurface.cs:41; LvRadiusCtlL at src/Mantle.App/Theme/Levitate.xaml:104 |
| the DWM call | TaskMgrSurface.cs:124 |
| View() sets the foot | TaskMgrSurface.cs:255 (_updates field: TaskMgrSurface.List.cs:29; _focused: TaskMgrSurface.cs:50) |
| _list padding | TaskMgrSurface.List.cs:119 |
| OnAnyPointer / _lastTouch (new) | TaskMgrSurface.List.cs:161 / :487; AddHandler at :154-155 |
| UIElement.PointerPressedEvent / PointerMovedEvent, AddHandler | Microsoft.UI.Xaml (List.cs using :11) |
| PointerEventHandler, PointerRoutedEventArgs | Microsoft.UI.Xaml.Input (List.cs using :16) |
| Microsoft.UI.Input.PointerDeviceType.Touch | written fully qualified (no new using) |
| the outcome on line 2 | TaskMgrSurface.List.cs:376 (words stack), :382 (actions cell), :450 (tooltip), :455 (SecondLine) |
| ToolTipService.SetToolTip | Microsoft.UI.Xaml.Controls (List.cs using :14) |
| tests | tests/Mantle.Core.Tests/Features/TaskManager/TaskMgrLookTests.cs:90, :100 (usings :1-6, no new ones) |
| XAML keys | LvRadiusCtlL named (value 8, not read at run time); LvBarOk / LvBarWarn / LvBarInk2 unchanged |
