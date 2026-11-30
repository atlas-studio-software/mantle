# Lane r3b-notes: the quick notes pad (NOTE-001), the Core half

Branch `native/r3b-notes`, off `native/r19-switch` 2fd76ee5. Round 3b of the round-3 plan (EM t_d688cc, CEO t_7bc234):
FUNCTION is ported from Electron master 6f5735bb `lib/features/notes.js`, never its look. No screen is drawn.

## Already Core-done before this round (lane r10-notes fa0ba942, r11-notes-gate)

`NotesFeature` (`[Feature("notes")]`, in the catalog):
- the commands `notes.toggle` / `open` / `close` / `new` / `state`, Win+Alt+N, and the blur grace
- the pad model `NotesPad` on the existing store `NotesStore` / `NotesFormat`
- autosave (400 ms, 3 s burst, 5 s retry), the rest carry, the rescue copy, and saving through the ONE write gate

It stays unhealthy with `NotesFeature.NoSurface` until the app hands `Host.Surface = true`. Then:
- `Open` stops refusing, so the top bar's notes button is un-refused by the same flag; nothing else needs flipping.
- The strip note (`NotesRefusalNote`, TOP-174) only shows on a refusal, so it goes quiet by itself.

## What this round adds (Core, no screen)

- `NotesPadPlace.cs` (pure, NOTE-017): the pad window's place on the primary display (notes.js place(): right edge at the icon's x, else 8 in from the right; 4 inside the edges; top = display top + 28 + 2; window = pad 380x340 + 16 a side + 24 below). It rounds a half up, as JS Math.round does, including below zero. Park = -32000.
- `NotesFeature`:
  - NOTE-019, idle drop: a close arms a 10 min wait (`IdleMs`); at the end the window is dropped through `Host.DropPad`, unless the notes are still unsaved: then it is kept, logged, and the wait starts again. An open cancels the wait.
  - NOTE-021, `SurfaceBroke(why)`: health false "<why>; it is made again on the next open", the pad closed; the next open is healthy again. `better:` native keeps the text in Core, so a broken window loses nothing (Electron: "notes typed since the last save may be lost").
  - NOTE-022, `SurfaceHung(bool)`: health false "the notes pad stopped responding", said once, back to healthy when it answers.
  - `notes.state` `windowUp` is now true from an open until a drop or a break (it was always false).
- Tests: 4 facts added to `NotesFeatureTests.cs` (same class: the feature's module scope is static, so they must not run in parallel with it) and 5 facts in the new `NotesPadPlaceTests.cs`. Written, not run.

## Waiting on the Product Designer's spec (the screen)

The pad window itself and everything drawn:
- NOTE-005/006 Esc
- NOTE-008 Alt+F4
- NOTE-015/016 the window kind and its z-order, raised on every open
- NOTE-018 the focus hand-over
- NOTE-023 the entrance
- the tabs' keys and looks (NOTE-027..)
- `Blurred(closes)` / `Edit` / `Activated` / `DeleteNote` wiring

NOTE-009 (the refocus target read from the foreground window when the top bar sends none) needs the sidecar's `foreground` read on the surface side.

## Resolve table, commit 1

Usings: `System` (BCL); test files add `Mantle.Core.Data` (SafeFile, WriteGate), `Mantle.Core.Features.Notes`, `Xunit` (already in NotesFeatureTests.cs). XAML keys: none.

| Used | Where it is defined |
|---|---|
| NotesFeature.Host (+ DropPad), Healthy, IdleMs, HungWords, BrokeTail | src/Mantle.Core/Features/Notes/NotesFeature.cs:45, :38, :51, :53, :56 |
| NotesFeature.ArmIdle / IdleDrop / SurfaceBroke / SurfaceHung | NotesFeature.cs:241 / :248 / :263 / :279 |
| NotesFeature.Flush / Scrub / Pad / IsOpen / windowUp | NotesFeature.cs:338 / :425 / :104 / :105 / :410 |
| HostClock.Later | src/Mantle.Core/Features/HostClock.cs:42 |
| IFeatureContext.Health / Log | src/Mantle.Core/Features/IFeature.cs:138 / :120 |
| NotesPad.Dirty / Notes / Active / Edit, PadNote.Id / Text | src/Mantle.Core/Features/Notes/NotesPad.cs:34 / :27 / :43 / :60, :11 / :12 |
| WriteGate.Never / Scratch, SafeFile(WriteGate) (tests) | src/Mantle.Core/Data/WriteGate.cs:95 / :92, src/Mantle.Core/Data/SafeFile.cs:19 |
| Rig.Logged / Lines, TestHub.Piece, ManualTime.AdvanceMs (tests) | tests/Mantle.Core.Tests/Features/HostTestKit.cs:288 / :261, :201, :61 |
| FeaturePiece.Ok / Reason (tests) | src/Mantle.Core/State/ShellState.cs:100 |
| PadRect, NotesPadPlace (new) | src/Mantle.Core/Features/Notes/NotesPadPlace.cs |

`PadRect` is new in `Mantle.Core.Features.Notes`: no other type of that name in native/ (searched). Not `DipRect`: Corners (CornerRules.cs:22) and Clipboard (ClipModel.cs:37) each declare one, and a file with both usings would be ambiguous.
