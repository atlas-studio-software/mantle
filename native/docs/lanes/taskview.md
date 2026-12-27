# Lane n-taskview: Win+Tab (Task View)

Rows: docs/parity/launch.md TV-001..134. The rules are Electron's; the look and the pictures are native Alt+Tab's.

## The shape

- `Mantle.Core/Features/TaskView/`: no window and no Win32. `TaskViewList` reads the sidecar's list, `TaskViewPage` is
  everything the page knows and does (choice, filter, desktops, drag, name box, words), `TaskViewLayout` places tiles,
  `TaskViewGuards` refuses what a session never listed, `TaskViewRules` has the time limits and decisions,
  `TaskViewFeature` owns Win+Tab and one numbered session.
- `Mantle.App/Surfaces/TaskView/`: `TaskViewOverlay` is the seam to the feature, `TaskViewSurface` the window,
  `TaskViewSurface.Page` the drawing, `TaskViewScript` the made-up list of a UI test. Wired in `App.xaml.cs` under
  "Task View wiring".

## What to know before changing it

- Win+Tab always opens something. If the window cannot be made or opened in time, Windows' own Task View opens, and the
  key goes back to Windows for a minute.
- The window is made at the first Win+Tab, kept parked three minutes, then dropped with its list. "Keep ready" keeps it.
  Nothing is read or captured while it is closed.
- Order of an opening: draw while parked and see-through, take the keyboard, wait for two drawn frames (450 ms from the
  press at most), raise, fade in, and only then ask for the pictures. Of a close: pictures first, then the keyboard, then
  the motion, parked at 400 ms at the latest. The motion is the Levitate lift, in the Electron look the hinge (motion.md).
- Every open and close has a round number; an old motion or an old answer loses to a new one.
- Closing a window is the sidecar's polite close. The list is read again at 350 ms and 1.6 s; still there means the app
  is asking something, and the page says so.
- Titles are drawn and never logged.

## Tests

- `Mantle.Core.Tests/Features/TaskView`: the four classes, on fakes.
- `Mantle.UiTests/TaskView/TaskViewSurfaceTests.cs`: the real window with a made-up list (`lab`, only in a visible test
  run). It never reaches a real desktop or closes a window. `It_opens_inside_the_time_Electron_allows` prints
  `TASKVIEW-SPEED` lines.

## Not covered

- Opening Windows' own Task View (the shell folder in `App.xaml.cs`) has never been run.
- Two displays, a display change while open, and a real desktop switch need a real PC.
- Turning Keep ready on or off counts from the next opening or closing.
