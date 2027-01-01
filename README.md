# Mantle

A shell layer for Windows 11. Mantle draws its own bar, launcher, desktop, notifications and
system pop-ups. Windows' own Explorer keeps running underneath, so you can put Windows back at any
time.

Mantle is a native Windows app, written in C# with WinUI 3. Versions up to 0.1.1 were built on
Electron: see [The older Electron version](#the-older-electron-version).

![Mantle's desktop: a menu bar with PC stats along the top, a clock and a system card, and the bar along the bottom, over a night photo of a lake between mountains](docs/desktop.jpg)

*Mantle on a test PC, with one of the wallpapers that come with it.*

> **At your own risk.** Mantle takes over parts of the Windows shell: the taskbar, the Win key and
> other shortcuts, Alt+Tab, notification banners and the desktop. Read
> [If the Windows taskbar disappears](#if-the-windows-taskbar-disappears) before you start it for the
> first time, and keep it to hand.

## Download

**[Mantle-Setup.exe](https://github.com/atlas-studio-software/mantle/releases/latest/download/Mantle-Setup.exe)**
from the [Releases](https://github.com/atlas-studio-software/mantle/releases) page.

The file is **not code-signed**. Windows SmartScreen says *Windows protected your PC*. If you trust
the download, choose **More info**, then **Run anyway**. The
[code signing policy](#code-signing-policy) says what is planned.

## If the Windows taskbar disappears

Try these in order:

1. Press **Ctrl+Alt+Shift+Backspace**. Mantle puts Windows back and quits.
2. Open **Start > All apps > Mantle > Restore Windows taskbar**. This runs a script that does not
   need Mantle to be running or working.
3. Press **Ctrl+Shift+Esc**, select **Windows Explorer**, and choose **Restart**.

## Getting Windows back

You can stop using Mantle at any moment:

- **Ctrl+Alt+Shift+Backspace** puts Windows back and quits Mantle.
- **Quit Mantle** in the tray menu does the same.
- **Put Windows back (keep Mantle open)** in the tray menu gives you Windows' own taskbar back and
  leaves Mantle running, paused.
- **Restore Windows taskbar** in the Start menu works without Mantle.

What makes this possible:

- Mantle never replaces `explorer.exe`. It turns on the taskbar's own auto-hide setting, keeps the
  taskbar out of sight while Mantle runs, and registers its bar with Windows as an app bar.
- The state Windows was in is written to a file before Mantle changes it. The restore script reads
  that file.
- If Mantle crashes, it starts itself again, at most 3 times in 10 minutes. After that it stays
  closed.

## Requirements

- **Windows 11.** Windows 10 is not supported.
- Nothing else for the normal install. The setup brings what Mantle needs.
- Optional: the Spotify desktop app, for the Spotify controls on the bar.
- Optional: a Google Cloud project of your own, for [Google Calendar](#google-calendar).

## Install

1. Run `Mantle-Setup.exe`. It installs for your Windows user only, without an administrator prompt,
   into `%LOCALAPPDATA%\Programs\Mantle`. It adds **Mantle** and **Restore Windows taskbar** to
   Start > All apps > Mantle.
2. The first time Mantle starts, it asks before it changes anything. The window says what Mantle
   changes and how to get Windows back. **Not now** changes nothing.
3. **Also start Mantle when I sign in** is off unless you tick it.

### Updating

Mantle looks for a new version and installs it by itself. You can switch off the installing, or all of it.

- **Looking.** Two minutes after it starts, and then every 6 hours, Mantle asks GitHub for its latest
  release. It waits while a game or something full screen is on.
- **Downloading.** It downloads the new `Mantle-Setup.exe` in the background, but not during a game or
  on a metered connection. It keeps the file only if its size and SHA-256 are the ones GitHub gives
  for it.
- **Installing.** It waits until nobody has used the PC for 2 minutes. As far as it can tell, it also
  does not start while a game or something full screen is on, the screen is being recorded, the
  camera or the microphone is in use, sound is playing, a timer is about to end, the screen is
  locked or off, or the battery is low. Then the installer asks Mantle to put Windows back and quit,
  checks that Windows is back, replaces the files and starts Mantle again. Your settings stay.
- **If the new version does not start** within about 3 minutes, the installer puts the old one back
  and starts it. Mantle does not try that version by itself again.

Only a copy that `Mantle-Setup.exe` installed does this. Any other copy only tells you that a new
version is out.

To switch it off:

- **Only the installing:** switch off **Install updates by itself** in Mantle Settings > About Mantle >
  Updates. Mantle then shows a banner when a new version is out, and downloads nothing until you ask.
  The banner offers the download, the release page, and **Later**, which hides it for 24 hours. The
  tray menu keeps an *Update Mantle to vX…* row.
- **All of it:** switch off **Check for Mantle updates** in the tray menu under Features. It is the same
  switch as **Look for new versions by itself** in Mantle Settings.

To update by hand, run the new `Mantle-Setup.exe`. It puts Windows back first in the same way. If it
cannot confirm that Windows is back, it replaces nothing and says why.

### Uninstall

Use Settings > Apps > Installed apps > Mantle. The uninstaller asks Mantle to put Windows back and
quit, and removes nothing until Windows is confirmed back.

Two things stay on your PC:

- **Your settings and data** in `%APPDATA%\mantle`. Delete that folder if you don't want them.
- **The administrator helper**, but only if you installed it from Mantle. Removing it needs an
  administrator prompt. The uninstaller says so when it finds it.

## What it does

Most parts have their own switch in the tray menu under **Features** and in Mantle Settings.

**The bar and the desktop**

- **Bar:** your pinned and running apps, the notification area, volume, network and battery.
- **Jump lists:** right-click an app on the bar.
- **Quick settings:** Wi-Fi, Bluetooth, brightness, volume, power mode, game mode and more.
- **Top menu bar:** PC stats, a timer and stopwatch, and a ping readout. The ping goes to the
  internet: see [Privacy](#privacy).
- **Downloads shelf** on the bar.
- **Desktop:** widgets, and a right-click menu. Shift+right-click opens Windows' own.
- **Wallpapers:** pictures, videos and web wallpapers.
- **Hot corners.**

**Finding and opening things**

- **Launcher:** press the Win key or Alt+Space.
- **Search** (Win+S), **Run** (Win+R) and **Quick links** (Win+X).
- **Mantle Files** (Win+E): a file manager.
- **Mantle Player:** plays music and video files.

![The launcher with "power" typed in: settings, apps and Shut down in one list](docs/launcher.jpg)

**Windows**

- **Alt+Tab switcher** and **Task View** (Win+Tab).
- **Snapping** (Win+arrows, Win+Z), and saved **window layouts**.
- **Keep a window on top** (Win+Ctrl+T).
- **Project** to another display (Win+P).

**Tools**

- **Screenshots** (Win+Shift+S, PrintScreen), with text recognition.
- **Screen recording** and **clips** (Win+G).
- **Clipboard history** (Win+V) and an **emoji picker** (Win+.).
- **Quick notes** (Win+Alt+N).
- **Task Manager**, with limits per app and a way to free memory before a game.
- **Game mode.**

![Mantle's Task Manager on its Performance page, with the CPU graph](docs/task-manager.jpg)

**Notifications and system pop-ups**

- **Notifications** in Mantle's style, with a notification panel.
- **Volume and brightness pop-up.**
- **Google Calendar** in the clock's calendar, read only.
- **Spotify:** the queue on the now-playing card, and auto-pause when something else plays.
- **Blur the screen when I look away:** uses the camera and is off by default. See
  [the camera](#the-camera).

### Windows settings Mantle changes

Besides the taskbar, one feature is on from the start and changes two Windows settings for your user
only: **Turn off Windows pieces Mantle replaces (saves memory)**. It stops Windows from loading its
Widgets board at sign-in, and turns off the pictures and trending searches in Windows' search. You
can switch off either one, or the whole feature, in Mantle. Mantle puts both back when it quits or
when you switch the feature off. When you sign out or shut down, it leaves them as they are, so that
the next sign-in saves the memory.

## Settings

Press **Win+I** for Mantle Settings, or choose it in the tray menu. Mantle has a light and a dark
look and can follow Windows. Settings are kept in `%APPDATA%\mantle`.

### Google Calendar

Mantle can show your calendar in the clock's calendar. It only reads. It ships without a Google
client ID, so you make your own:

1. In Google Cloud Console, create a project and enable the **Google Calendar API**.
2. Set up the OAuth consent screen with the scope
   `https://www.googleapis.com/auth/calendar.readonly`.
3. Create an OAuth client of type **Desktop app** and download its JSON file.
4. In Mantle Settings, under Google Calendar, choose that file and sign in. The sign-in opens in
   your browser.

While the consent screen is in **Testing** mode, only the test users you list can sign in, and Google
ends the sign-in after 7 days.

### Spotify

The Spotify controls use the Spotify desktop app through its local debugging port and Spotify's own
internal web API. That is unofficial and can break when Spotify updates. Mantle is not affiliated
with Spotify, Google or Microsoft.

For auto-pause, Mantle listens on `127.0.0.1` (one of the ports 8787 to 8790), so that other apps on
your PC can say when they play something. Other computers can't reach it.

## The tray menu

Click Mantle's icon in the notification area:

- The first row says how Mantle is doing, with the reason when something needs a look.
- **Open launcher** (Alt+Space), **Open Mantle Settings** (Win+I), **Wallpapers…**
- **Features:** a switch for every feature.
- **Copy diagnostic report:** puts a text on the clipboard that you can paste into an issue. Read it
  before you post it.
- **Restart Mantle**, **Put Windows back (keep Mantle open)** and **Quit Mantle**
  (Ctrl+Alt+Shift+Backspace).

Two more rows show only when they are needed: **Reconnect Mantle to Windows** and **Update Mantle**.

## When something fails

Mantle is built to say when something does not work, and why. A feature that cannot run shows its
reason in Mantle Settings, and the tray menu's first row counts what needs a look. If you see
something fail without a reason, please open an issue.

## Privacy

Mantle has no servers of its own, no account, and no analytics, telemetry, advertising or crash
reporting. It does connect to other companies' servers, and the first two items below happen
**without you asking**.

### On its own, with the default settings

- **The ping readout in the top bar: Amazon Web Services and Akamai (Linode).** The readout is an
  estimate of your ping to VALORANT's servers in the United States. Mantle does not contact those. It
  asks other public servers that stand in for them. While the top bar shows its stats, it contacts one
  server every 2 seconds. It compares all of them at the start, every 10 minutes, and more often when
  they don't answer. The servers are `dynamodb.us-east-1.amazonaws.com`, `dynamodb.us-west-1.amazonaws.com`,
  `dynamodb.us-west-2.amazonaws.com`, `speedtest.atlanta.linode.com`, `speedtest.chicago.linode.com`
  and `speedtest.dallas.linode.com`. It sends a ping, or opens a connection to port 443 and closes
  it at once. It sends nothing about you, but the servers see your IP address. To stop it, switch off
  **Top menu bar** in the tray menu under Features.
  [AWS privacy notice](https://aws.amazon.com/privacy/),
  [Akamai privacy statement](https://www.akamai.com/legal/privacy-statement).
- **Updates: GitHub.** Two minutes after it starts, and then every 6 hours, Mantle asks
  `api.github.com` for its latest release. When there is a newer one, a Mantle that
  `Mantle-Setup.exe` installed downloads the new installer from `github.com`, which passes it on to
  GitHub's download servers (their names end in `.githubusercontent.com`). GitHub sees your IP
  address and the name `mantle-updater`. Mantle sends no account and no cookies. To stop only the
  downloads, switch off **Install updates by itself** in Mantle Settings > About Mantle > Updates. To
  stop all of it, switch off **Check for Mantle updates** in the tray menu under Features.
  [GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

### Only when you use the feature

- **Web wallpapers.** A web wallpaper you add is a web page. It may load things from the internet
  while it shows, from servers its maker chose. Mantle refuses it the camera, the microphone, your
  location, downloads and pictures of your screen. Only add web wallpapers you trust.
- **Google Calendar.** After you sign in: `accounts.google.com`, `oauth2.googleapis.com` and
  `www.googleapis.com`. Mantle asks for your events every 10 minutes, and can only read them. **Sign
  out** deletes the sign-in and the copy of your events from your PC and asks Google to end Mantle's
  access.
  [Google's privacy policy](https://policies.google.com/privacy).
- **Spotify pictures.** While the now-playing card is open and Spotify is running, album and artist
  pictures load from Spotify's picture servers (`*.scdn.co`, `*.spotifycdn.com`).
  [Spotify's privacy policy](https://www.spotify.com/legal/privacy-policy/).
- **The ping test**, when you run it from the ping menu: `speed.cloudflare.com`, the ping servers
  above and other Linode speed test servers, and your own router.
  [Cloudflare's privacy policy](https://www.cloudflare.com/privacypolicy/).
- **Windows Update.** **Check for updates** in Mantle Settings has Windows ask Microsoft for updates.
- **Searching the web.** The launcher's web search opens Google in your browser. Task Manager's
  *Search online* opens Bing in your browser.

Mantle shows web wallpapers with Microsoft's WebView2, a part of Windows 11. What WebView2 sends to
Microsoft by itself is up to Microsoft.

### What Mantle keeps on your PC

These are in `%APPDATA%\mantle`. Mantle sends none of them anywhere, except the Google sign-in, which
goes to Google:

- your settings, wallpapers, and the list and covers of Mantle Player
- the clipboard entries you **pin**, encrypted for your Windows user. The rest of the clipboard
  history is kept in memory only
- Google Calendar: the client file, the sign-in and a copy of your events
- Task Manager's history of what each app used
- the history of Power use and, if you turn it on, Screen time: see
  [Screen time and power use](#screen-time-and-power-use)
- results of ping tests, small preview pictures of files and clips, and which notifications you have
  seen
- log files and a note about the last crash

Quick notes are plain files in `Documents\Mantle Notes`. Screenshots you save go to
`Pictures\Screenshots`; screen recordings and clips go to `Videos\Captures`. If you moved those
folders in Windows or chose another one in Mantle Settings, they go there.

Mantle, [Helm](https://github.com/atlas-studio-software/helm) and
[Quartz](https://github.com/atlas-studio-software/quartz) share their look through files in
`%APPDATA%\look-sync`. With **Sync look with Helm and Quartz** on, Mantle writes the theme and
look there. It also saves a picture of the wallpaper there each time that changes, and keeps the last
three.

### Screen time and power use

Both came with the version after 0.2.1. **Screen time is off until you turn it on. Power use is on.**
Turn Screen time on or off in Mantle Settings under **Screen time**. The switch for Power use is **Power
use in quick settings**, in Mantle Settings under **Mantle**, in the card **Power use and screen time**.
The switch at the top of that card, which is also in the tray menu under **Features**, stops both.

**Screen time** records how long each app is in front. Until you turn it on, nothing is recorded.

- **What is kept.** For each app: its program's file name (`code.exe`), the name written in that file
  ("Visual Studio Code"), its icon, and the seconds it was in front each day. For each day also the
  seconds per hour, of all apps together. Never the folder a program is in (that could include your
  Windows user name) and never a window title. Two programs with the same file name share one row.
- **What doesn't count.** Time while the PC is locked or asleep, or while you are away: no key or mouse
  move for 5 minutes (you can change that), unless a video keeps the screen on.
- **Where.** In one file on this PC: `%APPDATA%\mantle\usage\screentime.json`. If that file is damaged,
  Mantle keeps it beside the new one as `screentime.json.bad`.
- **How long.** 30 days, today included. Older days are deleted when Mantle starts and every 24 hours
  while it runs, also with Screen time switched off. A damaged copy is deleted the same way, 30 days
  after it was last written.
- **Off and Clear history.** Switching it off stops recording at once and keeps the screen time already
  recorded. **Clear history** deletes that at once: the file, its leftover copies, and the copy in
  memory. If Screen time is on, it then starts again from nothing.

**Power use** (in quick settings) stores one reading about every 5 minutes while the PC is awake, in
`%APPDATA%\mantle\usage\power-<date>.jsonl`. It keeps today and the two days before; older files are
deleted the same way as above.

- **While Screen time is off**, a reading holds **totals only**: the time, the power of the whole PC (on
  battery), the processor and the graphics, whether the PC was plugged in, and the battery's
  percentage. No app name and no program file name is written. The **Now** tab shows which apps are
  using power; that is worked out in memory and not written to disk. **Today** and **Last 24 h** show
  the apps of that time as one row, "Apps and Windows", and say "Per-app history is kept only while
  Screen time is on".
- **While Screen time is on**, a reading also holds an estimate for up to 10 apps and Windows: the
  program's file name, its name, its power and its share of the processor. No folders and no window
  titles. These go after the same 3 days.
- **Switching Screen time off** also deletes the per-app rows already stored, at once; the totals stay.
- **Clear power history** (under Today and Last 24 h; it asks first) deletes every power file at once,
  with any leftover copy, and the readings in memory.
- **Switching Power use in quick settings off** stops measuring and deletes every power file the same
  way. The switch for the whole feature only stops it: what is stored stays until its days are over.
- A damaged line in a power file is deleted, not kept aside, because it could name apps.
- Power history from an older Mantle that named apps without asking loses those names and keeps its
  totals when Mantle starts.

For both:

- **Nothing leaves your PC.** Nothing of this is sent anywhere, and Mantle does not hand it to Helm or
  Quartz. It is Mantle's own record: it does not read Windows' own app usage database.
- **The log.** Neither feature writes an app's name, a program's file name or its folder to Mantle's log.
- **Uninstalling keeps it.** The uninstaller leaves `%APPDATA%\mantle` in place; delete
  `%APPDATA%\mantle\usage` yourself to remove this history.
- If a file can't be deleted, for example because another program holds it, Mantle says so. It tries
  again later by itself, except after **Clear power history**: then it asks you to try again.

### The camera

Mantle uses the camera for one feature, **Blur the screen when I look away**. It is off until you
switch it on. It asks for video only, never sound. The pictures are looked at on your PC: none is
saved, and none is sent anywhere.

### The microphone

The microphone is used only for sound in screen recordings, where it is off until you turn it on; in
clips, where it follows Windows' own capture setting; and in the microphone test in Mantle Settings
under Sound.

## The older Electron version

Mantle 0.1.1 and older were built on Electron. That code is still in this repository (`main.js`,
`lib/`, `ui/`, `sidecar/`), but it gets no new features. The release page still has the
[0.1.1 setup](https://github.com/atlas-studio-software/mantle/releases/tag/v0.1.1).

To run it from a clone you need Git, Node.js 24 and the .NET Framework that comes with Windows:

```
git clone https://github.com/atlas-studio-software/mantle.git
cd mantle
npm install
npm run build:sidecar
npm test                  # test mode: ordinary windows, Windows untouched
npm run live              # the real thing
npm run quit              # put Windows back and quit
npm run restore           # put Windows back when Mantle is not running
```

To go back to 0.1.1 from the native version: uninstall Mantle, then run 0.1.1's `Mantle-Setup.exe`.

## Build from source

| path | what |
| --- | --- |
| `native/src/Mantle.App/` | the WinUI 3 app, `MantleNative.exe` |
| `native/src/Mantle.Core/` | everything without a window: features, settings, safety rules |
| `native/src/Mantle.Sidecar/` | the helper process that makes many of the calls into Windows |
| `native/tests/` | unit tests, helper tests and tests of the real app |
| `native/installer/` | the setup, the uninstaller and their test |
| `native/docs/` | how each part works |
| `main.js`, `lib/`, `ui/`, `tools/`, `installer/` | the older Electron version |
| `sidecar/` | the helper's source, shared by both versions |

You need Windows 11, the .NET SDK named in `native/global.json`, and PowerShell 7. The commands, and
how the same build runs on a GitHub runner, are in [`native/README.md`](native/README.md).

A copy you built yourself does nothing when you start it plainly. It wants to be told what to do:

- `MantleNative.exe --test --profile-name=<name>` runs without touching Windows. Its windows are
  invisible; it is meant for automatic tests.
- `MantleNative.exe --live` is the real thing.
- `MantleNative.exe --quit` asks a running Mantle to put Windows back and quit.

## Code signing policy

**Status: not signed yet.** Mantle plans to use SignPath Foundation, which has not approved this
project, so no Mantle release is signed today. That is why SmartScreen warns. If the project is
approved, the Windows installer `Mantle-Setup.exe` on the
[Releases](https://github.com/atlas-studio-software/mantle/releases) page will be signed, and only from
then on, for those signed releases, this applies:

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)

- **What is signed:** `Mantle-Setup.exe` only, built from this repository's `master` branch by
  [`.github/workflows/native-installer.yml`](.github/workflows/native-installer.yml) on GitHub-hosted
  runners. Nothing built on a personal machine is signed. The files inside the installer are not signed
  one by one.
- **Committers and reviewers:** [@Owen-Silva](https://github.com/Owen-Silva) (the only committer; pull
  requests are not accepted right now, see [Contributing](#contributing)).
- **Approvers:** [@Owen-Silva](https://github.com/Owen-Silva). Every signing request is approved by hand in
  SignPath before anything is signed.
- **Privacy:** see [Privacy](#privacy) for every connection Mantle makes.

## Licence

Mantle is free software under the **GNU General Public License v3.0** (`LICENSE`).

Not covered by the GPL: the wallpaper photos in `assets/backgrounds/` are under the Unsplash
License (`assets/backgrounds/CREDITS.md`), and the emoji data is built from Unicode data under the
Unicode License v3 (`ui/emoji/DATA-LICENSE.txt`). See `CREDITS.md`.

## Contributing

Issues welcome; pull requests are not accepted right now.
