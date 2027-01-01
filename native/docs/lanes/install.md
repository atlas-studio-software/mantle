# The installer, the first start and the uninstall

**The rule above all others:** Mantle changes Windows' shell. Its files are never replaced or removed while Windows is not confirmed back, and Mantle is never killed first: it is asked to quit, then the restore script runs, then its answer must start with `verified`. If that fails nothing is changed, the reason is shown, and a silent run exits 3.

**State:** the setup has run in the cloud many times, on throwaway GitHub runners. The last full trial passed 138 of 138 checks: install, first start, quit, update over a live copy, install over the published Electron 0.1.1, a refusal when Windows is not confirmed back, and uninstall. Core tests check what the text of the scripts can prove, and play `put-windows-back-native.ps1`, `take-over-autostart.ps1` and `take-out-player.ps1` with made-up answers.

## The pieces

| file | what it does |
|---|---|
| `native/VERSION` | the one version number |
| `native/installer/build-installer.ps1` | publishes Mantle and compiles `Mantle-Setup.exe` with a given NSIS |
| `native/installer/mantle.nsi` | the setup and `Uninstall Mantle.exe` |
| `native/installer/put-windows-back-native.ps1` | the rule above: ask, restore, check the answer, check that nothing still runs |
| `native/installer/take-over-autostart.ps1` | carries the start at sign-in from an Electron copy over to native |
| `native/installer/take-out-player.ps1` | takes Mantle Player out of Windows' lists of apps when Mantle is removed |
| `native/installer/ci-installer.ps1` | the whole cloud run: pinned NSIS and Electron installer, build, install test; refuses to run on a PC |
| `native/installer/ci-install-test.ps1` | the install test; refuses to run anywhere but on a throwaway GitHub runner |
| `.github/workflows/native-installer.yml` | calls `ci-installer.ps1` and keeps the file as an artifact; started by hand only |
| `Core/Boot/FirstStart.cs`, `App/Surfaces/FirstStart/` | the question at the first start |

## The first start

- **Installed** means that `Uninstall Mantle.exe` is beside `MantleNative.exe`. Any other copy still refuses a start without `--live` or `--test`, with exit code 2. The program asks this once (`Host.Installed`); the welcome's last card follows the same answer.
- A plain start of an installed copy goes live when `installed-consent.json` holds a yes, else it asks. Electron's record counts, so nobody is asked twice. A record that cannot be read asks again and says why.
- Not now, Esc and closing the window keep nothing and start nothing.
- "Also start Mantle when I sign in" is off. A refusal by Windows is said with its reason, and Mantle still starts.
- If Mantle's own window cannot be shown, a plain Windows box asks instead. Its default button is No.

## The setup

- One click, for this user, no administrator prompt, into `%LOCALAPPDATA%\Programs\Mantle`. People see "Mantle"; the program file stays `MantleNative.exe`.
- First of all it looks at Windows' Smart App Control, which can stop unsigned files. On: an update is refused before Mantle is closed (exit code 3, so that Mantle runs on), and a setup by hand asks whether to go on. A silent setup that is no update goes on.
- The new files are unpacked beside the old ones and the folders are then renamed. A full disk or a file in use leaves the old copy whole.
- A silent run starts nothing. Exit codes: 0 done, 2 stopped by NSIS, 3 refused and nothing replaced.
- After a refusal Mantle stays closed, because it was already asked to quit. The box says so.
- `%APPDATA%\mantle` is never touched, by the setup or by the uninstaller.
- The uninstaller refuses to run from a copied folder.
- The uninstaller takes Mantle Player out of Windows' Open with and Default apps lists, by the same rules as Undo in Settings, and only entries that start the copy being removed. A failure is said and stops nothing. An update keeps them.

### Over an installed Electron Mantle

Native takes its place: the Electron copy quits by its own road (`Mantle.exe --quit`), its own restore script runs, then its files go. The Start menu folder and the Apps entry are the same ones, so none stays behind. If its "Mantle" task was on and started that copy, the choice is carried over to native's task "Mantle Native". A task that starts another Mantle, such as a clone, is left alone.

