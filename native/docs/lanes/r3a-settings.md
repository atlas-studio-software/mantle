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
