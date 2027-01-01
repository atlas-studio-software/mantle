**Mantle 0.2.1 fixes what turned up in the first days of 0.2.0.** There are no new features in it.

> **At your own risk.** Mantle takes over parts of the Windows shell (the taskbar, the Win key, Alt+Tab, notification banners, the desktop). Know how to get Windows back before you start it: see below.

## Already on 0.2.0?

You don't have to do anything. Mantle downloads 0.2.1 and installs it once nobody has used the PC for 2 minutes and, as far as it can tell, no game, call, recording or sound is on. To have it right away: Settings > About Mantle > **Update now**.

Is **Smart App Control** on in Windows (Windows Security > App & browser control)? Then 0.2.1 is not installed by itself and your Mantle stays as it is, because Windows could stop the new one from starting. You can still run `Mantle-Setup.exe` from below by hand: it asks first, and Windows can block it.

## Fixed

- **The Win key.** Over another app, the launcher could open and close again by itself, or open without the keyboard, so what you typed went to the app behind it. It now takes the keyboard as it opens and asks for it again if something else takes it. A click next to it still closes it.
- **Video wallpapers use less memory.** A video wallpaper that has stood still for a minute, for example because a window covers it, is let go and later goes on where it was. In our test with a 4K video, Mantle went from about 430 MB to about 90 MB.
- **A slow memory leak is gone.** Mantle's helper program kept a little memory every time it looked at the tray icons, so it grew for as long as the PC stayed on.
- **The Windows taskbar comes back as it was.** If Mantle's helper program had crashed and restarted, Windows' taskbar could stay on auto-hide after you quit Mantle.
- **Full height again after Windows Explorer restarts.** Windows' taskbar kept its strip of the screen then, so maximised windows stopped short of the bottom.
- **The tray menu does what you picked.** If Mantle's status changed while the menu was open, a click could do nothing, or run the row next to it.
- **A new song no longer makes the bar stutter** while its picture is loaded.
- **Less work while the PC is locked** or its screen is off: Mantle looks for new notifications every 2 seconds then, instead of ten times a second.
- **No update that Windows might not let start.** While Smart App Control is on in Windows, Mantle no longer installs an update by itself. Settings > About Mantle says so.

## New here, or still on 0.1.1?

1. Download `Mantle-Setup.exe` below and run it. You don't have to uninstall 0.1.1 first.
2. **The file is not code-signed.** Windows SmartScreen says "Windows protected your PC": choose **More info**, then **Run anyway**. If **Smart App Control** is on (Windows Security > App & browser control), Windows can block the file without offering that choice.
3. If 0.1.1 is there, the setup asks it to put Windows back and quit, checks that Windows is back, and then replaces it. If it can't confirm that, it replaces nothing and says why.

What changed between 0.1.1 and 0.2, what carries over and how to go back: see the [0.2.0 notes](https://github.com/atlas-studio-software/mantle/releases/tag/v0.2.0).

## Getting Windows back

- Press **Ctrl+Alt+Shift+Backspace**, or choose **Quit Mantle** in the tray menu.
- If the taskbar stays hidden: Start > All apps > Mantle > **Restore Windows taskbar**.
- Last resort: Ctrl+Shift+Esc, select Windows Explorer, Restart.

[README](https://github.com/atlas-studio-software/mantle#readme) · [Privacy](https://github.com/atlas-studio-software/mantle#privacy) · [Code signing policy](https://github.com/atlas-studio-software/mantle#code-signing-policy)
