# Lane r17-desktop-show: the desktop layer's show after it went under the icons

Base: native/stage14 64b12d57. App and tests only; Core, the sidecar and the tools are unchanged.

## The bug
A live start logged `NullReferenceException at DesktopSurface.Show(String) + 0x68` from `UnderTheIconsAsync`. Show
checked only `_win == null`, then used `_win.AppWindow` (the show, then the position and size). Live, Show runs for the
first time from UnderTheIconsAsync, right after the sidecar's `desktop {hwnd}` made the window a child of Explorer's
desktop (SetParent + WS_CHILD), and that was the first AppWindow use after the attach; WinUI's Window.AppWindow can be
null for a reparented window. No --test run ever attaches, so CI never reached it. The ladder's Done discarded the task
(`_ = UnderTheIconsAsync(..)`), so the error reached only TaskScheduler.UnobservedTaskException (Program.cs) at a later
collection, and the app went on with the layer unshown in its own books (widgets asleep, no cover, no pane report).

## What changed
- Show, Hide, Shown, Report and the menu's test road no longer dereference `_win.AppWindow`: `AppWin()` (null-safe, says
  once when there is none) and `Where()` (the AppWindow's place for a top-level window, the window rect for a child).
  With no AppWindow the handle is shown (SW_SHOWNOACTIVATE) or hidden (SW_HIDE).
- StripFrame (it writes WS_POPUP) is skipped for a child window: it would have undone the attach's WS_CHILD at the
  first live show.
- `DeskShowGate.cs` (pure, linked into Mantle.Core.Tests): every window has a number; a try's answer that lands after
  its window closed, was given up on or was replaced is dropped (no Done, no retry, no give-up of the new window), and
  UnderTheIconsAsync shows only the window that try attached, checked again after a pending fit. Before, such a late
  answer showed the newer window, held hidden and not yet attached, over every app. Log: `a late show after ... was
  dropped: ...`, `a late answer to the try to put window N under the icons was dropped: ...`.
- The fire-and-forget roads are observed: UnderTheIconsAsync and the first try go through `DeskShowGate.Observe` (a
  failure is logged), and a try that throws counts as a refused try.

## Tests
`Mantle.Core.Tests/Features/Desktop/DeskShowGateTests.cs`: the race orders on Core's RemakeLadder (answer after the
window closed and was made again; a late refusal on the last try; a close or remake during the fit; Done twice; before
any window; after destroy), the handle road, Observe, and a source check that the members above never read
`_win.AppWindow`. No ui-stage check: a --test run never attaches, so the child-window state cannot be reached there.
