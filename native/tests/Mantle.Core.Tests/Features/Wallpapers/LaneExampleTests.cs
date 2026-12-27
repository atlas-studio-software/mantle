using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Mantle.Core.Look;
using Xunit;
using Player = Mantle.Core.Features.Wallpapers.Wallpapers;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>The examples of native/docs/lanes/wallpapers.md, so that they compile and do what the page says. Change both together.</summary>
public class LaneExampleTests
{
    sealed class Draw : IWallpaperStills
    {
        public DesktopShot FromFile(string file, WallpaperLook look) => new(true, WallKit.Jpeg, 64, 32, null);
        public DesktopShot FromDesktop() => DesktopShot.Fail("the player has drawn nothing yet");
    }

    /// Stands in for the player's window: it keeps what it was told.
    sealed class Screen
    {
        public readonly List<string> Told = new();
        public void Show(DeskItem item) => Told.Add("show " + item.Id + " " + item.Type);
        public void Nothing(string reason) => Told.Add("nothing");
        public void Hold(bool on) => Told.Add(on ? "hold" : "play");
        public void Look(WallpaperLook look) => Told.Add("look");
    }

    [Fact]
    public async Task The_wiring_and_the_player_of_the_lane_page_work()
    {
        using var k = new WallKit();
        k.Seed(("p", "picture", "p.jpg"), ("v", "video", "v.mp4"));
        string libraryDir = k.LibDir, presetsDir = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds");
        SafeFile files = k.Safe;
        Action<string> log = k.Log.Add;
        IWallpaperStills draw = new Draw();
        var screen = new Screen();
        var lookSync = new LookSync(new LookSyncOptions { App = "mantle", Dir = k.Dir.File("look"), Files = files, Enabled = true, Local = () => new JsonObject() });
        var shared = new List<Task<DesktopOutcome>>();
        // Distinct: while a check is still queued, CheckAsync answers the same task again
        async Task<int> Published() { var all = await Task.WhenAll(shared.Distinct()); shared.Clear(); return all.Count(o => o.What == "published"); }

        // 1. the wiring
        var walls = new Player(new WallpapersOptions {
            Dir = libraryDir, Files = files, PresetsDir = presetsDir, LivelyRoot = k.Lively, OwnPid = Environment.ProcessId, Log = log,
            Later = k.Later,   // leave this out in the App: then real timers run
        });
        var source = new WallpaperSource(walls, draw);
        var publisher = new DesktopPublisher(new DesktopPublisherOptions { Sync = lookSync, Files = files, Source = source, RestingWhy = () => walls.RestingWhy, Log = log });
        var share = new WallpaperShare(source, why => { var check = publisher.CheckAsync(why); shared.Add(check); return check; }, k.Later);
        using var following = share.Follow(walls, work => work());   // in the App: work => Task.Run(work)

        // 2. the player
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
        bool import = walls.Start();   // true: call walls.Import() on a worker
        Apply(walls.Desktop());

        Assert.False(import);
        Assert.Equal(1, await Published());   // however many checks ran
        Assert.Single(screen.Told, "show p picture");
        Assert.Equal("play", screen.Told[^1]);
        Assert.True(walls.Set("v").Ok);
        Assert.Empty(shared);          // the video has not started: "Waiting for …"
        Assert.NotEqual("", share.Waiting);
        walls.Status("v", "error", "the file could not be decoded");
        Assert.False(walls.State().Ok);
        k.Fire(TimeSpan.FromMilliseconds(60));
        Assert.Equal(1, await Published());   // as broken, with the reason
        Assert.True(walls.Set("p").Ok);
        Assert.Equal(1, await Published());

        screen.Told.Clear();
        walls.Pause.Locked(true);
        walls.Pause.Locked(false);
        Assert.Equal(new[] { "hold", "play" }, screen.Told);
        walls.Pause.Rest("a game");
        Assert.Equal("nothing", screen.Told[^1]);
    }

