# Settings pages 6: Mantle, Shortcuts, About, App power, Windows pieces

Core only. The pages are data (`docs/lanes/settings-kit.md`); the Settings window draws them. Nothing here has been seen on a screen.

## What is here
- `Features/Settings/Sections/Mantle/`: the Mantle page, the sections of this lane, and `NotInNative` (a command native does not have yet).
- `Sections/Shortcuts`, `Sections/About`, `Sections/AppPower`, `Sections/WindowsPieces`; the game mode line on `Sections/System/PowerPage.cs`.
- `SettingsAbout.cs`: `settings.about` and `settings.openLogs`.
- Tests: `tests/Mantle.Core.Tests/Features/Settings/` (`MantlePageTests`, `ShortcutsPageTests`, `AboutPageTests`, `SettingsAboutTests`,
  `AppPowerPageTests`, `WindowsPiecesPageTests`, `PowerGameModeTests`, `HomeLiveTests`, `FeatureCatalogRowsTests`).

## What the App passes
`SettingsFeature.Configure(new(...))` in `Mantle.App/App.xaml.cs` passes `LogFile`, `KeepReady` and `OpenWindows`. `OpenFolder` stays out:
Windows' shell opens the folder. Without one of them the page says why its control is off.
Settings and Task Manager obey their keep-ready switch (`KeepReadyWindow`). Files always opens fresh, so it has no switch.

## Icons
Every icon name used here has a glyph in `SettingsLook`; `SettingsLookTests` fails for a name without one.

## Pages that wait for a native feature
A command nobody registered gives one sentence and no controls. The page works with no change once the command exists.
- App power: `apppower.rules` and its writes.
- Windows pieces: `ramreclaim.list` and its writes.
- Welcome tour: the rules are in Core (`Features/Welcome`), but there is no window and no `welcome.show`.
  When it exists, change the fixed `false` in `SettingsAbout.cs` as well.

## Different from Electron
- Alt+Tab has one place, the "Window switcher" group: the feature's switch on top, then Alt+Tab, Win+N/Win+A and the options.
  With the feature off the group says so and offers the switch. There is no second card.
- Jump lists have no switch: on native they are part of the bar, not a feature (SETM-086).
- The task manager's Open button is on Apps, Startup, as in Electron. It stood on the Mantle page until that page was there; two pages with the row `apps.taskmgr` took the Mantle page down.
- An undo on App power re-reads the list at once; it was up to 4 seconds late before the tests caught it.

## Ledger
`docs/parity/settings-mantle.md` lines 84-259: 136 todo before; after that lane 80 ported, 1 tested, 55 todo; the rows themselves say what is true now. `launch.md` SNAP-104: ported.
Of the 55, 25 carry this lane's reason; the other 30 belong to Personalization, Apps and Notifications.
