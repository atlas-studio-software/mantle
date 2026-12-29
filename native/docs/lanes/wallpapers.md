# Wallpapers: the Core half, and the player in the App

Everything is in `Mantle.Core.Features.Wallpapers`. The examples below are run by
`tests/Mantle.Core.Tests/Features/Wallpapers/LaneExampleTests.cs`; change both together.

## In the App (`App/Features/Wallpapers`)
- `WallpaperHost.Now` is the shell's one library (`Made` says when it is there). Never make a second `Wallpapers`.
- `Now.Owner.RunAsync(w => w.Set(id))`: every call that reads, copies or saves goes this way, one after another, off the UI
  thread. `Owner.Walls` is for reading; it is null when `--no-desktop` or a broken library leaves wallpapers off.
- `Now.Stills` is the `IWallpaperStills`. `Now.Follow(dispatcher, (desk, pick) => ...)` tells a window what to show.
- `WallpaperPlayer` draws, `WallPlayer` (Core) decides: load, fade, pause, one retry a minute, give up. `DesktopSurface.Wall.cs`
  joins them to the layer. On any failure the layer is see-through again: Windows' own wallpaper, never black.
- `Shell/Glass/DesktopPublish.cs` shares the still with Helm and Quartz (`WallpaperSource`, `WallpaperShare`); with no wallpaper
  picked, or no library, it shares Windows' own picture. `WindowsPictures.cs` sets Windows' wallpaper and lock screen.
- `Shell/Glass/DesktopUnder.cs` chooses the picture under dark glass, for `GlassLayer` and `LevitatePanel` alike.
- The pause feeds are in: window in front (`FrontWatch`), battery, lock, sleep, game mode, rest.
- UI tests reach a `--test` run through files in `MANTLE_TEST_WALLS` (`WallpaperTestRoad.cs`).

## Wiring
`draw` is the App's `IWallpaperStills` (`WallpaperHost.Stills`): `FromFile` draws a picture file as a JPEG, `FromDesktop` the
frame the player shows now. `Files` must be the App's one `SafeFile`: a run whose gate is closed changes nothing on disk.

    var walls = new Wallpapers(new WallpapersOptions {
        Dir = libraryDir, Files = files, PresetsDir = presetsDir, LivelyRoot = LivelyLibrary.DefaultRoot,
        OwnPid = Environment.ProcessId, Log = log });
    var source = new WallpaperSource(walls, draw);
    var publisher = new DesktopPublisher(new DesktopPublisherOptions {
        Sync = lookSync, Files = files, Source = source, RestingWhy = () => walls.RestingWhy, Log = log });
    var share = new WallpaperShare(source, publisher.CheckAsync, later);   // later(wait, run): a timer that fires once
    using var following = share.Follow(walls, work => work());   // in the App: work => Task.Run(work)
    // subscribe the player too (below), then:
    bool import = walls.Start();   // true: call walls.Import() on a worker

- `Start`, `Add`, `Import`, `Remove` and `Undo` read or copy files: call them off the UI thread. Events come on the thread
  that caused them, so go to the UI thread yourself.
- `WallpaperSource` takes a third argument, Windows' own reader (`IDesktopSource`), used when no Mantle wallpaper is picked.

## The player
    string? open = null;       // what is open now: pause events come often, the file is opened once
    void Apply(DeskWallpaper d)
    {
        if (!d.Ok || d.Unload || d.Item is not { } item) { open = null; screen.Nothing(d.Unload ? d.PauseReason : d.Reason); return; }
        if (open != item.Id + item.File) { open = item.Id + item.File; screen.Show(item); }
        screen.Hold(d.Paused);
    }
    walls.DesktopChanged += d => Apply(d);
    walls.PauseChanged += p => Apply(walls.Desktop());
    walls.PropChanged += (id, name, value) => { if (walls.Desktop().Item is { } now && now.Id == id) screen.Look(now.Look); };

- Tell it back what happens: `walls.Status(id, "loading" | "playing" | "ready" | "error" | "note", reason)`. Without
  "playing" a video is waited for 20 s before it is shared.
- `DeskItem.Look` holds fit, speed and colours, ready to use. `Unload` means let go of the file and the decoder.
- A video with changed colours is drawn by `WallColours`: the player hands over its frames (`IsVideoFrameServerEnabled`), because no
  composition brush can read a video that Windows draws itself. Without changed colours no frame passes through Mantle.
