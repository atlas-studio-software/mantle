# The unfold and the maximize fold (lanes n-unfold, n-unfold-draw)

The screen opens from black at unlock and wake, the look-away cover folds it out of focus and back, and a window's maximize
folds. The drawing's look is approved: change how it is made, not what it looks like.

## What is there
- `Mantle.Core/Features/MaxFold`: the feature over the sidecar's `maxfold.*`. Whole.
- `Mantle.Core/Features/Unfold`: no WinUI in it.
  - `UnfoldFeature`: when to arm, play, end; one line in the log per play. `UnfoldStage`: the orders to every window, each
    with an answer or a deadline.
  - `UnfoldFuse`: the last resort. Its own thread hides a window past its time, with the feature, the window thread or
    the sidecar dead. Whoever shows a window sets it first.
  - `ScreenCamera`, `ScreenPicture`: the picture under the window. In memory for one play, then wiped. Never saved,
    logged or sent. `ScreenCover`: covers the screen for another feature and reveals it, with the unfold off too.
  - `UnfoldTokens`: every time, blur and dimming. `UnfoldMotion`, `UnfoldBlur`: the look as plain numbers.
- `Mantle.App/Features/Unfold`: `UnfoldWindows` (one per display: hidden, click-through, never focused, on top),
  `UnfoldSystem` (what Windows says), `GpuDrawing`, `UnfoldGpu`, `FadeDrawing`, `UnfoldScript` (visible test runs only).

## How it is drawn
- `GpuDrawing` takes the stage's orders on the window's thread. A new order cuts the one before; each answers by itself.
- `UnfoldPainter` is one thread per play: picture in, first frame drawn, then the clock starts, so preparing costs no frames.
  `UnfoldBeat` finds the display's beat and spaces the moments evenly; `UnfoldPace` counts what was dropped.
- `UnfoldGpu` is Direct3D 11 by hand, no package. The picture is blurred once into 12 steps, each pixel mixes three. Light,
  dimming and blur are the formulas of `UnfoldMotion`: change both or `UnfoldGpuTests` fails.
- It falls back in order: the card, the processor with the same look (half size above 2.4 million pixels), the black fading
  out. Each step gives its reason in words; `unfold.status` keeps it and the next play asks the card again.
- The processor times two frames first. `UnfoldStride` keeps each frame for 1 to 4 refreshes, so it moves evenly and ends
  at the same moment, and goes a step slower if the beat turns uneven.
- The device lives for one play. `UnfoldGpuTests` draw off screen in memory; only they can read a frame back or write one.
- On demand: MANTLE_UNFOLD_BENCH=1 (times), MANTLE_UNFOLD_MEMORY=1 (12 plays a size), MANTLE_UNFOLD_FRAMES=folder (pictures).
- The shared motion of the launcher and Task View (UNF-100 to 104) is in motion.md.

## Owed
- `Mantle.UiTests/Unfold/UnfoldWindowTests` (8 tests): never run; needs the cloud, where the processor stands in for the card.
- Live, on a real lock: black before the lock screen goes, the desktop and not the lock screen in the picture, two
  displays with two scales, over the bar, sleep and lid, dropped frames alone and under load (UNF-043, 044).
- When Windows does not send lock notices, the unfold does not play; the wallpapers' health says that notice is missing.
