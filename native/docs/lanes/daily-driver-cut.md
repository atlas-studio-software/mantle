# Lane notes: the daily-driver cut list (native/r19-topbar-stats, overnight 2026-11-29)

Brief (the EM, t_1773c9): the owner has run native r19 live since 2026-11-28. These are the PARITY rows that are
still `todo` and that he meets in daily use, ranked by how often (top bar, launcher, windows/snap, timer/notes, the
settings he uses, tray/startup). At most 25. Each row: the PARITY id(s), what, the Electron source on master
6f5735bb (file:line), a size (S / M / L), and where it lands (Core = pure Mantle.Core with xUnit tests; App = the
Mantle.App surface / XAML; WDE = mostly a new screen, left to the Windows Desktop Engineer).

How the native state was checked: by reading the r19-topbar-stats tree at 93309cb5, not by running it. A row
marked `todo` in PARITY that turned out to be built (for example the launcher's calculator, LauncherGroups.cs:100,
and the Layouts submenu, TopBarMenu.CallFor) is left out.

Electron paths: `model.js` = ui/topbar/model.js, `topbar.js` = ui/topbar/topbar.js, `launcher.js` =
ui/launcher/launcher.js, all at origin/master 6f5735bb.

## The list

| # | PARITY | What (daily hit) | Electron (master) | Size | Lands |
|---:|---|---|---|---|---|
| 1 | TOP-165, TIMER-009 | The timer button opens its menu hung from its right edge (240 px); a second click closes it. Today the native button only calls `timer.state` (TopBarSurface.cs:396-400): no timer can be started from native at all | topbar.js:194 openTool, :216 toolClick | M | Core + App |
| 2 | TOP-166, TIMER-010, -012 | Idle menu: 5 / 15 / 25 / 50 minutes, Custom…, Stopwatch | model.js:265 TIMER_PRESETS, :270 presetItems, :288 timerMenu (idle arm :308-315) | S | Core |
| 3 | TOP-168, TIMER-013..017 | Running timer menu: info "<label> timer · ends <h:mm>", Pause/Resume, Add 5 minutes, Cancel timer (asks first), Start another ▸ | model.js:292-299 | S | Core |
| 4 | TOP-169, TIMER-018..022 | Stopwatch menu: info "Stopwatch · running / paused at <t>", Pause/Resume, Reset to 0:00, Stop stopwatch (asks first), Start a timer ▸ | model.js:300-307 | S | Core |
| 5 | TOP-170, TIMER-023..025 | The menu's warn rows: no state yet, not kept across a restart, done pop-up failed | model.js:316-318 | S | Core |
| 6 | TOP-167, TIMER-011 | Custom… turns into a box ("Minutes (12) or h:mm (1:30)", max 12); a digit typed with the menu open starts it; a bad length keeps the box and says why; Enter starts `timer.start {text}` | topbar.js:495-500 activate, :725-729 digit, :768-783 commitEdit | M | Core + App |
| 7 | TOP-161, TOP-162, TIMER-003..005 | The running face: glyph + "18:42" (tabular, min 4.6ch), tooltip "<label> timer · ends <h:mm>"; paused: pause glyph, muted, "paused with <t> left"; stopwatch counts up | model.js:276-286 timerCell, topbar.js:157-171 toolsHtml | S | Core + App |
| 8 | TOP-163, TIMER-006 | The face redraws once per shown second (next change + 15 ms, min 20); nothing ticks idle or paused | topbar.js:173-188 retick, tickCell | S | App (Core TimerCore.BarRedrawMs exists) |
| 9 | TOP-171, TIMER-026 | A new `timer.state` while the menu is open replaces its rows, keeping the hovered row and an armed Cancel | topbar.js:203-215 refreshToolMenu, :824-835 | S | Core + App |
| 10 | TOP-172, TIMER-027 | A refused timer command shows "Timer: <reason>" as the strip note | topbar.js:520-525, :782 | S | App |
| 11 | TOP-173 | The notes button: tooltip "Quick notes (Win+Alt+N) · N notes", pressed while the pad is open, amber when a save failed, from `notes.state`. Native draws it from `NotesButton(null)` once (TopBarSurface.cs:323) and never listens | model.js:322-329 notesButton, topbar.js:836 | S | App (Core TopBarModel.NotesButton exists) |
| 12 | TOP-174, NOTE-002 | The notes click sends `notes.toggle {x, app, via, wasOpen}` so the pad opens under the button and gives the keyboard back to the app; native sends no args (TopBarSurface.cs:398) | topbar.js:216-227 toolClick | S | App |
| 13 | LAU-058, LAU-059, LAU-060 | What was typed survives a close and reopen for 90 s (Esc / Win tap); an action that ran starts the next open clean; Win+S brings its own query. Not found in the native launcher | launcher.js:97-100 KEEP_MS | S | Core + App |
| 14 | LAU-101..107, LAU-233..235 | Win+R opens the launcher in Run mode with the last line and the history. Native says "Run (Win+R) is not in the native build yet" (LauncherSurface.Quick.cs:188), so Win+R stays Windows' own Run box | lib/features/run.js:84-89, lib/run-line.js | L | WDE (launcher mode) + Core |
| 15 | LAU-236..257 | The run line planner: folders, URLs, `%VAR%`, `shell:` names, quoted paths, unquoted paths with spaces, other schemes | lib/run-line.js:31 expandEnv, :88 shellFolder, :98 splitFirst, :111 splits, :126 problem | M | Core |
| 16 | LAU-243..245 | Run history: Mantle's own list, newest first, max 50, only lines that ran; completion (starts-with first, then contains) | lib/run-line.js:227 mergeHistory, :240 remember; lib/features/run.js:84 | S | Core |
| 17 | NOTE-005..102 (the pad) | The notes pad window itself (tabs, find, footer, Esc hand-back). No pad surface exists under Mantle.App/Surfaces (Core NotesFeature/NotesPad do) | lib/features/notes.js:156 ensureWin, ui/notes/notes.js | L | WDE |
| 18 | TIMER-060..079 | The timer's done pop-up face (344 x 132, +1 / +5 min, Restart, Dismiss, chime). Native shows the done notice as an own banner (TimerDoneNotice.ToBannerPost, lane r10-timer), so it is not lost, only plainer | lib/features/timer.js:229 showPopup, ui/timer/ | L | WDE |
| 19 | TOP-206, TOP-207, SNAP-103, SWI-124 | The switches he flips in Mantle Settings (top bar hidden / over games, snapping, Alt+Tab). Native has no Settings surface | lib/features/topbar.js (ctx.onOption) | L | WDE |
| 20 | TOP-008, TOP-009, TOP-027 | Re-fit of the left side on a resize, on the 1 s sample and when a note appears | topbar.js (resize listener, renderStats) | S | App (not checked how much native already does) |

Not listed: tray/startup. The native logon task "Mantle Native" exists (Mantle.Core/Boot/LogonTask.cs:25), and the
crash-recovery line is drawn (Crash.RecoveryLine), so BOOT-001..014 read as
Electron-specific install rows, not daily gaps. Not checked on the live desktop.

## Tonight's order

Items 7, 2-5, 1 and 6 (Core), then 1, 7-8 (App), 11, 12, then 13 if there is room: at most 8 commits. Each commit's
resolve table follows below.

## Resolve tables (one per commit; names checked by reading the source, nothing compiled)

### 1. TOP-161, TOP-162: the timer cell (Core TopBarTimer.StateOf / Cell)

Files: src/Mantle.Core/Features/TopBar/TopBarTimer.cs (new), tests/Mantle.Core.Tests/Features/TopBar/TopBarTimerTests.cs (new).

