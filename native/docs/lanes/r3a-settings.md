# Lane r3a-settings: Mantle Settings (Win+I, SETM-001), the Core half

Branch `native/r3a-settings`, off `native/r19-switch` 2fd76ee5. Round 3a of the round-3 plan (EM t_d688cc, CEO t_7bc234):
FUNCTION is ported from Electron master 6f5735bb `lib/features/settings.js` over `lib/features.js`, never its look.
No screen is drawn here: the window waits for the Product Designer's native spec.

## What is Core-done

`native/src/Mantle.Core/Features/Settings/`:

- `SettingsModel.cs` (pure):
  - the sections (settings.js:59)
  - the navigation request `Nav` (navFrom :130-139: built-in or known section, plain page/row ids, query cut at 100)
  - `Asked` (:420)
  - `FeatureView` (featureView :181-185)
  - `Shortcuts` (shortcutsOf :164-178, labels WHAT :110-119)
  - `WindowsUri` (MS_RE :60, openWindows :788-790)
  - `NotHealthy` (the Mantle warning dot, SETM-025)
- `SettingsFeature.cs`: the commands, each a pass-through to what already owns the state. `settings.enable` and `settings.option` are the read/write road for EVERY native feature's switch and options: autopause, topbar, corners, gamemode and the rest (features.json, `features\<name>.json`). They go through `IFeatureDirectory` (FeatureHost.TrySetEnabled / SetOptionAsync, logged "by Mantle Settings (Win+I)").
  - `settings.mantle`: features, switcher, shortcuts, problems, notHealthy, keepReady (:705-709)
  - `settings.enable {feature,on}` (:723-726). Refused in words:
    - an unknown or empty feature: `Mantle has no feature called "<name>"`, with no record
    - an `on` that is not true/false: `on must be true or false`, with the record and nothing written (lib/features.js:387)
    - a feature that did not load (`<label> did not load, so it cannot be switched (<why>)`)
    - a feature that was stopped at put-back (`<label> was stopped when Mantle put Windows back; it comes back when Mantle restarts`)
    - a switch that did not move (`the switch did not move`)
  - `settings.option {feature,key,value}` (:728-731). A missing value is a reset, as Electron's `undefined` is. Refused with the read-back value: a bad value (FeatureOptions.Check words), an unknown option, Mantle putting Windows back, a save that failed.
  - `settings.switcher {altTab?,winKeys?}` (:750-760), through `switcher.set`, which refuses an empty patch
  - `settings.keepReady {surface,on}` (:715-721)
  - `settings.hello`, `settings.open {section,page,row,query,via}` (:414-425): refused when stopped, switched off, or with no window
  - `settings.openWindows {uri}` (:788-794): only `ms-settings:` pages; a test run answers `dryRun`
  - one `settings.changed {what}` 120 ms after any switch, option or health change from anywhere, only while a window is up (:534-539)
