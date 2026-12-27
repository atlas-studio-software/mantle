using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Xunit;
using Player = Mantle.Core.Features.Wallpapers.Wallpapers;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperSourceTests
{
    sealed class Draw : IWallpaperStills
    {
        public readonly List<string> Asked = new();
        public readonly List<WallpaperLook> Looks = new();
        public Func<string, DesktopShot> File = f => Good(1);
        public Func<DesktopShot> Desk = () => Good(2);
        public static DesktopShot Good(byte b) => new(true, new[] { b }, 8, 4, null);
        public DesktopShot FromFile(string file, WallpaperLook look) { Looks.Add(look); Asked.Add(Path.GetFileName(file)); return File(file); }
        public DesktopShot FromDesktop() { Asked.Add("desktop"); return Desk(); }
    }

    sealed class WindowsOwn : IDesktopSource
    {
        public DesktopNow Current() => new(new DesktopPick("windows", "picture", "Windows", "w.jpg"), null);
        public DesktopShot Still(DesktopPick pick) => Draw.Good(9);
    }

    static (WallKit K, Player W, Draw D, WallpaperSource S) Make(bool start = true)
    {
        var k = new WallKit();
        k.Seed(("v", "video", "v.mp4"), ("p", "picture", "p.jpg"), ("g", "gif", "g.gif"), ("w", "web", "index.html"));
        var w = new Player(new WallpapersOptions {
            Dir = k.LibDir, Files = k.Safe, PresetsDir = Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"), LivelyRoot = k.Lively,
            OwnPid = 7, Log = k.Log.Add, Now = () => k.Clock, Later = k.Later, Sleep = _ => { },
        });
        if (start) w.Start();
        var d = new Draw();
        return (k, w, d, new WallpaperSource(w, d));
    }

    static DesktopShot Shot(WallpaperSource s) => s.Still(s.Current().Pick!);

    [Fact]
    public void It_names_the_wallpaper_on_the_desktop_or_says_why_there_is_none()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        Assert.Equal(new DesktopPick("v", "video", "Title v", k.Dir.File(@"library\v\v.mp4")), s.Current().Pick);
        Assert.Null(s.Current().Reason);
        w.Set("w");
        Assert.Equal(new DesktopPick("w", "web", "Title w", null), s.Current().Pick);
        Assert.True(w.Set("builtin:stone").Ok);
        Assert.Equal(("builtin:stone", "builtin"), (s.Current().Pick!.Id, s.Current().Pick!.Type));
        foreach (string id in new[] { "v", "p", "g", "w" }) w.Remove(id);

        using var empty = new WallKit();
        var none = new Player(new WallpapersOptions { Dir = empty.LibDir, Files = empty.Safe, PresetsDir = empty.Dir.File("none"), LivelyRoot = empty.Lively, Log = empty.Log.Add, Later = empty.Later, Sleep = _ => { } });
        var alone = new WallpaperSource(none, d);
        Assert.Equal("the wallpaper library has not loaded yet", alone.NotYet()!.Value.Reason);
        none.Start();
        Assert.Null(alone.NotYet());
        Assert.Null(alone.Current().Pick);
        Assert.NotEqual("", alone.Current().Reason);
        var with = new WallpaperSource(none, d, new WindowsOwn());
        Assert.Equal("windows", with.Current().Pick!.Id);
        Assert.Equal(9, with.Still(with.Current().Pick!).Jpeg![0]);
        Assert.Empty(d.Asked);
    }

    [Fact]
    public void Each_kind_is_drawn_from_its_best_source_first()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        File.WriteAllBytes(k.Dir.File(@"library\v\thumb.jpg"), WallKit.Jpeg);
        foreach (var (id, first) in new[] { ("v", "desktop"), ("p", "p.jpg"), ("g", "g.gif"), ("w", "desktop") }) {
            w.Set(id); d.Asked.Clear();
            Assert.True(Shot(s).Ok);
            Assert.Equal(new[] { first }, d.Asked);
            Assert.Equal("", s.Note);
        }
    }

    [Fact]
    public void The_second_choice_says_why_and_two_failures_say_both()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        string path = k.Dir.File(@"library\p\p.jpg");
        d.File = _ => throw new SaidIOException("bad data in " + path);
        w.Set("p");
        Assert.Equal(2, Shot(s).Jpeg![0]);
        Assert.Equal("the picture itself could not be used (the picture could not be read: bad data in <path>), so the desktop's drawing of it was", s.Note);
        w.Set("g");
        Assert.True(Shot(s).Ok);
        Assert.EndsWith(", so the frame on screen was used", s.Note);
        d.Desk = () => DesktopShot.Fail("not drawn");
        Assert.Equal("the GIF could not be read: bad data in <path>; the desktop could not hand over the GIF's frame: not drawn", Shot(s).Reason);
        w.Set("v");
        Assert.Equal("the desktop could not hand over the video's frame: not drawn; it has no thumbnail", Shot(s).Reason);
        Assert.True(w.SetThumb("v", WallKit.Jpeg).Ok);
        d.File = _ => Draw.Good(3);
        Assert.Equal(3, Shot(s).Jpeg![0]);
        Assert.Equal("the desktop could not hand over the video's frame: not drawn, so its thumbnail was used", s.Note);
        d.Desk = () => new(true, Array.Empty<byte>(), 0, 0, null);
        Assert.True(Shot(s).Ok);
        Assert.Contains("the picture came back empty", s.Note);
    }

    [Fact]
    public void A_changed_or_broken_wallpaper_is_never_drawn()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        var old = s.Current().Pick!;
        w.Set("p");
        Assert.Equal("the wallpaper changed while a picture of it was being made", s.Still(old).Reason);
        File.Delete(k.Dir.File(@"library\p\p.jpg"));
        var now = s.Current();
        Assert.Equal("p", now.Pick!.Id);
        Assert.NotNull(now.Reason);
        Assert.Equal(now.Reason, s.Still(now.Pick).Reason);
        Assert.Empty(d.Asked);
    }

    [Fact]
    public void A_video_is_waited_for_until_it_plays_or_twenty_seconds()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        var checks = new List<string>();
        var share = new WallpaperShare(s, why => { checks.Add(why); return Task.FromResult(new DesktopOutcome("same", 0, "", "")); }, k.Later);
        Assert.Null(share.Moved("start"));
        Assert.Null(share.Moved("again"));
        Assert.Equal("Waiting for \"Title v\" to start playing before sharing it", share.Waiting);
        Assert.Single(k.Timers, t => t.Wait == WallpaperShare.Wait);
        w.Status("v", "playing");
        Assert.NotNull(share.Moved("it plays"));
        Assert.Equal("", share.Waiting);
        k.Fire(WallpaperShare.Wait);   // its timer is stale now
        Assert.Equal(new[] { "it plays" }, checks);

        w.Set("w");                    // never says it plays
        Assert.Null(share.Moved("web"));
        k.Fire(WallpaperShare.Wait);
        Assert.Equal("the wallpaper took too long to start; sharing what there is", checks[1]);
        Assert.Equal("", share.Waiting);
        Assert.NotNull(share.Moved("after"));

        w.Set("g");                    // a GIF has its first frame in the file
        checks.Clear();
        Assert.NotNull(share.Moved("gif"));
        Assert.Equal(new[] { "gif" }, checks);
    }

    [Fact]
    public void The_still_has_the_fit_and_colours_of_the_desktop_and_a_change_of_them_is_a_new_still()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        w.Set("p");
        Assert.Equal("", s.Current().Pick!.Variant);
        Assert.True(Shot(s).Ok);
        Assert.Equal("cover", d.Looks[^1].Fit);
        Assert.True(w.SetProp("p", "scaler", 2).Ok);
        string fit = w.Desktop().Item!.Look.Fit;
        Assert.NotEqual("cover", fit);
        Assert.StartsWith(fit, s.Current().Pick!.Variant);
        Assert.True(Shot(s).Ok);
        Assert.Equal(fit, d.Looks[^1].Fit);
    }

    [Fact]
    public void Following_the_library_looks_once_per_change_and_after_a_dragged_slider_once()
    {
        var (k, w, d, s) = Make();
        using var _ = k;
        w.Set("p");
        var checks = new List<string>();
        var later = new List<Action>();
        var share = new WallpaperShare(s, why => { checks.Add(why); return Task.FromResult(new DesktopOutcome("same", 0, "", "")); }, k.Later);
        var stop = share.Follow(w, later.Add);
        void Run() { var all = later.ToArray(); later.Clear(); foreach (var a in all) a(); }
        w.Set("g");
        w.Set("p");
        Assert.Empty(checks);          // never inside the library's own event
        Run();
        Assert.Single(checks);
        checks.Clear();
        for (int i = 0; i < 5; i++) w.SetProp("p", "scaler", i % 4);
        Run();
        Assert.Empty(checks);
        k.Fire(WallpaperShare.Quiet);
        Run();
        Assert.Single(checks);
        stop.Dispose();
        checks.Clear();
        w.Set("g");
        Run();
        Assert.Empty(checks);
    }
}