    [Fact]
    public void The_glass_and_the_Windows_plan_of_the_lane_page_work()
    {
        // 3. the glass
        var now = new WallpaperState(true, "p", "", false, "", true, "");
        GlassChoice c = GlassStill.Choose(PlayerStill.Drawn, "", null, now.Id, now.Ok, shared: null, windows: false);
        GlassRect display = new(0, 0, 1920, 1080), bar = new(260, 8, 1400, 48);
        GlassCut? cut = GlassStill.Cut(bar, display, stillW: 768, stillH: 432, out string whyNot);
        Assert.Equal((GlassFrom.Player, "", bar), (c.From, whyNot, cut!.Covers));

        // 4. Windows' own wallpaper
        var set = new List<string>();
        string? leftAlone = null;   // "Test run" in every run that is not the only --live shell
        var windows = new WindowsMatch(lockScreen: false);
        string? target = windows.Target(new DesktopPick("p", "picture", "", @"C:\made-up\p.jpg"), still: @"C:\made-up\wall-1.jpg");
        if (windows.Plan(target, () => new WindowsPicture(true, @"C:\made-up\old.jpg", "fill"), leftAlone) is { } file) {
            set.Add(file);          // set it here, fit "fill"
            windows.Done(file, ok: true);
        }
        Assert.Equal(new[] { @"C:\made-up\p.jpg" }, set);
        Assert.True(windows.State.Ok);
    }

    /// Stands in for the drawn window.
    sealed class View
    {
        public WallpapersShow Shown = new();
        public readonly List<string> Told = new();
        public void Draw(WallpapersShow show) => Shown = show;
        public void Build(WallpaperEditor? editor) => Told.Add("build " + (editor?.Id ?? "none"));
        public void Focus(WallpaperGoTo to) => Told.Add("focus " + (to.Card ?? to.View.ToString()));
        public void ScrollTo(string card) { }
        public void Browse(string url) { }
        public void Close() => Told.Add("close");
        public void Frame(WallpaperThumbJob job, WallpapersWindow model) { Told.Add("frame " + job.Id); model.ThumbDone(job.Id, WallKit.Jpeg); }
    }

    [Fact]
    public void The_windows_model_of_the_lane_page_works()
    {
        using var k = new WallKit();
        k.Seed(("p", "picture", "p.jpg"), ("v", "video", "v.mp4"));
        var walls = new Player(new WallpapersOptions { Dir = k.LibDir, Files = k.Safe, PresetsDir = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"), LivelyRoot = k.Lively, OwnPid = Environment.ProcessId, Log = k.Log.Add, Later = k.Later });
        walls.Start();
        var view = new View();
        // stands in for the UI thread: this test runs what is posted to it
        using var posted = new System.Collections.Concurrent.BlockingCollection<Action>();
        void Until(Func<bool> done) { while (!done()) { Assert.True(posted.TryTake(out var run, TimeSpan.FromSeconds(20)), "nothing came back to the UI thread"); run!(); } }
        Action<Action> ui = posted.Add;
        Action<TimeSpan, Action> later = (_, _) => { };
        Action<string> log = _ => { };

        // 5. the window's model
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

        Assert.Equal(6, view.Shown.Waiting);
        Until(() => view.Shown.Tiles.Count == 2 && view.Told.Contains("frame v"));
        Assert.True(model.Key(WallpaperKey.Right, WallpaperPlace.Grid, columns: 3));
        Assert.Equal(("focus v", "v"), (view.Told[^1], view.Shown.Details.Id));
        model.Key(WallpaperKey.Enter, WallpaperPlace.Grid);
        Until(() => view.Shown.Tiles[1].Tick);
        model.Key(WallpaperKey.Escape, WallpaperPlace.Grid);
        Assert.Equal("close", view.Told[^1]);
        model.Dispose();                          // the window is gone
        Assert.Equal(new[] { "build v" }, view.Told.Where(t => t.StartsWith("build")));    // set, ticked, paused: never built again
    }
}