- Tests: `native/tests/Mantle.Core.Tests/Features/Settings/SettingsFeatureTests.cs`, 11 facts. Written, not run (no SDK on the laptop; cloudtest only on the EM's word).

## Not wired (on purpose)

`SettingsFeature` has no `[Feature]` mark, so it is not in the catalog. Taking Win+I with no window would swallow Windows' own Settings key for nothing, and a tray row would switch a window that does not exist. The screen lane adds `[Feature("settings", "Mantle Settings (Win+I)", true, Chords = new[] { "Win+I" }, Rest = true)]` and hands `Host.Show`, `Host.Call` (the bus), `Host.KeepReady` and `Host.OpenWindows` from Mantle.App. Until then this build behaves exactly as before.

## Waiting on the Product Designer's spec

- The window and every SETM row about drawing: SETM-003..007, 012..014, 022..036, 042..049 and up.
- The Win+I chord and the catalog mark, which come with the window.
- `settings.sections`, `pickPath` / `pickFolder` (an owned folder dialog), `about`, `openLogs`, `catalog`, `displays`, `startup` / `startupSet`, `window`: they need the window or App-side readers.

## Resolve table, commit 1 (SettingsModel, SettingsFeature, tests)

Usings: `System`, `System.Collections.Generic`, `System.Linq`, `System.Text.Json`, `System.Text.Json.Nodes`, `System.Text.RegularExpressions`, `System.Threading.Tasks` (BCL); `Mantle.Core.Commands` (CommandResult, CommandCall, CommandHandler); `Mantle.Core.Features` (tests); `Mantle.Core.Features.Settings` (tests); `Xunit`. XAML keys: none.

| Used | Where it is defined |
|---|---|
| FeatureInfo (16 fields) | src/Mantle.Core/Features/IFeatureHostAccess.cs:26 |
| OptionView | IFeatureHostAccess.cs:33 |
| FeatureAnswer (Ok, Reason, Feature, Option) | IFeatureHostAccess.cs:36 |
| IFeatureDirectory.List / SetEnabled / SetOptionAsync / OnChange | IFeatureHostAccess.cs:41 / :42 / :43 / :46 |
| IFeatureHostAccess.Features | IFeatureHostAccess.cs:65 |
| FeatureCommands.ListJson | src/Mantle.Core/Features/FeatureCommands.cs:45 |
| IFeature | src/Mantle.Core/Features/IFeature.cs:92 |
| IFeatureContext.Flags / Log / Command / Health / Enabled / Broadcast | IFeature.cs:117 / :120 / :127 / :138 / :141 / :153 |
| FeatureAttribute(name, label, defaultOn), .Rest (get; set) | IFeature.cs:29, :47 |
| FeatureDescriptor.Of | IFeature.cs:82 |
| FeatureOption(Key, Label, Kind, Default) { Min, Max, Unit } | IFeature.cs:57, :61, :62, :64 |
| FeatureStop | IFeature.cs:89 |
| FeatureFlags.Test | IFeature.cs:106 |
| CommandCall.Args | src/Mantle.Core/Commands/ICommandBus.cs:54 |
| CommandResult(Ok, Result, Error), Success, Fail | ICommandBus.cs:63, :65, :67 |
| CommandHandler | ICommandBus.cs:75 |
| HostClock(TimeProvider?, SynchronizationContext?), Later | src/Mantle.Core/Features/HostClock.cs:16, :42 |
| KeepReady.Reason / SetAsync / View | src/Mantle.Core/Features/KeepReady.cs:74 / :82 / :123 |
| KeepReadyRow, KeepReadyAnswer | KeepReady.cs:21, :24 |
| FeatureHost.Installed / Wanted / TrySetEnabled (tests) | src/Mantle.Core/Features/FeatureHost.cs:112 / :197 / :423 |
| FeatureHost.Load (tests) | src/Mantle.Core/Features/FeatureHost.Lifecycle.cs:20 |
| FeaturePiece.Ok / Reason (tests) | src/Mantle.Core/State/ShellState.cs:100 |
| switcher.settings / switcher.set (the commands Host.Call names) | src/Mantle.Core/Features/Switcher/SwitcherFeature.cs:186 / :187 |
| Rig, Rig.D, Rig.HookTakesAll, Rig.Logged | tests/Mantle.Core.Tests/Features/HostTestKit.cs:254, :291, :306, :288 |
| HostLoop.Run, ManualTime.AdvanceMs | HostTestKit.cs:102, :61 |
| TestBus.Has / CallAsync | HostTestKit.cs:130 / :139 |
| TestEvents.Published, TestHub.Piece | HostTestKit.cs:149, :201 |
| MemoryStores.Get, MemoryStore.TryGet | HostTestKit.cs:238, :215 |
| FakePlatform.Start | tests/Mantle.Core.Tests/Platform/FakePlatform.cs:65 |
| internal SettingsModel.Parse from tests | src/Mantle.Core/Mantle.Core.csproj:23 InternalsVisibleTo Mantle.Core.Tests |

New namespace `Mantle.Core.Features.Settings`: no type, namespace or unqualified `Settings.` use in native/ clashes with it (searched).

## Commit 2: the App half (the island), from the Product Designer's spec

Spec: `apps-r3/native/SETTINGS.md` in proto/designs, local commit b1854f3 (EM t_76f477). This replaces the "Not wired" note above: `SettingsFeature` now carries `[Feature("settings", "Mantle Settings (Win+I)", true, Chords = { "Win+I" }, Rest = true)]`. Written, NOT compiled or run (no SDK on the laptop; one rebuild per round, on the EM's word).

What it does:
- **Core** `SettingsFeature`:
  - It is in the catalog with Win+I. The App hands it `Show` and the new `Hide` through `Configure` (parameterless ctor, read at install).
  - Win+I toggles the island: up means close, otherwise open at Home or at the place a link asked for.
  - `settings.closed` is sent by the island when it closes itself.
  - Switching the feature off, a game rest, or a stop closes the island.
  - With no `Show`, the feature is unhealthy with `NoSurface`, so Win+I stays Windows' own.
- **Core** `SettingsPage` (pure):
  - the spec's 4 groups and their 21 features, plus Other;
  - the row name (the label before any brackets);
  - the status line and its ink (first match wins): did not load, stopped at put-back, broken, off, resting, keys failed, not healthy, then on (the bracket text, capitalised, or "On");
  - the switch state, with "locked" = shown off and does not move;
  - find (name, key, chords; case-insensitive);
  - the refusal words, the `settings.enable` answer, and the row a link points at.
- **Core** `LauncherService.OpenSettings`: the launcher's "Mantle Settings" row opens the island. If it cannot, Windows Settings opens as before and the log says why.
- **App** `Surfaces/Settings/SettingsSurface(.List).cs`, `[Surface("settings", AtStart = true)]`:
  - Only a listener at start. The window is made at the first open, then parked.
  - Size: 560 wide, radius 20. Height is the whole list's, between 320 and the work area less 96. It is centred on the work area of the monitor under the pointer.
  - It has the Levitate layers and the float shadow.
  - It is a tool window: not in Alt+Tab, not on the bar.
  - It opens with LiftIn, about its centre, while the whole window fades in; it closes by fading out whole (`WindowFrame.Arrive`/`Leave`).
    Reduced motion: a 120 ms fade.
  - Header 56, with the title (16/600 Display) and Close (32).
  - Find field 36, radius 8, on fill-2, with its own clear button.
  - Rows are 56, each a ToggleButton (UIA Toggle, Name = the feature, ItemStatus = the status line) restyled with lightweight resources: rest clear, hover LvBarFillHover, pressed LvBarFillPressed, and press scale .985. The focus ring is the system focus visual: accent, 2 thick, offset 2.
  - Keys: roving focus. Up/Down/Home/End/PageUp/PageDown move between rows. Down from the field enters the list, and Up from the first row goes back to the field. Esc clears the field, then closes.
  - States: placeholders after 300 ms, the error line with Try again, and the empty-find line with Clear.
  - A refused switch springs back, and the status reads "Couldn't switch it: <words>" in LvBarWarn for 6 s or until the next change. The status TextBlock is an assertive live region and raises LiveRegionChanged.
- **App** `App.xaml.cs`: `SettingsFeature.Configure` (Show = `SettingsSurface.Ask`, Hide = `SettingsSurface.Close`, the bus as caller "settings", the host clock), and `launcher.OpenSettings`.

Entry points:
- Win+I.
- The top bar's Mantle menu (already RunChord("Win+I"), TopBarFeature.Commands.cs:119-125).
- The tray's "Open Mantle Settings" (TrayController.cs:173: settings.open, shown once the command exists).
- The desktop menu (DeskMenu.cs:37).
- The launcher row.
- `settings.open {section, row}` links. The row may be the feature name or a dotted id that ends in one (`corners.delay`, the calendar's `time.datetime.gcal`).

Decisions in code (the spec left them open, or the code gave a reason):
- **Switch:** quick settings has no switch control (its tiles are buttons), so one is drawn to the spec's sizes. Track 40x22, radius 11. Thumb 16, inset 3, travel 18, moved by a 160 ms `Vector3Transition`; WinUI's transition takes no bezier, so the curve is its default, not LvEaseBezier. With reduced motion there is no slide and the colours swap.
- **On accent:** the colours quick settings uses for an "on" tile. That is `IslandsInk.Accent` (QsLook.cs:77-78: LgAcc becomes the accent, LgAccOn its ink): the track takes the accent, the thumb its ink.
- **Groups and size:** the group names, the 4 groups and Other are kept as the spec gives them. Height follows the whole list, so typing in find never resizes the island.
- **Settings lists itself:** no. Switching Settings off from inside would close the island, leaving only the tray to bring it back. The tray keeps that switch.
- **A state the spec has no line for:** on, keys fine, but not healthy. It reads "On, but it isn't working: <reason>" in LvBarWarn.
- **Locked rows** (did not load, stopped) stay focusable so the status can be read. The switch is drawn at .45 and does not move.

Not built (named so nobody assumes it):
- The list's 24 DIP edge fade. WinUI has no element opacity mask; it needs a composition mask brush, and drawing that blind is a guess. It is a documented difference until a run can look at it.
- A "switch it in Settings" link control anywhere new. The road is `settings.open {section:"mantle", row:"<feature>"}`; AutoPauseFeature.cs:420 only says it in words.
- Options, sections, keep-ready, Windows pages: not in v1 (spec).
- No UI test yet.
- No PARITY.md row was flipped. Rows stay "written, not run" until a green NATIVE-CI run.

### Resolve table, commit 2

Usings:
- **SettingsSurface.cs:** `System`, `System.Text.Json.Nodes`.
- **SettingsSurface.List.cs:** adds `System.Collections.Generic`, `System.Linq`, `System.Numerics` (Vector3), `System.Text.Json`, `System.Threading.Tasks`.
- **Both files, Mantle namespaces:**
  - `Mantle.App.Native` (Win32, TransparentBackdrop)
  - `Mantle.App.Shell.Levitate` (IslandsInk, LevitatePanel, LevitateMotion, LevitateShadow)
  - `Mantle.App.Shell.Windowing` (WindowKinds)
  - `Mantle.App.Surfaces.Bar.Frame` (FrameNative)
  - `Mantle.App.Surfaces.Launcher` (LauncherGrid, LauncherStack)
  - `Mantle.App.Surfaces.Osd` (CssShadow)
  - `Mantle.Core.Features.Settings` (SettingsFeature, SettingsModel, SettingsPage)
  - `Mantle.Core.Look` (ThemePayload)
  - `Mantle.Core.Look.Levitate` (Motion)
- **Both files, WinUI namespaces:** `Microsoft.UI.Dispatching` (DispatcherQueue, DispatcherQueueTimer), `Microsoft.UI.Text` (FontWeights), `Microsoft.UI.Windowing` (OverlappedPresenter, DisplayArea, WindowActivationState via Microsoft.UI.Xaml), `Microsoft.UI.Xaml`, `.Automation`, `.Automation.Peers` (AutomationControlType, AccessibilityView, AutomationLiveSetting, AutomationEvents, FrameworkElementAutomationPeer), `.Controls`, `.Controls.Primitives` (ToggleButton), `.Input`, `.Media`, `Windows.System` (VirtualKey).
- **SettingsPage.cs:** `System`, `System.Collections.Generic`, `System.Linq`, `System.Text.Json`.
- **Tests:** `Mantle.Core.Features` (FeatureInfo, FeatureCommands, OptionView), `Mantle.Core.Commands` (Catalogs), `Xunit`.

XAML keys read in code:
- Theme/Levitate.xaml ThemeDictionaries, through `IslandsInk.Token`: LvBarInk :48/:68, LvBarInk2 :49/:69, LvBarWarn :52/:72, LvBarDown :54/:74, LvBarFillHover :55/:75, LvBarFillOn :56/:76, LvBarFillStrong :57/:77, LvBarFillPressed :58/:78.
- Theme/Levitate.xaml: `LvFontDisplay` :173, read with a fallback.
- WinUI lightweight keys:
  - `TextControl*`, as LauncherSurface.cs:197-206.
  - `ToggleButtonBackground*`, `ToggleButtonBorderBrush*`, `ToggleButtonForeground*`.
  - `ButtonBackground*`, `ButtonBorderBrush*`, `ButtonForeground*`.

| Used | Where it is defined |
|---|---|
| Win32.GWL_EXSTYLE | src/Mantle.App/Native/Win32.cs:11 |
| Win32.WS_EX_TOOLWINDOW / WS_EX_NOACTIVATE | Win32.cs:13 |
| Win32.WS_EX_LAYERED / WS_EX_TRANSPARENT | Win32.cs:14 |
| Win32.LWA_ALPHA, SetLayeredWindowAttributes | Win32.cs:18, :19 |
| Win32.GetWindowLongPtr / SetWindowLongPtr | Win32.cs:33 / :34 |
| Win32.GetForegroundWindow / SetForegroundWindow | Win32.cs:39 / :40 |
| Win32.ShowWindow, SW_SHOW | Win32.cs:41, :21 |
| Win32.SetWindowPos, SWP_NOACTIVATE / SWP_NOZORDER | Win32.cs:45, :22 |
| Win32.DwmSetWindowAttribute | Win32.cs:58 |
| Win32.DWMWA_WINDOW_CORNER_PREFERENCE / DWMWA_BORDER_COLOR | Win32.cs:59 |
| Win32.DWMWCP_DONOTROUND, DWMWA_COLOR_NONE | Win32.cs:60, :61 |
| Win32.POINT, RECT | Win32.cs:100, :101 |
| Win32.MONITORINFO (rcMonitor, rcWork) | Win32.cs:103 |
| Win32.MonitorFromPoint, GetMonitorInfoW | Win32.cs:104, :105 |
| Win32.GetDpiForWindow | Win32.cs:107 |
| FrameNative.GetCursorPos | src/Mantle.App/Surfaces/Bar/Frame/FrameNative.cs:10 |
| TransparentBackdrop (ctor), MakeSeeThrough | src/Mantle.App/Native/TransparentBackdrop.cs:14, :52 |
| WindowKinds.Frameless / StripFrame | src/Mantle.App/Shell/Windows/WindowKinds.cs:97 / :108 |
| LauncherGrid / LauncherStack (AutomationControlType) | src/Mantle.App/Surfaces/Launcher/LauncherUia.cs:11 / :18 |
| CssShadow.Box, Into, FromPixels | src/Mantle.App/Surfaces/Osd/CssShadow.cs:27, :67, :74 |
| LevitateShadow.Float | src/Mantle.App/Shell/Levitate/LevitateShadow.cs:22 |
| LevitatePanel(name, radius), Layers, Place(7), Hover, Theme, Down, Release | src/Mantle.App/Shell/Levitate/LevitatePanel.cs:72, :60, :94, :122, :147, :150, :153 |
| LevitateMotion.Reduced / Play / Press / Release | src/Mantle.App/Shell/Levitate/LevitateMotion.cs:25 / :99 / :76 / :77 |
| IslandsInk.Token / Color / Accent / AccentBrush | src/Mantle.App/Shell/Levitate/IslandsInk.cs:34 / :43 / :55 / :63 |
| Motion.SinkOut / LiftIn | src/Mantle.Core/Look/Levitate/Motion.cs:66 / :75 |
| ThemePayload(View, Look) | src/Mantle.Core/Look/LookShell.cs:12 |
| Host.Quiet (Mantle.App.Host) | src/Mantle.App/Program.cs:25 (class :17) |
| SurfaceAttribute(name) { AtStart }, ISurface, ISurfaceContext (Dispatcher, Log, Test, On<T>, CallAsync) | src/Mantle.App/Shell/ISurface.cs:27, :45, :65 |
| CommandResult(Ok, Result, Error) | src/Mantle.Core/Commands/ICommandBus.cs:63 |
| ICommandBus.CallAsync(name, args, caller) (App: settingsBus) | ICommandBus.cs:91 |
| IFeatureContext.OnChord / OnEnabled | src/Mantle.Core/Features/IFeature.cs:131 / :144 |
| FeatureStop.Rest | IFeature.cs:89 |
| FeatureHost.Wanted / FireChord / RestAllAsync (tests) | src/Mantle.Core/Features/FeatureHost.cs:197 / :375; FeatureHost.Lifecycle.cs:293 |
| Catalogs.Features (tests) | src/Mantle.Core/Commands/HostCommands.cs:78 |
| FeatureInfo (16 fields), FeatureCommands.ListJson (tests) | IFeatureHostAccess.cs:26; FeatureCommands.cs:45 |
| SettingsFeature [Feature] :25, Configure :54, Current :57, settings.closed :100, OnChord :101, Toggle :119, Close :127 | src/Mantle.Core/Features/Settings/SettingsFeature.cs |
| SettingsPage.Listed :51, GroupOf :54, NameOf :68, Brackets :76, RowOf :87, Rows :115, Matches :131, Build :140, FeatureOfRow :154, RefusedLine :168, EnableAnswer :171 | src/Mantle.Core/Features/Settings/SettingsPage.cs |
| LauncherService.OpenSettings :174, used :188 | src/Mantle.Core/Features/Run/LauncherService.cs |
| SettingsSurface [Surface] :43, Ask :55, Close :64, ApplyTheme :293, Open :314, Place :355, Lay :377, Shadow :398, HideNow :426 | src/Mantle.App/Surfaces/Settings/SettingsSurface.cs |
| BuildList :60, Load :93, Render :129, MakeRow :174, Fill :230, PaintSwitch :251, Flip :270, FocusRow :386, OnListKey :397 | src/Mantle.App/Surfaces/Settings/SettingsSurface.List.cs |
| SettingsFeature.Configure (App), launcher.OpenSettings (App) | src/Mantle.App/App.xaml.cs:283, :351 |

New namespace `Mantle.App.Surfaces.SettingsIsland`. It is not `.Settings`, so it can never shadow `Mantle.Core.Features.Settings` in a file that imports both; no type named Settings exists in Mantle.App (searched).

Tests:
- `SettingsFeatureTests`: 11 facts before, plus 6 new: Win+I toggles; a close by the island means the next Win+I opens it; off closes the island; a rest closes it; no island means Win+I stays Windows'; the catalog mark. One assertion changed: the chord check now allows Win+I.
- `SettingsPageTests`: 5 new facts.
- Total: 22 facts. Written, not run.

## Commit 3: fixes from the Product Designer's design check of c701fe35

- **Status lines with no reason** (`SettingsPage.RowOf`, the new `SettingsPage.Why`): an empty or blank reason ends the line at the phrase, with no colon and no "no reason was given" tail. So the lines read "Didn't load", "On, but its keys aren't working" and "On, but it isn't working". With a reason, the line is "<phrase>: <reason>" as before, and the ink is still LvBarWarn. The keys line takes keysReason, else the feature's reason. The refusal line (`RefusedLine`) was not part of the check and is unchanged.
- **The last row's focus ring:** `_list` gets a bottom padding of 4 (`ListBottomDip`), and `ListHeight` adds the same 4. The ring is 2 thick at offset 2, so it sits 4 DIP below the row, and the ScrollViewer would clip it. The padding sits under every state (rows, placeholders, error, no match), so the 4 is in every height, not only the rows' one.
- **Kept as built (the PD said ok):** the switch's linear WinUI curve (a documented difference), the quick settings on-accent pair, Settings not in its own list, and no edge fade (no fallback strip; a documented gap for v1).

Check at the first run:
- The focus ring's radius should be 10 (the row's 8 plus the offset 2). The row sets `FocusVisualMargin = -2` (SettingsSurface.List.cs, the row's ToggleButton), and the system visual may still draw at radius 8.
- If the switch's slide looks mechanical, the fix is a composition implicit animation on Translation with LvEaseBezier (0.2,0.8,0.2,1; Theme/Levitate.xaml:179). TopBarSurface.Motion.cs already drives Translation through composition (`ElementCompositionPreview.SetIsTranslationEnabled` at :51, `StartAnimation("Translation", ...)` at :59). That one is an explicit keyframe animation, so an implicit one would be new here.

Tests: 1 new `SettingsPageTests` fact, covering the empty and non-empty reason for all three lines. `SettingsPageTests` now has 6 facts, and the lane has 23. Written, not compiled or run.

### Resolve table, commit 3

| Used | Where it is defined |
|---|---|
| SettingsPage.Why (new) | src/Mantle.Core/Features/Settings/SettingsPage.cs:113 |
| SettingsPage.RowOf, Or | SettingsPage.cs:87, :109 |
| string.IsNullOrWhiteSpace, string.Trim | System (SettingsPage.cs:1 `using System;`) |
| SettingsPage.Row (Status, Tone, Locked), Tone.Warn | SettingsPage.cs (unchanged since c701fe35) |
| ListBottomDip (new const) | src/Mantle.App/Surfaces/Settings/SettingsSurface.List.cs:34 |
| ListHeight / ListBody (new split) | SettingsSurface.List.cs:83 / :85 |
| Thickness | Microsoft.UI.Xaml (already used in this file) |
| LauncherStack.Padding (StackPanel) | src/Mantle.App/Surfaces/Launcher/LauncherUia.cs:18 |
| ContentHeight (caller of ListHeight) | src/Mantle.App/Surfaces/Settings/SettingsSurface.cs:395 |
| test F(...) helper (ok, loaded, keys, reason, keysReason, chords) | tests/Mantle.Core.Tests/Features/Settings/SettingsPageTests.cs:15 |
| XAML keys | none new (LvEaseBezier at Theme/Levitate.xaml:179 is only named, not used) |

## Commit 4: the refusal line follows the no-colon rule (the Product Designer's check t_420e84)

- **`SettingsPage.RefusedLine`:** with a reason, the line is still "Couldn't switch it: <reason>". With an empty or blank reason (or null), it is now "Couldn't switch it" alone: no colon, and the "no reason was given" tail is gone. It goes through the same `SettingsPage.Why` as the three status lines, so all four lines follow one rule. `SettingsPage.Refused` loses its trailing ": " (nothing else used it).
- In practice `EnableAnswer` already turns a refusal with no reason into "the switch did not move", so the bare phrase shows only when a caller passes nothing at all.
- **Kept as built** (the owner said yes): Win+I opens Mantle Settings, on by default, with the game hand-back.

Tests: 1 new `SettingsPageTests` fact (null, empty, blank, and a reason with spaces round it); 1 old line asserting the tail was removed. `SettingsPageTests` now has 7 facts and the lane has 24. Written, not compiled or run.

### Resolve table, commit 4

| Used | Where it is defined |
|---|---|
| SettingsPage.Refused (const, now "Couldn't switch it") | src/Mantle.Core/Features/Settings/SettingsPage.cs:34 |
| SettingsPage.Why | SettingsPage.cs:113 |
| SettingsPage.RefusedLine | SettingsPage.cs:173 (caller: src/Mantle.App/Surfaces/Settings/SettingsSurface.List.cs:299, unchanged) |
| Assert.Equal, Assert.DoesNotContain | Xunit (SettingsPageTests.cs `using Xunit;`, already used) |
| new fact A_refusal_with_no_reason_ends_at_the_phrase_with_no_colon | tests/Mantle.Core.Tests/Features/Settings/SettingsPageTests.cs:151 |
| XAML keys | none |
