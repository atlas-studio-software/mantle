# Web wallpapers

A web wallpaper is somebody else's page. It runs in WebView2, the only place Mantle uses it (LED-001), and is treated as untrusted.
WebView2 comes with the Windows App SDK packages; nothing was added.

| File | What |
|---|---|
| `Core/Features/Wallpapers/Web/WebWallServe.cs` | answers every request for a wallpaper's files; what may leave its page and what may not |
| `WebWallTalk.cs`, `WebWallFeeds.cs` | the words to and from the page; the figures and the pointer |
| `WebWallNap.cs` | holding, sleeping, waking |
| `App/Features/Wallpapers/WebWall.cs`, `WallpaperPlayer.Web.cs` | the web view itself; one player's use of it |

## How it runs
- The view shows a small page of ours, `mantle-wp://mantle/`, with the wallpaper in a sandboxed frame at `mantle-wp://<id>.wp/`. Electron's
  bridge file `ui/wallpapers/lively-shim.js` is built in unchanged and is the first script of the wallpaper's page.
- Settings, figures (once a second, only if it asks) and the pointer (15 times a second, only when moved, no clicks) go in as messages.
  What comes out is data: ready, or a complaint for its card. At most 5 complaints a load; the log has the id and the length, never the words.
- One web view environment, made when the first web wallpaper shows and let go with the last. Its folder is `<data root>\wallpapers-webview`.

## What the page cannot do
- Reach Mantle: no host objects, no commands; only our own outer page is listened to.
- Read a file outside its folder (names, links and linked folders are all checked), or another wallpaper's files or saved state.
- Leave its page, open a window or an app, download, show a message box or a menu, ask for a sign-in, capture the screen, or have
  any permission (camera, place, clipboard, notifications). Each is refused in code with a log line that names the kind only.
- It can reach the internet, as in Electron Mantle: many wallpapers load their pictures or weather that way. SmartScreen is left on.

## Pause, and what it costs
- Held (a game, a covered desktop, battery, by hand: the same rules as for videos): the bridge stops the page's timers and animation at
  once. After 2 s a picture of it is laid over and the page is put to sleep. Its processes and part of its memory stay, so it can go on.
- No web wallpaper: no process, nothing loaded at start.

## When it breaks
The still is shown and the card says why: the page is missing or could not be opened, its process ended, or WebView2 is not on this PC,
is too old or did not start. Nothing starts again by itself; picking it again does. A page that hangs without ending is not noticed: its
last picture stays and the card says nothing (`WebWall.Stopped` lets "unresponsive" pass, since a heavy page can be that for a moment).

## Kept differences from Electron
- The address is `<id>.wp`, so an id that looks like a number stays a name. One wallpaper cannot fetch from another.
- When the process ends the still is shown instead of an empty desktop.
- A held page sleeps. In Electron it only stopped its timers.
- What a page saved for itself in Electron Mantle does not come along (data-files.md L-019). Settings from the Wallpapers window do.

## Tests
- Core: `WebWallServeTests`, `WebWallTalkTests`, `WebWallFeedsTests`, `WebWallNapTests`, `WallPlayerTests`.
- `tests/Mantle.UiTests/Wallpapers/WebWallTests.cs` in the real web view: **written, not run yet.** Pictures `webwall-*.png`.
  `What_it_costs_playing_held_and_gone` prints memory and processor time. On a machine without WebView2 they are inconclusive.

## Not proven until those have run
Everything that happens inside the web view: drawing, the scheme's requests, saved state, refusals, sleep and waking, the end of its process.