- A web wallpaper is a page (`wallpapers-web.md`); its `StillFile` is shown when the page cannot be. If `Ok` is false, show nothing of it and leave Windows' wallpaper.
- Do not show the file's own error text: `Status` takes paths out, the page does not.

## Pause (`walls.Pause`)
- The App feeds it: `Locked(on)`, `Asleep(on)`, `OnBattery(on)`, `Game(reason or null)`, `Rest(what or null)` and
  `Front(FrontCheck.Answered, window, workArea)`, or another `FrontCheck` when the question had no answer.
- Ask for the window in front once a second only while `WantsChecks` is true, and at once on `CheckNow`.
  `WallpaperPause.Budget(starting, sinceReady)` is how long to wait for the answer.
- No power events: `NoPowerEvents(why)`. Remote session: `Remote = WallpaperPause.IsRemote(sessionName)` in the options.

## The Wallpapers window
The window talks to its model only, never to `walls`. Other callers: every answer (`Set`, `Shuffle`, `Add`, `SetPaused`, ...)
has `Ok` and a `Reason` in words to show as it is. Codes such as EPERM go to the log, never into a reason.

### The window's model
`Mantle.Core.Features.Wallpapers.Window.WallpapersWindow` decides everything: words, cards, keys, where the focus goes. The
view draws `Show` and passes on what he does. Everything is called on the UI thread and comes back on it.

    var model = new WallpapersWindow(new LibraryShelf(walls, test: false), WallpaperLanes.Real(ui, later, log));
    WallpaperEditor? built = null;
    void Draw()
    {
        view.Draw(model.Show);                                          // words, cards, buttons: all of it, as it is
        if (model.Editor != built) view.Build(built = model.Editor);    // controls: only for another editor
    }
    model.Changed += Draw;
    model.KeyboardTo += view.Focus;
    model.ScrollTo += view.ScrollTo;
    model.OpenPage += view.Browse;            // if that fails: model.PageFailed(reason)
    model.CloseAsked += view.Close;
    model.ThumbWanted += job => view.Frame(job, model);
    Draw();

- `ui(run)` posts to the UI thread, `later(wait, run)` runs once on it. Subscribe in the same turn as `new`. `test` is
  true in a test run: the subtitle says so and no web page opens. `Dispose` when the window closes.
- `Show` is new each time. Match cards by `Id` and change them in place, so the keyboard and the scroll stay. null means
  "do not draw this part"; a null `Thumb` means draw the `Placeholder`. `Bad` = the warning colour with its sign.
- `Waiting` > 0: that many empty cards. `Warnings` stay as long as they are true; `Notice` is the last news, one at a time.
- `Notice.Undo.Text` counts down each second. A screen reader gets `Undo.Name`, and the notice is read out once.
- Presses: `Pick` (one click), `Set` (two clicks, or the button), `Switch`, `PickChip`, `Shuffle`, `TogglePause`, `Remove`,
  `Undo`, `Add(paths)`, `Import(removedToo)`, `OpenCredit`, `EmptyLink`, `TogglePauses`, `ToggleLively`, `DismissNotice`.
- Keys: `Key(key, place, columns)`, `columns` = the cards in a row now. True = handled. `place` is `Typing` in a text box or
  an open list. `KeyboardTo` with a null `Card` means the tab of `View`. `ScrollTo` never moves the keyboard.
- Dropping: `DragEnter(files)`, `DragLeave()`, `Drop(paths, files)`. The file dialogs are the view's; cancelled = no call.
- `Editor` (null = no settings) has one `WallpaperField` per setting. Give a control its value once, when it is built. After
  that `field.Changed` only means: draw `Shown` and `Error` again. `Slide(to, done)` and `Colour(to, done)`: `done` when he
  lets go, and for each arrow key. The model limits the pace and saves a drag that never ended.
- `ThumbWanted`: draw the frame at `WallpaperThumbJob.At(length)`, cut to `Crop(w, h)`, as a 480x270 JPEG of quality 0.84,
  then `ThumbDone(id, jpeg)` or `ThumbFailed(id, why)`. One at a time; after 15 s the model gives up on it.
- Its size and place: `WallpapersWindow.Place(workArea)`, at least `MinWidth` x `MinHeight`.
- Kept: if saving fails right after a removal, his files are still deleted 20 s later. The wallpaper is then back at the
  next start, and its card says that its files were deleted and that he can remove it.