| Reference | Declared at |
|---|---|
| `using Mantle.Core.Features.Timers` | namespace of TimerCore.cs:10 (Timers, not Timer: r10-timer.md) |
| `using Mantle.Core.Features.TopBar` (test) | TopBarModel.cs:8 |
| `using System`, `System.Text.Json.Nodes`; `using Xunit` (test) | BCL; xUnit |
| `TimerKind` `{ Idle, Timer, Stopwatch }` | Timer/TimerCore.cs:23 |
| `TimerState(Kind, Paused, EndAt, LeftMs, TotalMs, Label, StartedAt, StartAt, ElapsedMs, Of)` named args | Timer/TimerCore.cs:26-27 |
| `TimerState.Idle` | Timer/TimerCore.cs:29 |
| `TimerCore.LeftMs(TimerState, long)` / `ElapsedMs(TimerState, long)` | Timer/TimerCore.cs:178 / :181 |
| `TimerCore.FormatClock(long ms, bool up = false)` | Timer/TimerCore.cs:134 |
| `TimerCore.TimeOfDay(long ms, TimeZoneInfo? zone = null)` | Timer/TimerCore.cs:145 |
| `TimerCell`, `TopBarTimer.StateOf`, `.Cell` | TopBarTimer.cs:13, :19, :35 (new; no other type of either name in src or tests) |
| `JsonObject` indexer, `JsonValue.TryGetValue<T>`, the implicit `long`/`bool`/`string`/`double` to `JsonNode` | System.Text.Json.Nodes |
| `TimeZoneInfo.Utc`, `DateTimeOffset.ToUnixTimeMilliseconds`, `Math.Round` | System |
| `[Fact]`, `Assert.Null / Equal / True / False` | xUnit |
| XAML resource keys | none |

### 2. TOP-166, TOP-168, TOP-169, TOP-170: the timer's menu rows (Core TopBarTimer.Menu)

Files: src/Mantle.Core/Features/TopBar/TopBarTimer.cs, src/Mantle.Core/Features/TopBar/TopBarModel.cs (TopBarItem gets
four optional fields at the END of its parameter list, so every existing positional and named call stays as it was;
no deconstruction of TopBarItem exists in src or tests), tests/Mantle.Core.Tests/Features/TopBar/TopBarTimerTests.cs.

| Reference | Declared at |
|---|---|
| new `using System.Collections.Generic`, `using System.Linq` (TopBarTimer.cs) | BCL (`List<T>`, `IReadOnlyList<T>`, `Enumerable.Select / ToList`) |
| `TopBarItem(T, Label, Act, Enabled, …, Key, Items, …, Confirm, Mn, …)` named args | TopBarModel.cs:16-19 |
| `TopBarItem.Ms / Bad / Placeholder / MaxLength` (new) | TopBarModel.cs:22 |
| `TopBarTimer.Presets / AddMs / NoAnswer / CancelAsk / StopAsk / CustomPlaceholder / CustomMax` | TopBarTimer.cs:53-61 |
| `PresetItems` / `Info` / `Sep` / `Menu` | TopBarTimer.cs:63 / :66 / :67 / :72 |
| `StateOf`, `Cell`, `TimerCell.Title / Text` | TopBarTimer.cs:19, :35, :13 |
| `TimerKind.Timer / Stopwatch`, `TimerState.Paused / Kind` | Timer/TimerCore.cs:23, :26 |
| `CultureInfo.InvariantCulture` (fully qualified `System.Globalization`) | BCL |
| `JsonValue.TryGetValue<bool>`, `JsonObject` indexer | System.Text.Json.Nodes |
| Test: `Assert.All`, `Assert.DoesNotContain(IEnumerable<T>, Predicate<T>)`, tuple `Assert.Equal`; `IReadOnlyList<T>[^1]` (Count + indexer) | xUnit; C# index-from-end on Count/indexer types |
| The view's `persist {ok, reason}` and `done {label, popup, reason}` | TimerEngine.cs:548-550 (done), :568 (persist) |
| XAML resource keys | none |

### 3. TOP-165, TOP-167 (Core): the menu machine runs the timer's rows and its Custom… box

Files: src/Mantle.Core/Features/TopBar/TopBarMenu.cs, tests/Mantle.Core.Tests/Features/TopBar/TopBarTimerTests.cs.
What: `TopBarMenu.ForTool` (topbar.js:194 openTool: left = right − 240, at least 4 in); `CallFor` maps timerStart /
timerStopwatch / timerPause / timerResume / timerAdd / timerCancel to timer.start {ms} / .stopwatch / .pause /
.resume / .add {ms} / .cancel (topbar.js:520-525), each labelled "Timer" so a refusal reads "Timer: <reason>"
(TOP-172); `Activate` opens the box for timerCustom like layoutNew; `Commit` checks a Custom… length with
TimerCore.Parse first and keeps the box with the reason (returns null, Edit still set) or calls timer.start {text}
(topbar.js:768-783); `Key` opens Custom… on a digit in the timer's menu and adds a digit that missed the box, capped
at the row's MaxLength (topbar.js:725-729). Difference: a failed start's default words are TopBarMenu.ResultNote's
"it did not happen, and no reason came back", not Electron's "it did not start, …" (the feature always gives a reason).

| Reference | Declared at |
|---|---|
| `TopBarMenu.ForTool`, `ToolW` (new) | TopBarMenu.cs:85, :84 |
| `TopBarMenu.Tool / Ti / Stack / Top / Armed / Edit` | TopBarMenu.cs:53, :50, :59, :63, :60, :61 |
| `MenuLevel.Items / X / Sel / Info / Bad` | TopBarMenu.cs:16, :20, :17, :24, :24 |
| `TopBarMenu.EdgeGap`, `ArmMinMs` | TopBarMenu.cs:48, :47 |
| `MenuCall(Verb, Args, Label)`, `MenuStep`, `MenuDo.Render / Commit / Armed / OpenSub / Nothing / Call` | TopBarMenu.cs:31, :38, :33 |
| `CallFor`'s local `O(params (string K, JsonNode? V)[])` with `it.Ms` (`long?` to `JsonNode?`, the implicit operator) | TopBarMenu.cs (inside CallFor); System.Text.Json.Nodes |
| `TopBarItem.Ms / MaxLength / Act / Confirm / Items` | TopBarModel.cs:16-22 |
| `TopBarTimer.CustomMax` | TopBarTimer.cs:61 |
| `global::Mantle.Core.Features.Timers.TimerCore.Parse(string?)` returns `TimerLength(Ok, Ms, Label, Reason)` | Timer/TimerCore.cs:84, :35 |
| Test: `TimerCore.Junk / Zero` | Timer/TimerCore.cs:50 / :51 |
| Test: `TopBarMenu.Row(TopBarItem it, bool armed)`, `Activate(level, i, now, focus, src)`, `Key(key, now, focus, src)` | TopBarMenu.cs (Row, Activate, Key) |
| Locals in `Key`: `digit`, `ed`, `cap`, `v`, `top`, `cj`, `ck` (none reused later in the method: its own `j`, `level`, `lv`, `sel` stay unique) | TopBarMenu.cs:239-266 |
| XAML resource keys | none |

### 4. TOP-165, TOP-167, TOP-170 (App): the timer button opens its menu

Files: src/Mantle.App/Surfaces/TopBar/TopBarSurface.Timer.cs (new partial), TopBarSurface.cs (the timer button's
click, `_timerBtn`, its pressed wash when drawn while open), TopBarSurface.Menus.cs (InstallTimer from InstallMenus;
PaintTitles repaints the timer's pressed wash; the Commit step re-renders instead of closing when a bad length kept
the box; an info row's warn ink follows `TopBarItem.Bad`; the edit box takes the row's MaxLength, Placeholder and the
name "Timer length"). The face, the tick and the refresh of an open menu are items 5 and 6. Electron: topbar.js:194,
:216, :824, :768-783. UI: TopBarSurfaceTests presses topbar.tool.timer and waits for "topbar: tool pressed: timer";
the new line "tool pressed: timer (open; 8 rows)" still contains it.

