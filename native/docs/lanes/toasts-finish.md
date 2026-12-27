# Lane n-toasts: Mantle's notification banners, finished

Ledger: `launch.md` TST-001..134. No window was opened and no real notification read or setting changed while this was built.

## What it does now

- **One reader.** The bell's `NotificationCentre` reads Windows' list once and tells Mantle's banners (`INotificationSource`);
  `NotificationSignal` carries the helper's early "a toast is coming". `NotificationFeed` is gone.
- **Put-back.** Windows' own banners come back when the switch goes off, access is lost, the list cannot be used, the helper
  dies (after a grace, by script) or Mantle stops. A game rest keeps them off on purpose: what comes meanwhile waits in the
  list. The record (`notif-banners.json`) keeps Electron's format, and one another live Mantle holds is left alone.
- **The card.** `BannerBox` draws it, `ToastsSurface` runs the window, `BannerStack` (Core, pure) picks the cards, counts the
  rest, holds the time under the pointer and works out the place. Text is plain; the log carries ids and counts only.
- **With the bar.** `BarMotion` (App) says when the pill comes or goes; `BannerGlide` (Core, pure) works out the way there.
- **Clicks.** A link, else the app's window, else the notification list. A click that fails says so on the card.
- **Early window.** Made when a covered app's toast is on its way, closed after 5 s if no banner came.
- **The updater's banners.** `UpdateBanners` has the cards an installed copy can show; lane `updates` calls it (docs/lanes/updates.md).

## Differences from Electron

- The window is exactly as big as the stack plus 8 DIP, so nothing has to be shaped or clicked through.
- Sizes follow the approved bar design (28 px X, 16/12 padding).
- A click that fails keeps the card up with the reason; Electron's card just leaves.
- At a game rest the cards leave at once and the hidden window follows after its usual 30 s.

## Tests

- Core: `Features/Toasts/*`, `Features/Updates/UpdateBannersTests.cs`, `Features/Settings/Notifications*Tests.cs`.
- UI, written and never run: `Mantle.UiTests/Toasts/ToastsCardTests.cs`, `ToastsSurfaceTests.cs`, `ToastsCornerTests.cs`.

## Still to do

- Run the UI tests in the cloud and look at their screenshots, light and dark.
- A live run by hand: post to banner time, a click on a real app's banner, the glide, sound, a display added while a banner is
  up, and a kill of native Mantle and of its helper (Windows' banners must be back each time).