**The key under Settings > Apps** is `6b253e02-56ab-5d06-b1b5-edd7544af494`, for this user (HKCU). It was worked out from electron-builder's public source at tag `electron-builder@26.18.0`, not read from any registry:
- `NsisTarget.ts` takes the UUID v5 of the appId (`com.owensilva.mantle`, `installer/electron-builder.yml`) in the namespace `50e065bc-3134-11e6-9bab-38c9862bdaf3`, unless a `guid` is set, and none is.
- `multiUser.nsh` writes `Software\<key>` and `Software\Microsoft\Windows\CurrentVersion\Uninstall\<key>`.
- A Core test works the number out again. That Windows lists one Mantle and not two is proven by the cloud run over the published Electron v0.1.1.

electron-builder also keeps a copy of its installer in `%LOCALAPPDATA%\mantle-updater\installer.exe` (`include/installer.nsh`, `NsisTarget.ts`, `appInfo.ts`, same tag).

## The version

`native/VERSION` is read by the program, the setup and the Apps entry; no other file types a number. A build that was given no version says it is a development build.

**The first native release needs a higher number than the public Electron release, 0.1.1.** Both live in the same repository. A lower or equal number would make native's update check offer the Electron installer as an "update". The file says 0.2.1.

## The cloud run

The run is `pwsh -NoProfile -File native/installer/ci-installer.ps1`, on a Windows runner with the .NET SDK and node. GitHub starts a workflow by hand only when it is on the default branch; until then a cloud run calls the script itself. Judge it by the last line, `INSTALLER-CI: ok` or `INSTALLER-CI: FAILED (step, reason)`. The logs are in `native/out/install-test` and again in `native/out/logs/install-test`.

As a workflow: GitHub > Actions > `native-installer` > Run workflow. The token can only read, so the run cannot touch a release, a draft or a tag. `Mantle-Setup.exe` is kept for 5 days as an artifact.

NSIS is 3.12, sha256 `3BC2B06253A7E4957111BE152AC6A536E0C7478A706E19DA814038DB5D706495`, checked before it runs. The sum comes from winget's public manifest for that file, not from a download made here. The Electron installer used in the test is v0.1.1, with the sum GitHub gives for it.

The file is unsigned. SmartScreen says "Windows protected your PC": More info, then Run anyway.

## Developer switches

Environment variables that Electron Mantle knows, and whether native reads them:

| name | native reads it | what it does |
|---|---|---|
| `MANTLE_BROWSER_DIR` | yes | where Quartz is |
| `MANTLE_NOTES_DIR` | yes | the notes folder of a test run |
| `LOOK_SYNC_DIR` | yes | the shared look's folder |
| `MANTLE_ELEVATE_DIR` | yes | the administrator helper's folder |
| `MANTLE_HELM_BADGE_FILE` | yes | the file with Helm's count |
| `MANTLE_UPDATE_TEST` | yes | with `--test` only: a file that names a pretend GitHub on 127.0.0.1 (updates.md) |
| `MANTLE_DEV_CONFIG` | no | native is not started from a clone's config file |
| `MANTLE_TEST_MIN_FREE_GB` | no | belongs to Electron's test runner |

## What the README leaves out on purpose

The README describes native Mantle and makes no promise about these. The Electron version's PERF.md does; its numbers are not native's.

- **Hidden windows and the CPU:** the last side-by-side run measured 0.63 to 0.65 % of one core for native in test mode, which includes a beat only test runs have. Electron's limit was 0.1 %. (PKG-046)
- **Handing over to Windows' own surface after 1 s:** built for Task Manager, Files, Settings, Project, the emoji panel and clipboard history, but not yet seen with real windows, and a late one says why in the log only. (PKG-048)
- **Opening times:** there is no gate like `tools/perf-budget.js`. `native/bench` measures memory, CPU and the first paint of the bar only. (PKG-040 to 043, 049, 050)

Two things the README does say:
- The administrator helper, if it was installed, stays after an uninstall, because removing it needs an administrator prompt. The uninstaller says so.
- Pictures for Spotify come from Spotify's own hosts. `MediaPics.Load` would load a picture from any web address; only the caller in `SpotifyApp.cs` sets that limit, so a new caller has to set its own.
