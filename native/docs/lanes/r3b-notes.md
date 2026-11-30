# Lane r3b-notes: the quick notes pad (NOTE-001), the Core half

Branch `native/r3b-notes`, off `native/r19-switch` 2fd76ee5. Round 3b of the round-3 plan (EM t_d688cc, CEO t_7bc234):
FUNCTION is ported from Electron master 6f5735bb `lib/features/notes.js`, never its look. No screen is drawn.

## Already Core-done before this round (lane r10-notes fa0ba942, r11-notes-gate)

`NotesFeature` (`[Feature("notes")]`, in the catalog):
- the commands `notes.toggle` / `open` / `close` / `new` / `state`, Win+Alt+N, and the blur grace
- the pad model `NotesPad` on the existing store `NotesStore` / `NotesFormat`
- autosave (400 ms, 3 s burst, 5 s retry), the rest carry, the rescue copy, and saving through the ONE write gate

It stays unhealthy with `NotesFeature.NoSurface` until the app hands `Host.Surface = true`. Then:
- `Open` stops refusing, so the top bar's notes button is un-refused by the same flag; nothing else needs flipping.
- The strip note (`NotesRefusalNote`, TOP-174) only shows on a refusal, so it goes quiet by itself.

## What this round adds (Core, no screen)

- `NotesPadPlace.cs` (pure, NOTE-017): the pad window's place on the primary display (notes.js place(): right edge at the icon's x, else 8 in from the right; 4 inside the edges; top = display top + 28 + 2; window = pad 380x340 + 16 a side + 24 below). It rounds a half up, as JS Math.round does, including below zero. Park = -32000.
- `NotesFeature`:
  - NOTE-019, idle drop: a close arms a 10 min wait (`IdleMs`); at the end the window is dropped through `Host.DropPad`, unless the notes are still unsaved: then it is kept, logged, and the wait starts again. An open cancels the wait.
  - NOTE-021, `SurfaceBroke(why)`: health false "<why>; it is made again on the next open", the pad closed; the next open is healthy again. `better:` native keeps the text in Core, so a broken window loses nothing (Electron: "notes typed since the last save may be lost").
  - NOTE-022, `SurfaceHung(bool)`: health false "the notes pad stopped responding", said once, back to healthy when it answers.
  - `notes.state` `windowUp` is now true from an open until a drop or a break (it was always false).