| Reference | Declared at |
|---|---|
| new `using System`, `System.Text.Json`, `System.Text.Json.Nodes`, `Mantle.Core.Data`, `Mantle.Core.Features.TopBar`, `Microsoft.UI.Xaml.Controls` (Timer.cs) | BCL; Mantle.Core/Data/JsJson.cs (namespace Mantle.Core.Data); TopBarModel.cs:8; WinUI |
| `JsJson.FromElement(JsonElement)` returns `JsonNode?` | Mantle.Core/Data/JsJson.cs:25, :44 |
| `ISurfaceContext.On<T>(string, Action<T>)` (re-posted to the UI thread, replays the current value) | Shell/ISurface.cs:89 |
| `ISurfaceContext.Log.Line`, `_ctx` | Shell/ISurface.cs:76; TopBarSurface.cs:57 |
| `_subs` (`List<IDisposable>`) | TopBarSurface.cs:67 |
| `_open` (`TopBarMenu?`), `_openKey`, `IsOpen(Button)` | TopBarSurface.Menus.cs:25; TopBarSurface.cs:71, :233 |
| `CloseAll(bool, string)`, `PaintTitles()`, `RenderMenus()`, `InstallMenus()` | TopBarSurface.Menus.cs:161, :175, :272, :50 |
| `_root` (`Grid`), `Ib(string, string)`, `ClearBrush()` | TopBarSurface.cs:60; TopBarSurface.Ink.cs:37; TopBarSurface.cs:177 |
| `TopBarMenu.ForTool`, `.Tool`, `.Top.Items`, `.Edit`, `.Commit()` | TopBarMenu.cs:85, :53, :63, :61, :218 |
| `TopBarTimer.Menu(JsonObject?, long, TimeZoneInfo?)` | TopBarTimer.cs:72 |
| `TopBarItem.Bad / MaxLength / Placeholder / Act` | TopBarModel.cs:16-22 |
| `UIElement.TransformToVisual(...).TransformPoint(default)` (Windows.Foundation.Point), `FrameworkElement.ActualWidth` | WinUI (the same call as TopBarSurface.Ink.cs:88) |
| `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()` | System |
| XAML keys: `LgPress` (electron face) / `LvBarFillOn` (islands, via LvFor) | Theme/Tokens.xaml:31 (light), :101 (dark); Theme/Levitate.xaml:56, :76 |
| XAML keys: `LgWarn` / `LgInk3` (Info rows, bad / plain) | Theme/Tokens.xaml:46, :116 / :26, :96 |

### 5. TOP-161, TOP-162, TOP-163 (App): the running face and its once-a-second tick