## Dark glass (`GlassKeeper`, `GlassStill`)
One keeper for every dark layer; the App's is `DesktopUnder`. A layer says `Up` and `Down`; nothing else asks for a picture.
- The shared still is used while it is of the wallpaper that plays, as it plays now. Else the library is asked, once for all.
- A run that shares gives the shared still 3 s to follow a new wallpaper before it asks for a drawing of its own.
- The old picture stays until the new one is there. No picture: the surface keeps its face, and `Why` says why.
- In light nothing is asked. In a game nothing is made. Ten seconds after the last dark layer the picture is let go; a bar that is
  hidden still counts as open, or each time it comes back would show its plain face first.
- The App makes one bitmap per screen size and shifts it under each surface, so it never calls `Cut`, `Grow` or `PlaceAt`.

The decisions underneath:

    GlassChoice c = GlassStill.Choose(PlayerStill.Drawn, "", null, now.Id, now.Ok, shared: null, windows: false);
    GlassRect display = new(0, 0, 1920, 1080), bar = new(260, 8, 1400, 48);
    GlassCut? cut = GlassStill.Cut(bar, display, stillW: 768, stillH: 432, out string whyNot);

`now` is `walls.State()`. Ask the player again only when `AskAgain(changed, sinceAsked, last)` says so; `changed` = another
`Signature(now)`. `Cut` answers the source rectangle in the still's pixels; null means `whyNot`.

## Windows' wallpaper and lock screen (`WindowsMatch`)
`WindowsFollow.After(pick, outcome)` runs both plans after a share; `LeftAlone` says which runs may not. The App only reads and
sets (`IWindowsPictures`). The lock screen always follows, as in Electron. A picture in another fit than cover is set as its still.

One plan. Core never touches Windows. Only a `--live` run that is the only shell may carry it out; any other run passes
`leftAlone` ("Test run") and gets null. Plan it after a still was shared, never while a game rests the wallpaper.

    var windows = new WindowsMatch(lockScreen: false);
    string? target = windows.Target(pick, still);
    if (windows.Plan(target, readWindows, leftAlone) is { } file) {
        // set it here, fit "fill"
        windows.Done(file, ok: true);
    }

`readWindows` answers `new WindowsPicture(true, path, "fill")`. `windows.State` is the line for Settings.

## Kept differences from Electron
- A busy `library.json` is left alone and nothing is changed until it can be read; a damaged one is moved aside.
- Two records with the same id: the first is kept.
- A zip is unpacked inside Mantle (no PowerShell), at most 20,000 entries and 4 GB. Links are never copied, empty files are
  refused.
- No timer while it is paused, so the strip says "it is held, so the window in front is not being checked".
- Web wallpapers play in a web view: `wallpapers-web.md`. With no wallpaper picked, Windows' own picture is shared.
- "this Mantle has no way to reach ..." without "(no sidecar)"; paths are taken out of the reasons a drawing gives.
- The shared still goes under the dark glass first; Electron asked its page first. So Mantle, Helm and Quartz show one picture.
- One picture per screen that is shifted, not a cache of 8 cuts; every screen has it, not only the primary one.
- The desktop's panes never use a screen capture.
- The window: warnings that stay true stay on screen (a damaged or unsaved library, a missing built-in photo); Undo shows
  its seconds; a still picture is "On your desktop", not "playing"; a broken card always explains itself on Enter; a drag
  that never ended is saved when he leaves.
- Not in Electron either, so not here: adding from a web address, a wallpaper per display.

## Known limits
- A zip whose sizes lie is cut at the size it names; its checksums are not checked.
- A record adopted at the start cannot say which fit its still was drawn in: changed while Mantle was closed, it stays old.
- An empty `library\.adding` folder can stay after a zip until the next start.

## Left
- App: the UI tests of web wallpapers (`wallpapers-web.md`) have not run yet. The window is drawn: `wallpapers-window.md`; its UI tests have not run yet.
- `WindowsPictures` has never run live, and the UI tests of the sharing and the dark glass have not run yet.
- The player's UI tests have not run yet; no CPU number has been measured.
- Ledger: count the WALL rows in `docs/parity/shell.md`; most `ported:uncommitted` ones have Core tests that cover their Core part.
