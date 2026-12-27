# Lane notes: the timer's done pop-up and the notes pad's gaps (native/timer-notes-1226)

Rows: TIMER-001..081, NOTE-001..102, NOTE-900..905 (docs/parity/apps.md). NOTE-906..911 belong to another lane.
Built and unit-tested. The UI tests are written and built, never run.

## The done pop-up

- It is one of Mantle's own banners (`OwnBanners`, `ToastsFeature`, `ToastsSurface`), marked `Alarm`: up to four
  buttons, a two-minute life with a bar, Esc from any app, no X. An alarm is not held for Do not disturb and shows
  with the banners feature switched off. A game still holds it (TimerEngine).
- The chime (`TimerChime` makes the wave, `TimerSound` plays it) starts only once the card is really on the screen.
  A card that is not drawn in 5 s (30 s while Mantle starts) is taken back, one beep sounds and the top bar says so.
- Wiring: App.xaml.cs, "timer pop-up wiring". This closes the open items on the pop-up, the wake, the game state and
  the three-button limit in r10-timer.md.

## The notes pad

- `NotesCarets` keeps the caret, selection and scroll per note. A file read again forgets them all.
- Every reading of the file has a generation. Text typed over an older one is refused and the pad says so, so words
  can never land in another note.
- deleted.md that is a hard link is refused, as in Electron (`NotesStore.HasOtherNames`).
- `SurfaceHung` has no caller: the pad lives on the app's own UI thread.

## Left

- NOTE-032: the hairline (native design: 24 DIP fades) that says more tabs are hidden.
- The UI tests need a first run: Mantle.UiTests.Timer, Mantle.UiTests.Notes, Mantle.UiTests.Toasts, CrashProbeTests.
- By ear and eye: the chime, the life bar, both themes, reduced motion.
- TOP-160..174 (docs/parity/shell.md) mirror TIMER-002..027 and still say todo.
