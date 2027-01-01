# Lane n-updates: a new Mantle is out, and Mantle installs it

Ledger: `ship.md` UPD-001..077, PKG-009, PKG-021; `settings-mantle.md` SETM-112; `launch.md` TST-115..123. No window or
browser was opened, nothing was downloaded and no request left the PC while this was built.

## What it does now

- **An installed copy updates itself.** Only the copy `Mantle-Setup.exe` made, and only live (`UpdatePlace`). It fetches the
  new `Mantle-Setup.exe` into `%LOCALAPPDATA%\Mantle Update`, keeps it only with the size and SHA-256 GitHub gives
  (`UpdateDownload`), waits for a quiet moment (`UpdateMoment`, looked at once a minute) and starts it with `/S /UPDATE=<id>`
  (`UpdateInstall`). Any other copy only offers the release.
- **The switch.** `updates.auto`, "Install updates by itself", on until somebody turns it off. Off: nothing is downloaded by
  itself and the banner offers the release. `updates.update` ("Update now") minds only a game or something full screen, a
  recording, half-done work and the end of the session.
- **Smart App Control.** While it is on in Windows no update is fetched or started, asked or not (`UpdateMoment.SmartControl`); the setup refuses one too.
- **The way back.** The setup keeps the old copy and gives the new one 180 s to write `up-<id>`. No sign: Windows is put back,
  then the old copy, and it is started. The next start reads `result-<id>.txt` (`UpdateAfter`) and says what happened.
- **Giving up.** `UpdateFails`: a version that did not start once, or failed three times another way, is not tried by itself again.
  The banner offers it with the reason. A newer version starts fresh.
- **The look.** `UpdateCheck` (pure) asks GitHub for Mantle's latest release, 2 minutes after start and every 6 hours;
  30 minutes after a failure; at GitHub's own time after its limit. It sends the user agent
  `mantle-updater`, and no account or cookie.
- **The feature.** `UpdatesFeature`: switch "Check for Mantle updates", on by default. A failed look is its health, in words.
  Switched off, `no-updates.local` beside the exe and a `--test` run are "off" with a reason, never a fault.
- **What he sees.** For a release Mantle does not install itself, `UpdateBanners` through Mantle's own banners: Download,
  Release page, Later. Later and the X hide it for
  24 hours; another version shows at once. The tray has "Update Mantle to vX…" while there is one, and brings the banner back.
  A link that cannot be opened is said on a card, with the link to copy.
- **Settings, About.** When it last looked and what it found, the offer, Look now, the switch.
- **Not in the way.** Mantle's own looks wait while a game or something full screen is on, and come seconds after a game.
  One timer, for the next look only. After sleep a due look waits a minute for the network. A look he asks for always runs.

## Rules

- The look may ask only `https://api.github.com` (`UpdateNet.Allowed`), the download only `https://github.com` and
  `https://*.githubusercontent.com` (`UpdateDownload.Allowed`); in a `--test` run only `http://127.0.0.1:<port>`, and only
  through `MANTLE_UPDATE_TEST`, a file with `apiBase`, `owner`, `repo`, `firstMs`, `everyMs`, `packaged.version`.
- Links are opened through a port, https only. Tests hand in a pretend one.
- `update.log` holds steps and versions, never a link, path or name. It keeps its newest 200 lines.
- `features\updates.json` is shared with Electron: `cache`, `laterTag`, `laterUntil` as Electron writes them, other keys kept.
  Native adds `auto`, `failed`, `said`, `counted`, `readyTag`, `readyAt`.

## What went away, and why

- The clone road (UPD-006, 039..041, 059..061, 070..075): native has no git folder to update.
- The watcher script and its records (UPD-054..058): the setup does that job, see "The way back". There are no progress, updated
  or failed cards: Mantle is closed meanwhile, and nobody was at the PC. What happened is in `updates.state` and update.log.
- `Restarter.ForUpdateAsync` (`Lifecycle/Restart.cs`) has no caller now. It is left where it is, with its tests.

## Tests

- Core: `Features/Updates/*`, `Features/Settings/AboutPageTests.cs`.
- UI, written and never run: `Mantle.UiTests/Updates/UpdatesTests.cs`, against a pretend GitHub on 127.0.0.1
  (`PretendGitHub.cs`): the banner and Later, the tray row, a link that cannot be opened, a release with no installer,
  the Settings rows.

## Still to do

- Run the UI tests in the cloud and look at their screenshots, light and dark.
- A live look at the real GitHub, and Download opening the browser, by hand.
- UPD-080..082, the release flow, are lane `n-install`'s.
- The whole way from a pretend release to the new Mantle, in the cloud. Until then the ledger's rows say "built".
- Decided by the owner: automatic updates are part of 0.2.0 and on for everyone, with a switch.