- Tests: 4 facts added to `NotesFeatureTests.cs` (same class: the feature's module scope is static, so they must not run in parallel with it) and 5 facts in the new `NotesPadPlaceTests.cs`. Written, not run.

## Waiting on the Product Designer's spec (the screen)

The pad window itself and everything drawn:
- NOTE-005/006 Esc
- NOTE-008 Alt+F4
- NOTE-015/016 the window kind and its z-order, raised on every open
- NOTE-018 the focus hand-over
- NOTE-023 the entrance
- the tabs' keys and looks (NOTE-027..)
- `Blurred(closes)` / `Edit` / `Activated` / `DeleteNote` wiring

NOTE-009 (the refocus target read from the foreground window when the top bar sends none) needs the sidecar's `foreground` read on the surface side.

## Resolve table, commit 1

Usings: `System` (BCL); test files add `Mantle.Core.Data` (SafeFile, WriteGate), `Mantle.Core.Features.Notes`, `Xunit` (already in NotesFeatureTests.cs). XAML keys: none.

| Used | Where it is defined |
|---|---|
| NotesFeature.Host (+ DropPad), Healthy, IdleMs, HungWords, BrokeTail | src/Mantle.Core/Features/Notes/NotesFeature.cs:45, :38, :51, :53, :56 |
| NotesFeature.ArmIdle / IdleDrop / SurfaceBroke / SurfaceHung | NotesFeature.cs:241 / :248 / :263 / :279 |
| NotesFeature.Flush / Scrub / Pad / IsOpen / windowUp | NotesFeature.cs:338 / :425 / :104 / :105 / :410 |
| HostClock.Later | src/Mantle.Core/Features/HostClock.cs:42 |
| IFeatureContext.Health / Log | src/Mantle.Core/Features/IFeature.cs:138 / :120 |
| NotesPad.Dirty / Notes / Active / Edit, PadNote.Id / Text | src/Mantle.Core/Features/Notes/NotesPad.cs:34 / :27 / :43 / :60, :11 / :12 |
| WriteGate.Never / Scratch, SafeFile(WriteGate) (tests) | src/Mantle.Core/Data/WriteGate.cs:95 / :92, src/Mantle.Core/Data/SafeFile.cs:19 |
| Rig.Logged / Lines, TestHub.Piece, ManualTime.AdvanceMs (tests) | tests/Mantle.Core.Tests/Features/HostTestKit.cs:288 / :261, :201, :61 |
| FeaturePiece.Ok / Reason (tests) | src/Mantle.Core/State/ShellState.cs:100 |
| PadRect, NotesPadPlace (new) | src/Mantle.Core/Features/Notes/NotesPadPlace.cs |

`PadRect` is new in `Mantle.Core.Features.Notes`: no other type of that name in native/ (searched). Not `DipRect`: Corners (CornerRules.cs:22) and Clipboard (ClipModel.cs:37) each declare one, and a file with both usings would be ambiguous.

## Commit 2: the App half (the pad), from the Product Designer's spec

Spec: apps-r3/native/NOTES-PAD.md (proto/designs b1854f3). FUNCTION is from Electron master 6f5735bb `lib/features/notes.js` and `ui/notes/notes.js`, never their look.

### What it adds

- **Core** `NotesPadPlace` now uses the spec's numbers ("spec over Electron 380x340"):
  - The island is 400 x 360.
  - Its top is the top bar's bottom + 12.
  - Its right edge is on the notes button's right edge, kept 12 from the display's edges.
  - With no top bar, it sits 12 from the work area's top right.
  - Only the island is placed in Core; the shadow's room round it is the surface's.
  - The old window sizes (WinW/WinH, Side/Bottom, BarH/Gap) are gone. The 5 facts are rewritten for the new numbers.
- **Core** `NotesPadLook` (pure):
  - every label the spec lists;
  - the foot in its order: no copy yet "Opening notes…", "Couldn't open your notes: <reason>" with Try again, "Not deleted: <reason>", "Not saved: <reason>", "Note deleted" with Undo, "Saving…", "3 notes · Saved 9:14 PM", then the count alone;
  - the slow-save rule;
  - the tab's words and tooltip;
  - the find count;
  - the drop-in and rise-out tracks, and the 120 ms reduced fade.
- **Core** `NotesPadView`: a COPY of the pad, taken on the host thread. It carries `Generation`, which moves only when the file is read again.
- **Core** `NotesFeature` gains:
  - `SaveDueAt` and `NowMs`: the autosave's due time and the feature's clock.
  - `View()`: makes the copy.
  - `TryLoadAgain()`: the foot's Try again. It reads the file again and writes nothing.
- **Core** `NotesPad.Generation` counts the loads.
- **App** `Surfaces/QuickNotes/NotesSurface(.Pad).cs`, `[Surface("notes", AtStart = true)]`:
  - It is a listener until the first open. Then it is parked, and dropped by the feature's 10 min idle drop (`Drop`, its Host.DropPad).
  - Threading: the pad lives on the host thread. Every edit, tab change, delete, undo and Try again is posted there through `HostPost` (the host loop's Post), and a new copy comes back on the UI thread. The shown text is replaced only when the file was read again or another note opened, never under the caret.
  - Opens on notes.open; closes when notes.state says it is closed.
  - Esc closes find first, then the pad (`notes.close {refocus:true}`). A click elsewhere means window deactivated or a press in the shadow's room; it goes through `Blurred(closes:true)`, so there is no refocus.
  - Refocus: if the pad still has the keyboard when it closes, the keyboard goes to the top bar's focused app (the feature's RefocusTarget), else to the window that was in front at open (NOTE-009).
  - Layout per spec:
    - top row 40: tabs as a TabList "Notes", each tab a UIA TabItem with ItemStatus "selected" on the open one; the LvBarFillOn pill slides by `LevitateMotion.Slide`, 320 ms on ease-lift;
    - Find and New note, 28 round, press .94;
    - find row 40: it pushes the text down; it holds the 32 field, the "k of N" count in tabular figures, and Previous, Next and Close; with no match they sit at .45;
    - text: no fill, padding 8 16 12, 13, LvFontText, spell check on, the selection the accent at .35 (also when not focused, so find's stepped match shows);
    - foot 32 with a LvBarHair line above it: the status in LvBarInk2 or LvBarWarn with the file's path as its tooltip on warn lines, and Delete (hover LvBarDown), or Undo, or Try again.
  - The status is a polite live region; LiveRegionChanged is raised only when the line turns to "Not saved" or back.
  - Motion: drops in from translateY -8 about the top centre, and rises 8 on close. Reduced motion: a 120 ms fade.
- **App** `TopBarSurface.NotesAnchor`: the live bar's notes button's right edge and the bar's bottom, in screen DIP, or null while the bar is hidden. It is cleared on Destroy.
- **App** `App.xaml.cs`: the notes feature gets `Surface: true` and `DropPad: NotesSurface.Drop`, plus `NotesSurface.HostPost = loop.Post`. The top bar's notes button stops being refused by the same flag, and the strip note (TOP-174) goes quiet by itself. The UI tests already allow a press that is not refused (TopBarSurfaceTests.cs:217, TopBarKeepTests.cs:64).

### Decisions on spec gaps

- **Place:** the spec's numbers win (EM t_5b6487). The pad goes on the primary display, the top bar's own. The anchor is the top bar's DIP (its window rect over its own scale); the pad converts with its own scale, so the two agree only when both are on the primary at one scale. A first-run check.
- **"Saving…":** shown when the pad is unsaved 700 ms past the autosave's due time (EM t_5b6487). The surface extends the copy's clock by its own tick count, and draws the foot again at due + 700 + 20 ms.
- **"Not deleted: <reason>":** Electron's foot has it (notes.js :122). The spec has no line for a refused delete. It is kept, in LvBarWarn, until the next keystroke or the next delete.
- **"N notes" with no time:** nothing has been saved this session yet (Electron renderFoot's last line).
- **No reason:** "Not saved", "Couldn't open your notes" and "Not deleted" end at the phrase with no colon. This is the same rule as Settings after the PD's check.
- **Find:** typing a query steps to the first match at once, so the count reads "1 of N" (spec "2 of 5"). Enter steps on, Shift+Enter back. A match in another note opens that note, then selects the match.
- **Tab words:** the tab is the first line at 18 characters including the ellipsis (Core NotesFormat.TabChars, Electron's TAB_CHARS). The tooltip is the whole first line, up to 120 characters, or the words themselves when the line is not cut. An empty note has no tooltip.
- **Tab hover:** the spec gives none. Tabs use LvBarFillHover and press .985.

### Not built (named so nobody assumes it)

- The 24 DIP edge fades on the tabs row and the text. WinUI has no element opacity mask; this is the same documented gap as Settings.
- The text's line height 20. TextBox has no LineHeight, so it is the font's own.
- Caret colour. TextBox has no caret brush, so the caret is the theme's text colour. The selection is the accent at .35.
- `LvDisabled` and `LvBodySize` are not in Theme/Levitate.xaml. They are written as .45 opacity and 13.
- Electron's notice line ("notes.md was changed outside Mantle…", "Notes an earlier run could not save were kept in…"). The spec has no place for it. The feature still keeps both in notes.state (`outside`, `rescued`). Spec gap for the PD.
- NOTE-022 hung window: a surface cannot report its own UI thread hang, so `SurfaceHung` stays unwired.
- The tabs have the TabItem control type but not the SelectionItem pattern.
- The shadow's room (44/12/44/88 DIP round the island) takes clicks: a press there closes the pad, and does not reach the window under it (the same as Settings).
- No UI test for the pad yet.

### Check at the first run

- The pill: `Slide` scales a 40-wide pill, so its round ends stretch with the scale. This is the bar's Slide as built, kept.
- The focus ring radius on the 28 round buttons and the tabs.
- The tabs row scrolling the open tab into view.
- The pad's place against the top bar's notes button at 100 % and 150 %.

Tests (written, not compiled or run):
- NotesPadPlaceTests: 5 facts, rewritten for the spec's numbers.
- NotesPadLookTests: 6 facts, new.
- NotesFeatureTests: 2 new facts.

### Resolve table, commit 2

Usings, Core: `System`, `System.Collections.Generic`, `System.Globalization` (BCL); `Mantle.Core.Look.Levitate` (Track, LevitateTokens) in NotesPadLook.cs.

Usings, App: `Mantle.App.Native` (Win32, TransparentBackdrop); `Mantle.App.Shell.Levitate` (IslandsInk, LevitatePanel, LevitateMotion, LevitateShadow); `Mantle.App.Shell.Windowing` (WindowKinds); `Mantle.App.Surfaces.Launcher` (LauncherGrid, LauncherStack); `Mantle.App.Surfaces.Osd` (CssShadow); `Mantle.Core.Features.Notes`; `Mantle.Core.Look` (ThemePayload); `Microsoft.UI.Dispatching`, `Microsoft.UI.Windowing`, `Microsoft.UI.Text` (FontWeights), `Microsoft.UI.Xaml` (+ `.Automation`, `.Automation.Peers`, `.Controls`, `.Input`, `.Media`), `Microsoft.UI.Xaml.Documents.Typography` with `Microsoft.UI.Xaml.FontNumeralAlignment` (as DeskPanes.cs:50), `Windows.System` (VirtualKey).

XAML keys: LvBarInk, LvBarInk2, LvBarWarn, LvBarDown, LvBarFillHover, LvBarFillOn, LvBarFillPressed, LvBarHair (Theme/Levitate.xaml:48-59 dark, :68-79 light), LvFontText (:172). These are written as constants: LvPopoverR = 14 (:110, Radius), LvPillHeight = 28 (:139, TabDip), LvFocusRing* = 2/2/2 (:166-168, thickness 2 and margin -2).

| Used | Where it is defined |
|---|---|
| NotesFeature.Current, StateEvent / OpenEvent / NewEvent | src/Mantle.Core/Features/Notes/NotesFeature.cs:70, :35 / :36 / :37 |
| NotesFeature.SaveDueAt / NowMs / View / TryLoadAgain (new) | NotesFeature.cs:112 / :114 / :118 / :129 |
| NotesFeature.SurfaceBroke / Blurred / Edit / DeleteNote / UndoDelete / Activated | NotesFeature.cs:289 / :315 / :333 / :403 / :412 / :415 |
| NotesFeature.Host (Surface, DropPad) | NotesFeature.cs:45 |
| NotesPad.Generation (new), UndoMs, Tab, Plural | src/Mantle.Core/Features/Notes/NotesPad.cs:38, :23, :187, :193 |
| NotesFind (class), Hit, All / Count / QueryFrom | NotesPad.cs:226, Hit in the class, :233 / :249 / :259 |
| NotesFormat.Label / FullTitle | src/Mantle.Core/Features/Notes/NotesFormat.cs:128 / :140 |
| PadRect (+ Right, Bottom), NotesPadPlace.Place / PadW / PadH / Air | src/Mantle.Core/Features/Notes/NotesPadPlace.cs |
| PadNoteView, NotesPadView, NotesPadLook.* (new) | src/Mantle.Core/Features/Notes/NotesPadLook.cs:10, :18, from :28 |
| Track, Motion.SinkOriginX / SinkOriginY | src/Mantle.Core/Look/Levitate/Motion.cs:44, :84 |
| LevitateTokens.Ease / EaseLift | src/Mantle.Core/Look/Levitate/LevitateTokens.cs:161 |
| HostLoop.Post(Action) (App: loop.Post) | src/Mantle.Core/Lifecycle/HostLoop.cs:81 (IHostScheduler.Post :16) |
| ISurface, ISurfaceContext (Test, Dispatcher, Log, CallAsync, On), SurfaceAttribute (AtStart) | src/Mantle.App/Shell/ISurface.cs:45, :65 (:71, :74, :76, :86, :89), :27 (:37) |
| ThemePayload (View.Theme) | src/Mantle.Core/Look/LookShell.cs:12 |
| LevitateMotion.Reduced / Play / Slide | src/Mantle.App/Shell/Levitate/LevitateMotion.cs:25 / :99 / :119 |
| LevitatePanel (Layers, ctor, Place, Hover, Theme, Down, Release) | src/Mantle.App/Shell/Levitate/LevitatePanel.cs:60, :72, :94, :122, :147, :150, :153 |
| LevitateShadow.Float | src/Mantle.App/Shell/Levitate/LevitateShadow.cs:22 |
| IslandsInk.Token / Color / AccentBrush | src/Mantle.App/Shell/Levitate/IslandsInk.cs:34 / :43 / :63 |
| CssShadow (Box, Into, FromPixels) | src/Mantle.App/Surfaces/Osd/CssShadow.cs:21 (:67, :74) |
| LauncherGrid / LauncherStack (AutomationControlType) | src/Mantle.App/Surfaces/Launcher/LauncherUia.cs:11 / :18 |
| WindowKinds.Frameless / StripFrame | src/Mantle.App/Shell/Windows/WindowKinds.cs (namespace Mantle.App.Shell.Windowing) |
| TransparentBackdrop, MakeSeeThrough | src/Mantle.App/Native/TransparentBackdrop.cs |
| Win32: SW_SHOW :21, SWP_NOACTIVATE / SWP_NOZORDER :22, IsWindow :31; GetForegroundWindow, SetForegroundWindow, ShowWindow, SetWindowPos, GetDpiForWindow, Get/SetWindowLongPtr, GWL_EXSTYLE, WS_EX_*, SetLayeredWindowAttributes, LWA_ALPHA, DwmSetWindowAttribute, DWMWA_*, DWMWCP_DONOTROUND as in r3a-settings.md's table | src/Mantle.App/Native/Win32.cs |
| Mantle.App.Host.Quiet | as TopBarSurface.cs:111 uses it |
| TopBarSurface.NotesAnchor / NotesAnchorNow / NotesGone (new), NotesX | src/Mantle.App/Surfaces/TopBar/TopBarSurface.Notes.cs:73 / :75 / :84, :62 |
| TopBarSurface.Destroy calls NotesGone | src/Mantle.App/Surfaces/TopBar/TopBarSurface.cs:747 |
| TopBarRules.BarDip | src/Mantle.Core/Features/TopBar/TopBarRules.cs:17 |
| FrameNative.GetWindowRect | src/Mantle.App/Surfaces/Bar/Frame/FrameNative.cs (already used by NotesX) |
| InputKeyboardSource.GetKeyStateForCurrentThread | as Surfaces/Bar/Tasks/BarWindow.JumpList.cs:433 |
| Typography.SetNumeralAlignment, FontNumeralAlignment.Tabular | as Surfaces/Desktop/DeskPanes.cs:50 |
| TextBox.SelectionHighlightColorWhenNotFocused | WinUI TextBox (first use in native/) |
| NoteTab / NoteTabPeer (new; ButtonAutomationPeer, TabItem) | src/Mantle.App/Surfaces/QuickNotes/NotesSurface.cs (end of file) |
| test kit: Rig.Lines, ManualTime.AdvanceMs, the T(...) helper | tests/Mantle.Core.Tests/Features/HostTestKit.cs:261, :61; NotesFeatureTests.cs:44 |

`NotesSurface` is in the new namespace `Mantle.App.Surfaces.QuickNotes`, not `.Notes`, so it cannot collide with `Mantle.Core.Features.Notes` in a file that uses both. Searched native/src: there is no other `NotesSurface`, `NoteTab`, `NotesPadView`, `PadNoteView` or `NotesPadLook`.

## Commit 2: the Product Designer's fixes (t_420e84 / t_eb6cee), N4 the notice line

- **N1, N2, N3: kept as built** (the PD said ok). N1: "Not deleted: <reason>" stays in LvBarWarn until the next keystroke or delete, with no colon when the reason is empty. N2: no edge fades. N3: the font's own line height, the caret in LvBarInk, still a TextBox (no RichEditBox).
- **N4, Electron's notice line** (FUNCTION from Electron master 6f5735bb ui/notes/notes.js:135-139, its words as they are):
  - Core `NotesPadLook.Notice(outsideName, rescuedName)` joins "notes.md was changed outside Mantle: that version was kept as “<name>”" and "Notes an earlier run could not save were kept in “<name>”" with " · ". Null when there is neither.
  - Only FILE NAMES go in. A path is cut to its last part, like Electron's base() at notes.js:46. Note text never goes in.
  - `NotesPadView` gets two optional fields, `OutsideName` and `RescuedName`. `NotesFeature.View` fills them from `_outside["name"]` and the newest of the (up to 3) rescue files, by name.
  - `NotesPadLook.NoticeShown(words, hidden)` is the hide rule: shown when there are words and they are not the ones the ✕ hid. `NoticeDip = 28`, `HideNotice = "Hide this notice"`.
  - App `NotesSurface.Pad`: a new body row between the text and the foot (rows: top, find, text *, notice, foot). It is 28 tall with Padding 16,0,8,0 (CSS 0 8 0 16).
    - The line is a TextBlock: 12 px, LvBarInk2, one line, NoWrap, MaxLines 1, CharacterEllipsis. The whole line is its tooltip and its UIA name.
    - The ✕ is a 24 round button named "Hide this notice", with the Cancel glyph at 12 and AutomationId notes.notice.hide. It is painted like the other round buttons.
    - Collapsed, the row takes 0; shown, the star text row gives up the 28.
    - The ✕ hides these words until they change, for this run only: `_noticeHidden` lives on the surface object and is not reset when the window is made again.
    - Focus on the ✕ goes back to the text when the row hides.
    - Announced once: polite live region, raised only when the shown words appear or change, again after a window rebuild.
    - The log gets "notes: the notice was hidden" and never the words.
  - Tab order: text 7, ✕ 8, foot buttons 9 (they were 8).

Tests: `NotesPadLookTests` +2 facts (the words, the join, names only, the hide rule), now 8. `NotesFeatureTests` +1 fact: the copy names the outside-change copy after a real outside change, and the newest rescue file, by name only, with no note text and no folder. It is now 27. Written, not compiled or run.

### Check at the first run (commit 2)
- N2: the open tab still scrolls into view (many tabs, open the last one by Ctrl+Tab and by a click).
- N4: the notice shows on a profile with a notes-rescue file; the ✕ hides it; a new outside change brings it back with new words; Narrator reads it once.
- N4: the text area gives up exactly 28 (the foot does not move).

### Resolve table, commit 2

| Used | Where it is defined |
|---|---|
| NotesPadView.OutsideName / RescuedName (new, optional) | src/Mantle.Core/Features/Notes/NotesPadLook.cs:21 |
| NotesPadLook.NoticeDip / HideNotice (new) | NotesPadLook.cs:123 / :124 |
| NotesPadLook.Notice(string?, string?) / Notice(NotesPadView?) / NoticeShown / Base (new) | NotesPadLook.cs:128 / :137 / :140 / :142 |
| List<string>, string.Join, LastIndexOfAny | System.Collections.Generic / System (NotesPadLook.cs:1-2, already there) |
| NotesFeature.View fills the two (_outside, _rescued) | src/Mantle.Core/Features/Notes/NotesFeature.cs:125 (_outside :100, _rescued :102); Path.GetFileName from System.IO (:3) |
| NoticeCloseDip (new const) | src/Mantle.App/Surfaces/QuickNotes/NotesSurface.Pad.cs:25 |
| _noticeRow / _notice / _noticeClose / _noticeShownWords / _noticeHidden (new fields) | NotesSurface.Pad.cs:42-46 |
| the row built, ✕ via Round(...) | NotesSurface.Pad.cs:125-139 (Round at its existing def, "A 28 round toolbar button") |
| row order | NotesSurface.Pad.cs:172 |
| Notice() / HideNotice() (new) | NotesSurface.Pad.cs:437 / :460; called from Apply at :368 |
| PaintRound(_noticeClose), _notice.Foreground | NotesSurface.Pad.cs:331-332 |
| TextBlock.MaxLines / TextWrapping.NoWrap / TextTrimming.CharacterEllipsis | Microsoft.UI.Xaml.Controls / Microsoft.UI.Xaml (usings :10, :13) |
| AutomationProperties.SetLiveSetting, AutomationLiveSetting.Polite | Microsoft.UI.Xaml.Automation (:11), as _status uses it |
| FrameworkElementAutomationPeer, AutomationEvents.LiveRegionChanged | Microsoft.UI.Xaml.Automation.Peers (:12), as Foot() uses it |
| Control.FocusState, FocusState.Unfocused / Programmatic | Microsoft.UI.Xaml (:10) |
| ToolTipService.SetToolTip | Microsoft.UI.Xaml.Controls (:13) |
| tests: V(...) helper with `with { OutsideName = ... }` | tests/Mantle.Core.Tests/Features/Notes/NotesPadLookTests.cs:11; new facts :101, :119 |
| tests: T(...), Call, Type, Data / Dir / NotesMd, Secret | tests/Mantle.Core.Tests/Features/Notes/NotesFeatureTests.cs:44, :55, :62, :37-39, :23; new fact :451 |
| XAML keys | LvBarInk2 (already used); no new keys |
