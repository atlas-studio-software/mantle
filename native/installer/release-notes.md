**Mantle 0.2.0 is a new program.** Mantle is now a native Windows app, written in C# with WinUI 3. It no longer uses Electron. It has the same parts as 0.1.1: the bar, the launcher, the desktop, notifications, Task Manager, Files, Settings and the rest.

> **At your own risk.** Mantle takes over parts of the Windows shell (the taskbar, the Win key, Alt+Tab, notification banners, the desktop). Know how to get Windows back before you start it: see below.

## Update from 0.1.1

1. Download `Mantle-Setup.exe` below and run it. You don't have to uninstall 0.1.1 first.
2. **The file is not code-signed.** Windows SmartScreen says "Windows protected your PC": choose **More info**, then **Run anyway**.
3. The setup asks the old Mantle to put Windows back and quit, checks that Windows is back, and then replaces it. If it can't confirm that, it replaces nothing and says why.

If 0.1.1 started when you signed in, 0.2.0 does too. Mantle doesn't ask its first-start question again if you already said yes to it.

**Running Mantle from a `git clone`?** `npm run live` in a clone still starts the older Electron version. For the new one, run `npm run autostart:remove` and `npm run quit` in the clone, then run the setup. The new Mantle does not update a clone.

## What carries over

Your notes, wallpapers, theme, feature switches and settings, pinned clipboard items, Google Calendar sign-in, saved ping tests, and Task Manager's app history.

## What starts afresh

- Desktop widgets show again. If you had switched them off, switch them off once more.
- Task Manager's columns, sorting and graph choices.
- Whatever a web wallpaper saved for itself, such as a score. The settings you made in the Wallpapers window stay.
- Clipboard items you didn't pin. They are only ever kept in memory.

## What works differently

- **Game mode is new.** It knows games from a list you can add to, and for each game you can choose a power mode. It changes nothing until you choose. It no longer slows other apps, frees memory, lifts Energy saver or closes Spotify when a game starts.
- **Updates install by themselves.** Mantle downloads a new version and installs it while you're away from the PC, never during a game, a call or a recording, or while something is playing sound. It checks the file against the size and SHA-256 that GitHub lists for the release, and it downloads nothing on a metered connection. If the new version doesn't start, the old one is put back. **Update now** installs it right away, and **Install updates by itself** in Settings > About Mantle turns this off. Only a Mantle that `Mantle-Setup.exe` installed updates itself.

## Getting Windows back

- Press **Ctrl+Alt+Shift+Backspace**, or choose **Quit Mantle** in the tray menu.
- If the taskbar stays hidden: Start > All apps > Mantle > **Restore Windows taskbar**.
- Last resort: Ctrl+Shift+Esc, select Windows Explorer, Restart.

## Going back to 0.1.1

Uninstall Mantle in Settings > Apps > Installed apps, then run [0.1.1's `Mantle-Setup.exe`](https://github.com/atlas-studio-software/mantle/releases/tag/v0.1.1). Uninstalling keeps your settings in `%APPDATA%\mantle`. Mantle 0.1.1 will tell you that 0.2.0 is out; choose **Later**, or switch off **Check for Mantle updates**.

[README](https://github.com/atlas-studio-software/mantle#readme) · [Privacy](https://github.com/atlas-studio-software/mantle#privacy) · [Code signing policy](https://github.com/atlas-studio-software/mantle#code-signing-policy)