Files: TopBarSurface.Timer.cs (TimerFace, Retick, TickCell, PausePath; timer.state now redraws the right side and
re-arms the tick), TopBarSurface.cs (RenderRight draws the cell when one runs: the automation name and tooltip are the
cell's title, as topbar.js's aria-label; padding 0 8 0 7, topbar.css:305; `Retick()` after the first `_shown = true`).
Electron: topbar.js:157-188, topbar.css:305-308. Difference (written in Retick's comment): the tick does not stop while
the bar is hidden by hand, only before the first show; it sets one Run's text per second while a timer runs. The pins
in TopBarIslandsSpecTests still hold: "Glyph(TimerPath, TopBarIslands.Glyph," and "var run = Tabular(c.Value);" stay
in TopBarSurface.cs.

| Reference | Declared at |
|---|---|
| new `using Microsoft.UI.Dispatching`, `using Microsoft.UI.Xaml` (Timer.cs) | WinUI (`DispatcherQueueTimer`; `TextAlignment`, `VerticalAlignment`, `UIElement`) |
| `TopBarTimer.Cell / StateOf`, `TimerCell.Text / Title / Paused` | Core TopBarTimer.cs:35 / :19, :13 |
| `global::Mantle.Core.Features.Timers.TimerCore.BarRedrawMs(TimerState, long)` returns `long?` | Timer/TimerCore.cs:233 |
| `Glyph(string, double, Brush, double stroke = 1.5)` returns `Viewbox`; cast to `UIElement` for the conditional | TopBarSurface.cs:235 |
| `TimerPath` | TopBarSurface.cs:54 |
| `Tabular(string)` returns `Microsoft.UI.Xaml.Documents.Run` | TopBarSurface.cs:349 |
| `Ch()`, `Fit()`, `RenderRight()`, `MakeButton(id, name, bold)` | TopBarSurface.cs:362, :371, :277, :202 |
| `_win` (`Window`, its `DispatcherQueue.CreateTimer()`), `_shown`, `_dark`, `_islands` | TopBarSurface.cs:58, :69, :69; TopBarSurface.Islands.cs:28 |
| `TopBarIslands.TextFs(bool)` | TopBarIslands.cs:57 |
| `_timerView`, `_timerBtn`, `WallMs` | TopBarSurface.Timer.cs:18, :20, :23 |
| new: `PausePath`, `_timerRun`, `_timerTick`, `TimerFace`, `Retick`, `TickCell` | TopBarSurface.Timer.cs:50, :52, :53, :57, :76, :92 |
| `ToolTipService.SetToolTip`, `Microsoft.UI.Xaml.Automation.AutomationProperties.SetName` | WinUI |
| XAML keys `LgInk` / `LgInk2` (electron face) | Theme/Tokens.xaml:24, :94 / :25, :95 |
| XAML keys `LvBarInk` / `LvBarInk2` (islands, via LvFor) | Theme/Levitate.xaml:48, :68 / :49, :69 |

### 6. TOP-171: a new timer.state refreshes the open timer menu (Core RefreshTool + App hook)

Files: TopBarMenu.cs (`RefreshTool`, `Sig`; `Disarm` also matches an armed row by its action inside a tool menu, since
a refresh re-points Armed at the fresh copy while the App's 4 s disarm timer still holds the old one),
TopBarSurface.Timer.cs (the timer.state handler calls RefreshTool and re-renders), TopBarTimerTests.cs (+2 facts).
Electron: topbar.js:203-215 refreshToolMenu (JSON.stringify compare, the hovered row kept unless past the end, the
stack cut to one level, the armed row kept by its act; never while S.edit).

| Reference | Declared at |
|---|---|
| `TopBarMenu.RefreshTool(IReadOnlyList<TopBarItem>)`, `Sig(IReadOnlyList<TopBarItem>?)` (new; no other `Sig` in TopBarMenu) | TopBarMenu.cs:95, :111 |
| `TopBarMenu.Disarm(TopBarItem)` (changed) | TopBarMenu.cs:235 |
| `Tool`, `Edit`, `Armed` (`(TopBarItem Item, long At)?`), `Stack`, `MenuLevel.Items / Sel` | TopBarMenu.cs:53, :61, :60, :59; :16, :17 |
| `Enumerable.FirstOrDefault`, `Select` (`using System.Linq` already at TopBarMenu.cs:3) | BCL |
| `TopBarItem.T / Label / Act / Enabled / Confirm / Ms / Bad / Key / Items` | TopBarModel.cs:16-22 |
| Test: `TopBarMenu.PushSub(level, i, rowLeft, rowRight, rowTop, srcKind)` returning `(bool Pushed, int? Title, bool Refresh)` | TopBarMenu.cs:328 |
| Test: `TopBarMenu.ForStat(string)`, `Assert.Single`, `Assert.Same` | TopBarMenu.cs (ForStat); xUnit |
| App: `_open is { Tool: "timer" } o`, `RenderMenus()`, `TopBarTimer.Menu`, `_timerView`, `WallMs` | TopBarSurface.Menus.cs:25, :272; TopBarTimer.cs:72; TopBarSurface.Timer.cs:18, :23 |
| XAML resource keys | none |

### 7. TOP-173: the notes button follows notes.state

Files: src/Mantle.App/Surfaces/TopBar/TopBarSurface.Notes.cs (new partial: `_notesView`, `InstallNotes`,
`NotesBadFace`), TopBarSurface.cs (RenderRight draws the button from `TopBarModel.NotesButton(_notesView)`, no longer
`NotesButton(null)`: tooltip with the count, pressed wash while open, amber glyph and a 5 DIP warn dot after a failed
save), TopBarSurface.Menus.cs (InstallMenus calls InstallNotes). Electron: topbar.js:168-169, :836; model.js:322-329;
topbar.css:140, :309-310. The automation name stays "Quick notes" (topbar.js aria-label; TopBarSurfaceTests:175).
The pin "Glyph(NotePath, TopBarIslands.Glyph," stays in TopBarSurface.cs.

| Reference | Declared at |
|---|---|
| new `using System.Text.Json`, `System.Text.Json.Nodes`, `Mantle.Core.Data`, `Microsoft.UI.Xaml`, `Microsoft.UI.Xaml.Controls`, `Microsoft.UI.Xaml.Shapes` (Notes.cs) | BCL; Mantle.Core/Data/JsJson.cs; WinUI (`UIElement`, `VerticalAlignment`; `StackPanel`, `Orientation`; `Ellipse`) |
| `TopBarModel.NotesButton(JsonObject?)` returns `(bool Open, bool Bad, string Title)` | Core TopBarModel.cs:281 |
| the event `notes.state`, replayed; its fields `open`, `count`, `saved {ok, reason}` | Core Notes/NotesFeature.cs:35, :125; :339-344 |
| `JsJson.FromElement`, `ISurfaceContext.On<T>`, `_subs`, `_ctx` | Data/JsJson.cs:44; Shell/ISurface.cs:89; TopBarSurface.cs:67, :57 |
| `RenderRight()`, `Fit()`, `Glyph(...)`, `NotePath`, `Ib(...)` | TopBarSurface.cs:277, :373, :235, :55; TopBarSurface.Ink.cs:37 |
| new: `_notesView`, `InstallNotes`, `NotesBadFace(UIElement)` | TopBarSurface.Notes.cs:17, :20, :30 |
| local `noteGlyph` (no other `noteGlyph` in RenderRight) | TopBarSurface.cs:331 |
| XAML keys `LgWarn` (electron) / `LvBarWarn` (islands, via LvFor) | Theme/Tokens.xaml:46, :116; Theme/Levitate.xaml:52, :72 |
| XAML keys `LgPress` / `LvBarFillOn`; `LgInk` / `LvBarInk` | as in tables 4 and 5 |

### 8. TOP-174 (NOTE-002): the notes click sends notes.toggle {x, app, via, wasOpen}

Files: TopBarSurface.Notes.cs (`_notesBtn`, `OnNotesPress`, `NotesX`), TopBarSurface.cs (the notes button's click and
`_notesBtn`). Electron: topbar.js:216-227. Any open menu closes first (no refocus). `x` is the button's right edge in
screen DIP (window.screenX + rect.right); native NotesFeature reads only `app` and `wasOpen` today (NotesFeature.cs
:182-198) and has no pad to place, so `x` is for the pad screen when it comes (WDE, cut list row 17). A refusal now
shows on the strip: native answers every press with NotesFeature.NoSurface ("the notes pad is not drawn in native
Mantle yet, so Win+Alt+N stays Windows' own"), so a press says that instead of doing nothing. UI: the log line still
starts "tool pressed: notes" (TopBarSurfaceTests:176); not checked: whether the 8 s strip note that now follows the
press in TopBarSurfaceTests disturbs its theme half (Face(bar) is measured 400 ms later, with the note on screen in
both themes).

| Reference | Declared at |
|---|---|
| new `using System` (Math), `using Mantle.Core.Features.TopBar` (TopBarModel) in Notes.cs | BCL; TopBarModel.cs:8 |
| `TopBarModel.NotesButton(_notesView).Open` | TopBarModel.cs:281 |
| `_open`, `CloseAll(bool, string)`, `_focus` (`JsonObject?`), `_hwnd`, `_root`, `SetNote(string?)` | TopBarSurface.Menus.cs:25, :161; TopBarSurface.cs:72, :59, :60, :416 |
| `ISurfaceContext.CallAsync(string, JsonObject?)` returns `ValueTask<CommandResult>` | Shell/ISurface.cs:86 |
| `CommandResult(bool Ok, JsonElement Result, string? Error)` | Core Commands/ICommandBus.cs:63 |
| `Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(IntPtr, out Win32.RECT)`, `RECT.Left` | Bar/Frame/FrameNative.cs:13; Native/Win32.cs:101 |
| `Mantle.App.Native.Win32.GetDpiForWindow(IntPtr)` returns `uint` (the same `Math.Max(1, …) / 96.0` as TopBarSurface.Ink.cs:78) | Native/Win32.cs:107 |
| the command `notes.toggle` and its args `app`, `wasOpen`, `via` | Core Notes/NotesFeature.cs:126, :182-198 |
| new: `_notesBtn`, `OnNotesPress`, `NotesX` | TopBarSurface.Notes.cs:32, :38, :52 |
| implicit `double?` / `bool` / `string` to `JsonNode?`; `JsonNode.DeepClone()` | System.Text.Json.Nodes |
| XAML resource keys | none new |

### 8a. Fix to item 8 (CEO review via the EM t_3cb9a4): the refused-notes note shows once per run

**Undone 12-30 (lane n-keys): every refused press says why, as Electron does.** The once-per-run rule was for the time when
native had no notes pad, so every press was refused. `NotesRefusalNote` is a plain function now and keeps nothing; the rest of
this section describes what was.

The strip note "Quick notes: <reason>" now shows only for the FIRST refused notes press of the app process; every later
refusal is one log line, "tool pressed: notes (refused: <reason>; said once on the strip already)", and no note. The
once-per-run rule is in Core (`NotesRefusalNote`, pinned by xUnit `NotesRefusalNoteTests`, 3 facts). The App keeps ONE
instance in a `static readonly` field, because a surface can be destroyed and made again in the same process
(SurfaceHost.cs:97-100 `Slot.Create` calls `_d.Create()` anew), and a per-surface field would show the note again.

TopBarSurfaceTests' theme half: yes, the note could be on screen. The notes press (TopBarSurfaceTests.cs:176) is the
run's first refusal, so it still shows the note; SetNote runs right after the logged line that Press waits for
(TopBarSurface.Notes.cs:48-49), the note lives 8 s (TopBarSurface.cs:426-427), and Face(bar) is read 400 ms later
(:196-197 after this change) and again after the dark switch (:202), well inside 8 s. Fix chosen: the UI test now
presses notes a second time, asserts the once-per-run rule from the log (exactly one "topbar: note: Quick notes: "),
then waits up to 10 s for a "topbar: note cleared" AFTER that note before the theme half (TopBarSurfaceTests.cs
:177-192). Why this over a fixture/flag: it adds no test-only road to the App, and it turns the new rule into a
functional UI check. Cost: about 8 s on that one test. If the press is not refused (a pad exists), the block is
skipped and says so.

| Reference | Declared at |
|---|---|
| new type `Mantle.Core.Features.TopBar.NotesRefusalNote` (sealed class) | Core Features/TopBar/NotesRefusalNote.cs:12 |
| new: `NotesRefusalNote.Prefix`, `NoReason`, `AlreadySaid` (const string) | NotesRefusalNote.cs:14, :16, :18 |
| new: `_shown` (int), `Next(string?)` returns `string?`, `Shown` (bool), `static Text(string?)` returns `string` | NotesRefusalNote.cs:20, :23, :26, :29 |
| new `using System.Threading` (Interlocked, Volatile) in NotesRefusalNote.cs (Core has ImplicitUsings disabled) | BCL System.Threading |
| new: `static readonly NotesRefusalNote NotesRefusal` | App TopBarSurface.Notes.cs:54 |
| changed: `OnNotesPress` (local `note`, the log line, `SetNote(note)`) | TopBarSurface.Notes.cs:39, :47-49 |
| `NotesRefusalNote` in Notes.cs via the existing `using Mantle.Core.Features.TopBar` | TopBarSurface.Notes.cs:5 |
| new test class `Mantle.Core.Tests.Features.TopBar.NotesRefusalNoteTests` and its 3 facts | Core.Tests Features/TopBar/NotesRefusalNoteTests.cs:13, :16, :34, :43 |
| new usings in NotesRefusalNoteTests.cs: `System.Threading.Tasks` (Parallel), `Mantle.Core.Features.Notes` (NotesFeature.NoSurface), `Mantle.Core.Features.TopBar`, `Xunit` | BCL; Core Notes/NotesFeature.cs:12, :51; TopBar/NotesRefusalNote.cs:3; xunit 2.9.3 `Assert.Single(IEnumerable<T>, Predicate<T>)` |
| UI test: `Host.LogContains`, `Host.Until(Func<bool>, int, int)`, `Tail(string)`, `Press(...)` | UiTests Host.cs:87, :79; TopBarSurfaceTests.cs:66, :133 |
| UI test: `System.Text.RegularExpressions.Regex.Matches` (fully qualified, as at :160) | BCL |
| the log lines matched: `note: <text>`, `note cleared`, `note cleared after 8 s` (prefixed "topbar: ") | TopBarSurface.cs:422, :427 |
| XAML resource keys | none new |

### 8b. TopBarSurfaceTests `Press`: an element gone under its own press (EM t_9c78e7)

Run 20261130-013304-4447c2 (gh 46335630941) failed at TopBarSurfaceTests.cs:174, the timer press:
`InvokePattern.Invoke()` threw `Win32Exception` 0x8000000B, and no app log came back. `Press` now never presses
twice. It counts the expected line before the press, then:
- Invoke throws 0x8000000B: the log decides. The line came again, so the handler ran and its own redraw replaced the
  element: pass, with one Console line "<id> replaced during its own press". It did not come: fail (a lost click).
- any other Invoke error: rethrown as AssertFailedException.
- every failure, including "pressed but logged nothing", carries the app log's last 40 lines.

The wait is now for one MORE line than before the press, not "the log contains it". Every Press line in this test is
new at its press (checked: the 11 calls at :155-192), so this is stricter and changes no green path.

| Reference | Declared at |
|---|---|
| new: `const int ElementGone` (0x8000000B), `static bool IsGone(Win32Exception)` | TopBarSurfaceTests.cs:135, :137 |
| changed: `Press(App, AutomationElement, string, string)` | TopBarSurfaceTests.cs:144 |
| `Count(string, string)`, already in the partial class (not declared again) | TopBarPingTestTests.cs:136 |
| `Find`, `Tail(string)`, `Host.Until(Func<bool>, int, int)` | TopBarSurfaceTests.cs:125, :66; Host.cs:79 |
| `System.ComponentModel.Win32Exception` (`NativeErrorCode`, `HResult`), written out in full; `AssertFailedException(string, Exception)` | BCL; MSTest 3.6.4 |
| new usings | none |
| XAML resource keys | none |

### 10. The right side keeps its buttons (the CEO t_f742ea via the EM t_e3d0ea)

RenderRight cleared both panels and made every stat cell, the timer and the notes button again on each redraw, so a
UIA element found before a redraw went stale (run 20261130-013304-4447c2: UIA 0x8000000B on the timer's Invoke). Now each of them is made once per key (Core KeptPool), its Click and drag
wired once (MakeCell, MakeTool), and restyled in place (StyleCell, StyleTools: face/words, tooltip, automation name,
fill, inks, sizes). The panels change only through Core TopBarRight.Steps, which inserts or removes what comes or goes
(the strip note, "stats paused", a stat that appears or goes) and never takes out a kept child while the kept order
holds, so a kept button stays in the tree, keeping its pointer capture. The close branch of OnTimerPress (CloseAll ->
Render -> RenderRight) goes through the same path. Kept: topbar.stat.<key> (cpu, mem, gpu, net, ping), topbar.tool.timer,
topbar.tool.notes. Not buttons, still made again: the strip note row (topbar.note) and "stats paused" (TextBlock).
Not covered (left side, not RenderRight): the titles (Render) and "»" (Fit). Not compiled.

Risk, corrected (the CEO t_1c7be8 via the EM t_361c2f; replaces this section's first claim and the release-mode
reading in the EM t_9c78e7 analysis): a real mouse click is close to never lost to a redraw. Every strip button is made
with ClickMode='Press' (TopBarSurface.cs:204 in MakeButton; the same at the owner's c0000dcc, TopBarSurface.cs:203), so
Click fires on pointer-down, and a remake runs synchronously on the UI thread, so it cannot land between the press and
its Click. What a remake did cost: a UIA element found before it goes stale (the test flake above, 0x8000000B), and the
keyboard focus is lost when the focused button is thrown away. The keep fix stays, because a kept button cures both: its
UIA element stays valid and it keeps the focus.

| Reference | Declared at |
|---|---|
| new type `RightStep(bool Insert, string Key, int At)`; `TopBarRight` (`Timer`, `Notes`, `Stat`, `Order`, `Steps`, `Apply`) | Core Features/TopBar/TopBarRight.cs:19, :21, :23, :26, :31, :45, :65 |
| new type `KeptPool<T>` (`Made`, `Get`, `Peek`) | TopBarRight.cs:81, :89, :92, :101 |
| App: `Cell` gains `K`; new `_cellPool`, `_toolPool`, `_rightNow`, `_toolsNow`, `_words`, `_wordsSeq` | TopBarSurface.cs:280, :285, :286, :288, :289, :290 |
| App: new `Theme(Button, string)` (MakeButton's corner / ink / font size steps, moved), `MakeCell`, `StyleCell`, `MakeTool`, `StyleTools`, `ElementFor`, `Arrange`; changed `RenderRight` | TopBarSurface.cs:224, :319, :337, :363, :379, :407, :414; :292 |
| `TopBarCell` (record), `TopBarModel.StatCells` returns `IReadOnlyList<TopBarCell>` | Core TopBarModel.cs:29, :253 |
| `UIElementCollection.Insert(int, UIElement)`, `RemoveAt(int)` (IList<UIElement>) | WinUI |
| usings | none new (TopBarSurface.cs has System, System.Linq, Mantle.Core.Features.TopBar) |
| tests: Core `TopBarRightTests` (6); UI `TopBarKeepTests.cs` (partial TopBarSurfaceTests): `KeptIds`, `Rid`, `Rids`, `Same`, `HeldPress`, 1 test; FlaUI `AutomationElement.Properties.RuntimeId` | Core.Tests Features/TopBar/TopBarRightTests.cs; UiTests TopBar/TopBarKeepTests.cs; FlaUI.UIA3 4.0.0 |
| spec pins moved in TopBarIslandsSpecTests: `var run = Tabular("");`, `return new Cell { B = b, K = k, V = run, T = v };`, `v.Foreground = Ib(sid, ink);` | Core.Tests Look/TopBarIslandsSpecTests.cs:141-143, :181 |
| XAML resource keys | none new |

### 9. Top-bar ink follow-up (branch native/r19-topbar-ink; the CEO t_dbdf57 via the EM t_be24e4; look-sync topbar-ink 09fce99)

Full-strength ink on every bar text and icon (#EEF6F7 / #0F1E21, no ink-2), the warn pair (#E3C47E light side, #4C3300
dark side), the worst tenth of at least 8 x 3 samples per item (replacing each column's darkest / brightest), light ink
with the Brightness check off, and no re-decide for a theme change (Core InkPlan decides only on a new picture, Dim,
layout or check). Not compiled.

| Reference | Declared at |
|---|---|
| changed: `InkGround` now keeps every band row as 8-bit RGB; `FromBgra` (same signature), new `FromGrid`, `Flat(Rgb, int, int rows = Down)`, `Rows`; `Under` samples a grid | Core Features/TopBar/TopBarInk.cs:51, :64, :84, :99, :59, :107 |
| removed: `InkGround.FromColumns`, `TopBarInk.Worst`, `Pick`'s `fallback` parameter | (TopBarInk.cs, was :77, :115, :134) |
| new: `TopBarInk.Across`, `Down`, `MaxAcross`, `MaxDown` | TopBarInk.cs:136, :139 |
| new: `TopBarInk.LightInk`, `DarkInk`, `LightWarn`, `DarkWarn` (`Rgba`), `For(bool)`, `InkOf(InkSide, bool)` | TopBarInk.cs:142, :143, :146, :152 |
| new: `TopBarInk.Contrasts`, `Figure`, `TenthIndex`; changed `Pick(ground, inks, prev)` | TopBarInk.cs:165, :180, :189, :194 |
| kept: `InkSide`, `InkSet`, `InkPick`, `Over`, `Other`, `ThemeSide` (no picture only), `InkBelowLog` | TopBarInk.cs:32, :35, :38, :212, :286 |
| new: `InkItem(Id, X0, X1, Warn)`, `InkRound(Decided, Changed, Light, Dark, Below)`, `InkPlan` (`SideOf`, `Sides`, `Forget`, `Decide`, `Layout`) | TopBarInk.cs:217, :220, :228, :237, :240, :244, :252, :273 |
| new using `System.Text` (StringBuilder) in TopBarInk.cs | BCL |
| `GlassAdapt.Lum`, `GlassAdapt.Contrast`; `Rgba`; `Rgb`, `Rgb.Times` | Core Look/LookGuard.cs:45, :46, :12; Look/Levitate/Legibility.cs:9, :11 |
| App: new `_plan`, `_inkBrush`, `InkBrush`, `BrightnessCheck`; changed `SideOf`, `Ib`, `IsWarn`, `Inks`, `Say`; removed `_side`, `InksFor`, `Rgba8`, `SideOfWas` | TopBarSurface.Ink.cs:33, :36, :57, :84; :39, :44, :78, :87, :118 |
| App usings: + `Mantle.Core.Look.Levitate` (LevitateDim), − `Mantle.Core.Look` | Core Look/Levitate/LevitateDim.cs:21 |
| `LevitateDim.Read(JsonNode?, string?)` returns `(double Dim, bool Auto)`; `DesktopGlass.Look`, `GlassLook.Values` | LevitateDim.cs:29; DesktopGlass.cs:74, :31 |
| `GlassLayer.Laid` (Ground, Alpha, MonLeft), `Relaid` | Shell/Glass/GlassLayer.cs:46, :51 |
| `TopBarModel.NotesButton(JsonObject?).Bad`, `_notesView` | Core TopBarModel.cs:281; TopBarSurface.Notes.cs:19 |
| Notes.cs: `wasBad` and the `Inks("the notes button's warn ink changed")` call | TopBarSurface.Notes.cs:26, :30 |
| DesktopGlass.cs: the `TopRow` doc only (the `FromBgra` call is unchanged) | DesktopGlass.cs:49-53 |
| tests: TopBarInkTests rewritten (15 facts/theories); TopBarIslandsSpecTests pins moved, new `Every_bar_text_and_icon_is_full_strength_ink_and_a_warn_role_the_warn_pair` | Core.Tests Features/TopBar/TopBarInkTests.cs; Look/TopBarIslandsSpecTests.cs:194 |
| XAML resource keys | none new; items no longer read `LvBarInk` / `LvBarInk2` / `LvBarWarn` (hover / pressed still `LvBarFillHover` / `LvBarFillOn` via `LvFor`) |

### 11. The timer's press threw: KeyOf(-1) (EM t_255e02, part 1)

The timer press failed in runs 20261130-013304-4447c2 (:174) and 20261130-050513-976345 (TopBarSurfaceTests.cs:197,
TopBarKeepTests.cs:57) with UIA 0x8000000B (E_BOUNDS). The cause was not a gone element. The timer's own Click
threw: OnTimerPress (TopBarSurface.Timer.cs:42) opens `TopBarMenu.ForTool`, whose Ti is -1 (Core TopBarMenu.cs:87);
RenderMenus -> MakeDropdown names level 0 with `KeyOf(o.Ti)`; KeyOf(-1) passed `ti < _titles.Count` and read
`_titles[-1]` (a List: ArgumentOutOfRangeException), which WinRT gives back to the UIA caller as E_BOUNDS. So the
"tool pressed: timer" line (logged after RenderMenus) never came. A real click runs the same Click handler
(ClickMode Press changes only when it fires), so on this build it reaches App.UnhandledException
(App.xaml.cs:66-80): "UNHANDLED:", then Quit(crash). Inferred from code; not run live. The owner's live c0000dcc predates
the timer menu (362bd48b) and uses the old OnTool("timer").
Fix: KeyOf returns "?" for ti < 0; a tool's dropdown is named by its tool ("timer"). The two comments that blamed a
thrown-away button are corrected (no logic change in Press / IsGone). Not compiled locally.

| Reference | Declared at |
|---|---|
| changed: `KeyOf(int)` guards ti < 0 | App Surfaces/TopBar/TopBarSurface.Menus.cs:95 |
| changed: `MakeDropdown` level-0 name `o.Tool is { } tool ? tool : ...` | TopBarSurface.Menus.cs:337 |
| `TopBarMenu.Ti` (int), `IsMore` (bool), `Tool` (string?), `ForTool` sets Ti = -1 | Core Features/TopBar/TopBarMenu.cs:50, :51, :53, :87 |
| `_titles` is `IReadOnlyList<TopBarTitle>` (a List from TopBarModel.Titles) | TopBarSurface.Menus.cs (field), Core TopBarModel.cs:180 |
| comments only: TopBarSurface.cs:283-285 (KeptPool doc), UiTests TopBar/TopBarSurfaceTests.cs:132-137 (ElementGone doc) | |
| usings | none new (`AutomationProperties` from Microsoft.UI.Xaml.Automation, already used) |
| XAML resource keys | none |

### 12. TopRowHintsTests: a 10 s Until (EM t_255e02, part 1)

`A_disconnect_while_waiting_forgets_the_window` failed at :370 in run 20261130-050513-976345 after exactly the
Until's 3 s (trx duration 00:00:03.0106). The only asynchronous step before that line is the window check's
continuation on the thread pool (Core TopRowHints.cs:262 `ContinueWith(..., TaskScheduler.Default)`); its twin
`A_message_before_the_helper_is_ready...` takes 30 ms. The trx shows the WHOLE test process stalled across the failing
window: 44 tests ended at 05:10:25, 1 at 05:10:26, 0 at 05:10:27, 22 at 05:10:28 (the failing test ran 05:10:25.98 to
05:10:29.01). No other test of the class overlapped it (xUnit runs a class's tests one at a time). So: a runner
stall, not a race in TopRowHints (once true, the condition cannot turn false: fake timers never fire, the log line is
said once under _gate). Fix: the class's Until waits up to 10 s (every call site is an Assert.True on a condition
that comes true; a pass returns as soon as it does).

| Reference | Declared at |
|---|---|
| changed: `Until(Func<bool>, int ms = 10000)` (was 3000) | Core.Tests Features/TopBar/TopRowHintsTests.cs:42 |
| `RunCheck` continuation on `TaskScheduler.Default` | Core Features/TopBar/TopRowHints.cs:262 |
| usings / XAML keys | none |

### 13. The left side keeps its buttons (the CEO t_20b024 via the EM t_c5c050; branch native/r19-topbar-left)

Render cleared the left panel and made every title again, and Fit made a new "»" on every run. With the ink (item 9),
every side change re-renders the whole strip (TopBarSurface.Ink.cs:115, and :96 when the picture goes), so the titles
were remade more often than on the owner's c0000dcc. Now each title is made once per title key (Core KeptPool, keyed by
its automation id), its Click, drag and hover-slide wired once (MakeTitle), and restyled in place (StyleTitle: visible,
no width cap, face, weight, ink, name, tooltip, fill); "»" is made once (MakeMore) and restyled by Fit (StyleMore). The
left panel changes only through Core TopBarLeft.Steps: when the titles and "»"'s place are the same, nothing; else
"»" comes out, only the titles that come or go are removed or inserted (TopBarRight.Steps), and "»" goes in at its
place, so no title is ever moved (TopBarRight.Steps alone would move titles when "»" moves right). Render keeps "»"
where it is only when Fit places it right after (no menu open, at least two titles); otherwise it comes out, as Clear()
did. Fit never adds or removes a title (it reads the laid ones). Fit's early returns are as before: frozen while a menu
is open; with no room "»" comes out and every title stays shown.

A press finds its index from its key when the click fires (TopBarLeft.Pick), never from the index captured when the
button was made. Keys are positional ("m2" is the app's third menu), so a kept title can be relabelled: a click on a
title whose label is no longer the one it was drawn with (RefreshTitles with a menu open, or an app switch before a
restyle) is dropped with one line ("title press dropped: <key> (...); no menu opened", the key only, no label). The
buttons use ClickMode Press (MakeButton), so the click fires inside the pointer-down and no instance handler runs before
it: "the label at pointer-down" is the label the button wears when its click fires, recorded by StyleTitle
(_titleShown). A hover-slide over such a title does not slide (said in --test only).

Follow-up, not in this commit (the EM's call): with no room (Fit's avail <= 0 return) "»" comes out but _fitShown
keeps its last value, which BarCount and KeyOf (Menus.cs:76, :92) read. Not compiled, not run.

Risk, corrected (the CEO t_1c7be8 via the EM t_361c2f): as in section 10, a real click on a title or on "»" is close to
never lost to a Render, because the buttons are ClickMode='Press' (TopBarSurface.cs:204) and Click fires on
pointer-down, before any remake can run. What remains is the UIA stale-element flake and keyboard focus lost when a
focused title is remade; this fix stays because it cures both. Not in the switch rebuild: the CEO put the ONE rebuild on
d47df403 (ink + the right side's keep), and this goes in the next round.

Open item before this fix's round: the possible false red on "»" in TopBarKeepTests. "»" is the same instance but is
taken out and put back (not left in place) when a Fit moves it: after a dark-theme Render (dark's larger type can change
how many titles fit) or a resize and its put-back, and whenever a theme Render runs with a menu open. Whether WinUI keeps
its UIA RuntimeId through that is not verified; sort that out (or compare "»" only where it was not moved) before the
round runs.

| Reference | Declared at |
|---|---|
| new type `TitlePick(int Index, string? Dropped)` (`Ok`); `TopBarLeft` (`More`, `Title`, `IsTitle`, `KeyOf`, `Order`, `MoreAt`, `TitleKeys`, `Steps`, `Pick`) | Core Features/TopBar/TopBarLeft.cs:20, :22, :25, :28, :32, :35, :38, :41, :50, :57, :63, :81 |
| reused: `RightStep`, `TopBarRight.Steps`, `TopBarRight.Apply` (tests), `KeptPool<T>` (`Get`, `Made`) | Core TopBarRight.cs:19, :45, :65, :81 |
| `TopBarTitle` (`Key`, `Label`, `Glyph`, `Bold`, `Enabled`) | Core TopBarModel.cs:25 |
| App: new `_titlePool`, `_moreBtn`, `_leftNow`, `_titleShown` | TopBarSurface.cs:256, :257, :259, :260 |
| App: changed `Render`; new `MakeTitle`, `StyleTitle`, `MakeMore`, `StyleMore` | TopBarSurface.cs:262; :279, :292, :313, :324 |
| App: `ElementFor` (titles and "»"), `Arrange(Panel, string side, List<string>, IReadOnlyList<string>, bool left = false)` (the log names the panel) | TopBarSurface.cs:461, :471 |
| App: changed `Fit` (no MakeButton, no Remove / Insert: Arrange); new `OnTitleKey`, `SlideKey` | TopBarSurface.cs:516; :553, :561 |
| App, unchanged callers: `OnTitlePress(int)`, `Slide(int)`, `IsOpen`, `PaintTitles`, `TitleX`, `KeyOf(int)`, `ArmDrag`, `Theme(Button, string)`, `Step`, `Ib` | Menus.cs:86, TopBarSurface.cs:548, :239, Menus.cs:176, :78, :92, Motion.cs:67, TopBarSurface.cs:224, :231, Ink.cs:44 |
| WinUI: `UIElementCollection.Insert` / `RemoveAt`, `ToolTipService.SetToolTip(obj, null)`, `UIElement.Visibility`, `FrameworkElement.MaxWidth` | WinUI |
| usings | none new (TopBarSurface.cs has System, System.Collections.Generic, System.Linq, Mantle.Core.Features.TopBar; TopBarLeft.cs: System, System.Collections.Generic, System.Linq) |
| tests: Core `TopBarLeftTests` (7); `TopBarRightTests` pins moved to the new `Arrange` head and `Arrange(_right, "right side", ...)`; UI `TopBarKeepTests`: `KeptTitles`, `LeftRids`, `SameLeft`, `WriteLook`, 1 test (reuses `Rid`, `HeldPress`, `Press`, `Count`, `MoveWin`, `Second`) | Core.Tests Features/TopBar/TopBarLeftTests.cs, TopBarRightTests.cs:145, :158-160; UiTests TopBar/TopBarKeepTests.cs:87-196 |
| XAML resource keys | none new |

### 14. The "»" false-red question settled (EM round 2 A, on 982a2db0)

Verdict: the TEST read "»" wrong; no product fault. "»" is one Button for the whole run (`_moreBtn ??= MakeMore()`,
TopBarSurface.cs:465 and :533), and its Click and hover-slide read `_fitShown` when they fire (:313-321), so where it
stands never matters. But Fit MOVES it the only way the design allows: Core TopBarLeft.Steps takes "»" out
(`steps.Add(new RightStep(false, More, na))`) and puts it back in (`new RightStep(true, More, wa)`), TopBarLeft.cs:70-73,
on every change of its place, as the keep test's narrowing (SizeChanged -> Fit) forces. SameLeft compared "»" by UIA
runtime id across that. A runtime id is opaque and UIA promises only comparison and that ids may be reused; WinUI keeping
it across a remove and re-insert of the same element is unproven (I found no source either way), so that check could
fail with the product right. Not run, so there is no log: the evidence is the code above.
Change: "»" is no longer compared by runtime id; MakeMore logs `topbar: » made (once per run: ...)` and SameLeft asserts
that line came at most once (a second "»" would log it again). Titles are still compared by runtime id (Steps never
takes out a title that stays).

| Reference | Declared at |
|---|---|
| new: the `» made` log line in `MakeMore` | App Surfaces/TopBar/TopBarSurface.cs:316 |
| changed: `SameLeft` skips "»" and asserts `Count(app.Log, "topbar: » made") <= 1` | UiTests TopBar/TopBarKeepTests.cs:102-112 |
| `Count(string, string)` | UiTests TopBar/TopBarPingTestTests.cs:136 (partial TopBarSurfaceTests) |
| `TopBarLeft.Steps` (the remove and insert of "»") | Core Features/TopBar/TopBarLeft.cs:63-75 |
| usings / XAML keys | none new |

### 15. look-sync v2.4 continuous separation (branch native/look-sync-v24; the CEO t_04d046 via the EM t_88de4a; look-sync 105c045)

Legibility.Separation is look-sync 105c045's separation() one to one: ON = (a) else (b) alone (it keeps (b)'s last
allowed step; no jump to the film fallback), OFF = (a), (c), (d) with the layer scaled by g = min(1, gain / .20) on the
.02 grid, and w = max(past the split over its band, a0 / .12) blends ON into OFF (film on the .04 grid, layer on the .02
grid). separation-v24.json is look-sync's fixture byte for byte (sha256 f6437a23..., git blob c27488b7). The 7 v2.3
vectors v2.4 changes are skipped by the v2.3 test (as look-sync's own is) and pinned to their v2.4 answers. LevitateLift's
vector replay moves to the v24 file. Part B (57a0c324 against the merged per-item ink text): no code change. Not compiled.

| Reference | Declared at |
|---|---|
| new: `Separate.BandDark`, `BandLight`, `BandCheck`, `BandGain` | Core Look/Levitate/Legibility.cs (class Separate, after ShadeB) |
| changed: `Legibility.Separation` (`check`, `RowOn`, `RowOff`, `past`, `w`, the blend) | Legibility.cs:223, :265, :267, :269, :292, :294 |
| new: `Legibility.JsRound(double)`, `Legibility.Grid(double, double, double)` (private) | Legibility.cs:307, :310 |
| kept: `SepTry`, `Make`, `Layer`, `GuardOk`, `R2`, `Ratio`, `Over`, `Alpha` | Legibility.cs:313 and above |
| new tests: `SeparationV24Tests` (8 facts / theories), `Changed` (internal) | Core.Tests Look/SeparationV24Tests.cs:26, :43-203 |
| changed tests: SeparationV23Tests (69 of 76; 3 worked / fallback rows), LevitateLiftTests (`The_shared_v24_vectors_come_through_exactly`, 118 / 53) | SeparationV23Tests.cs:39, :77-78, :114; LevitateLiftTests.cs:81 |
| new fixture: `separation-v24.json` (read by CallerFilePath, like v23's) | Core.Tests Look/separation-v24.json |
| usings | none new in Legibility.cs |
| XAML resource keys | none |

### 11b. pin renamed (the EM t_44de43)

Comments and this doc only: look-sync main had moved to a commit whose tree is identical to the earlier pin of section 11 (the EM checked `git rev-parse <sha>^{tree}`; that commit was only rebuilt for author identity). No code, test logic or fixture change.

| Reference | Declared at |
|---|---|
| types / members | none changed |
| usings | none |
| XAML resource keys | none |

### 11c. pin renamed to look-sync 105c045 (the EM t_eef1f9)

Comments and this doc only: look-sync main moved on to 105c045. Per the EM, look-sync.js and the separation fixtures are byte-identical there (only contract text and one test differ), and the Quartz and Helm re-vendors pin 105c045 too. No code, test logic or fixture change.

| Reference | Declared at |
|---|---|
| types / members | none changed |
| usings | none |
| XAML resource keys | none |

### 16. The Top bar row in quick settings (EM round 2 C)

The FUNCTION of Electron master 6f5735bb ui/bar/topbarhide.js: a row "Top bar" in quick settings (bar.js:2854, after
the Game mode row) that says the top bar's state in one line and hides or shows it by hand, because a top bar hidden
by its menu or Win+Alt+T is gone from the screen and this row is where "hidden" is said and undone. `view` (:25-72):
shown "Shown · Win+Alt+T hides it" (button Hide top bar); hidden "Hidden · point at the top to peek" (button Show
top bar, the why line naming the way back), or "Hidden · Win+Alt+T to show" with a warning when the peek watch cannot
work; aside "Aside · <app> full screen" / "a game" / "locked" with the signal as its why; switched off in the tray;
resting for a game (not a warning); no answer "Unavailable" (warning). The button (:100-115) calls topbar.hidden
{on, via: "quick settings"}, says "Hiding…" / "Showing…" while it runs, and a refusal gets its own warning line.
Native: Core TopBarQsRow (the view, one to one, plus PressWants / Failed), App TopBarRow drawn in native's own
quick-settings look (the Game mode row's tile button and type; the Show button in the accent fill like .tbbtn.on),
in the More settings view between game mode and hot corners (quick.js sysHTML's four rows; the go-row's sub line now
names all four). native's topbar.state / topbar.hidden already have Electron's shape (TopBarFeature.cs:125-126,
:196-202). The MANTLE_TEST_QS_NO_GAMEMODE pair mode leaves it out with the other rows. The UI test reads the row and
does not press it (a press would hide the test's top bar). Not compiled.

| Reference | Declared at |
|---|---|
| new: `TopBarQsView(Dead, Hidden, Sub, Label, Title, Why, Warn)`, `TopBarQsRow.Name/Hide/Show`, `Of(JsonObject?)`, `PressWants`, `Failed` | Core Features/TopBar/TopBarQsRow.cs:9, :20, :27, :63, :66 |
| new: `TopBarRow` (`Root`, `Attach(SurfaceLink)`, `Opened(bool)`, `Theme(bool)`, `Press`, `Paint`, `MakeButton`, `Dispose`) | App Surfaces/Bar/QuickSettings/TopBarRow.cs:25, :66, :73, :83, :85, :101, :133 |
| `SurfaceLink.On<T>(string, Action<T>, Action<string>?)`, `CallAsync(string, JsonObject?)` -> `CommandResult` (`Ok`, `Result`, `Error`) | Core Lifecycle/SurfaceWires.cs:164, :134 |
| QsPanel: `_tb` field, made and placed, Attach, Opened (x2), Theme | QsPanel.cs:67, :154-155, :234, :245, :274, :260 |
| QsPanel.MoreSettings: `MoreSub` "Power mode, game mode, top bar, hot corners", the row moved one level down | QsPanel.MoreSettings.cs:20, :32 |
| topbar.state / topbar.hidden commands, `ViewObj` | Core Features/TopBar/TopBarFeature.cs:125, :126, :196 |
| tests: Core TopBarQsRowTests (5 facts); UI `More_settings_view_has_a_top_bar_row` runs (no skip), the sparse test's sub line and main-view absence list | Core.Tests Features/TopBar/TopBarQsRowTests.cs; UiTests QuickSettings/QuickSettingsTests.cs |
| usings: TopBarRow: System, System.Linq, System.Text.Json, System.Text.Json.Nodes, System.Threading.Tasks, Mantle.Core.Features.TopBar, Mantle.Core.Lifecycle, Microsoft.UI.Xaml(.Automation/.Controls/.Markup/.Media); TopBarQsRow: System.Text.Json.Nodes, System.Text.RegularExpressions | BCL / Core / WinUI |
| XAML / theme keys used (all existing, as GameModeRow): LgInk, LgInk2, LgInk3, LgWarn, LgSunk, LgCard, LgTile, LgAcc, LgAccOn, LgHover, LgPress | |

### 17. A disabled bar title, native v2's treatment (TOP-021; the PD's spec t_907855 via EM round 2 E)

Before: TopBarSurface.cs (d47df403 :267) `if (!t.Enabled) b.Foreground = Ib(id, "LgInk3");` and a press still opened
the menu. Now (Core TopBarTitleOff, App wiring): at rest the same per-item ink, weight and face as any title (the LgInk3
foreground is gone), so a title's contrast never depends on its state; IsEnabled stays true (hover, focus, tooltip;
the arrow-key order is unchanged); no hover fill (MakeButton's hover asks HoverFill) and no press fill (it never opens);
its tooltip (a ToolTip object, the bar's normal delay) is "<Title> isn't available right now", the glyph keeps
"Mantle"; a press (click, Enter, Space: all reach Click) opens nothing, logs `title pressed: <key> (disabled; nothing
opened)`, shows the tooltip at once and hides it on pointer leave or after 4 s (a --test line says which); with a
title's menu open, sliding onto it closes that menu (CloseAll, refocus) and an enabled title opens as before; ItemStatus
"unavailable", Name the title. Also: the menu keys stepping onto a disabled title close the open menu like the slide (my
reading; the spec names only the pointer), and OpenMenu never opens a disabled title (a backstop). Menu and pop-up items
keep their dim (TopBarSurface.Menus.cs, IsEnabled = false). shell.md TOP-021 has the note. A made-up app variant
`app=npp-off` (Search, m2, disabled) for the UI test; the plain npp fixture is unchanged. Not compiled.

| Reference | Declared at |
|---|---|
| new: `TitleSlide`, `TopBarTitleOff` (`ItemStatus`, `PressTipMs`, `Tip`, `TipFor`, `StatusFor`, `HoverFill`, `PressOpens`, `PressLine`, `Slide`) | Core Features/TopBar/TopBarTitleOff.cs:4, :15-44 |
| new: fixture `npp-off` | Core Features/TopBar/TopBarFixtures.cs:64-67 |
| App: hover fill via `HoverFill(!TitleOff(b), IsOpen(b))` | App Surfaces/TopBar/TopBarSurface.cs:217 |
| App: `MakeTitle` PointerExited -> `HideOffTip` | TopBarSurface.cs:287 |
| App: `_titleOff`, `_offTips`, `_offTipT`, `_offTipKey`, `TitleOff`, `OffPress`, `OffTipTick`, `HideOffTip` | TopBarSurface.cs:294-325 |
| App: `StyleTitle` tooltip / ItemStatus / no LgInk3 | TopBarSurface.cs:337-349 |
| App: `Slide` by `TopBarTitleOff.Slide`, `TitleEnabled(int)` | TopBarSurface.cs:592, :602 |
| App: `OnTitlePress` disabled branch; keys `OpenTitle` step; `OpenMenu` backstop | TopBarSurface.Menus.cs:88, :204, :103 |
| WinUI: `ToolTip` (`Content`, `IsOpen`), `ToolTipService.SetToolTip`, `AutomationProperties.SetItemStatus`, `DispatcherQueueTimer` (`Interval`, `IsRepeating`, `Tick`, `Start`, `Stop`) via `_ctx.Dispatcher.CreateTimer()` | Microsoft.UI.Xaml.Controls / .Automation, Microsoft.UI.Dispatching (usings already in the file) |
| tests: Core TopBarTitleOffTests (5 facts); UI TopBarTitleOffTests (1, partial TopBarSurfaceTests: `Launch`, `Up`, `Find`, `Press`, `Tail`; `Win32.Grab`, `FrameProbe.SetCursorPos/CursorAway`) | Core.Tests Features/TopBar/TopBarTitleOffTests.cs; UiTests TopBar/TopBarTitleOffTests.cs |
| XAML keys | none new (LgHover / LgInk as before; LgInk3 no longer used by titles) |
