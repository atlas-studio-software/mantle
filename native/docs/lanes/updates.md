# Lane n-updates: a new Mantle is out

Ledger: `ship.md` UPD-001..075, PKG-009, PKG-021; `settings-mantle.md` SETM-112; `launch.md` TST-115..123. No window or
browser was opened, nothing was downloaded and no request left the PC while this was built.

## What it does now

- **Native never updates itself.** Native exists only as an installed copy. It says a new one is out and opens the
  installer's link or the release page; the user runs the installer.
- **The look.** `UpdateCheck` (pure) asks GitHub for Mantle's latest release, 2 minutes after start and every 6 hours;
  30 minutes after a failure; at GitHub's own time after its limit. It sends the user agent `mantle-updater` and nothing else.
- **The feature.** `UpdatesFeature`: switch "Check for Mantle updates", on by default. A failed look is its health, in words.
  Switched off, `no-updates.local` beside the exe and a `--test` run are "off" with a reason, never a fault.
- **What he sees.** `UpdateBanners` through Mantle's own banners: Download, Release page, Later. Later and the X hide it for
  24 hours; another version shows at once. The tray has "Update Mantle to vX…" while there is one, and brings the banner back.
  A link that cannot be opened is said on a card, with the link to copy.
- **Settings, About.** When it last looked and what it found, the offer, Look now, the switch.
- **Not in the way.** Mantle's own looks wait while a game or something full screen is on, and come seconds after a game.
  One timer, for the next look only. After sleep a due look waits a minute for the network. A look he asks for always runs.

## Rules

- Only `https://api.github.com` may be asked (`UpdateNet.Allowed`); in a `--test` run only `http://127.0.0.1:<port>`, and only
  through `MANTLE_UPDATE_TEST`, a file with `apiBase`, `owner`, `repo`, `firstMs`, `everyMs`, `packaged.version`.
- Links are opened through a port, https only. Tests hand in a pretend one.
- `update.log` holds steps and versions, never a link, path or name. It keeps its newest 200 lines.
- `features\updates.json` is shared with Electron: `cache`, `laterTag`, `laterUntil` as Electron writes them, other keys kept.

## What went away, and why

- The clone road (UPD-006, 039..041, 059..061, 070..075): native has no git folder to update.
- The watcher, its records and the after-restart cards (UPD-050..058): they follow an update Mantle applies itself, which an
  installed copy refuses (UPD-021). The progress, failed, updated and restart-failed cards had no caller, so they and their
  tests were removed from `UpdateBanners`.
- `Restarter.ForUpdateAsync` (`Lifecycle/Restart.cs`) has no caller now. It is left where it is, with its tests.

## Tests

- Core: `Features/Updates/*`, `Features/Settings/AboutPageTests.cs`.
- UI, written and never run: `Mantle.UiTests/Updates/UpdatesTests.cs`, against a pretend GitHub on 127.0.0.1
  (`PretendGitHub.cs`): the banner and Later, the tray row, a link that cannot be opened, a release with no installer,
  the Settings rows.

## Still to do

- Run the UI tests in the cloud and look at their screenshots, light and dark.
- A live look at the real GitHub, and Download opening the browser, by hand.
- UPD-080..082, the installer's side, are lane `n-install`'s.
- For the owner: may Mantle one day download and start the installer itself? Taken as no, as today.
