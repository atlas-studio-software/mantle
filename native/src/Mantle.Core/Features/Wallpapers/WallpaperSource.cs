using System;
using System.IO;
using System.Threading.Tasks;
using Mantle.Core.Look;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>
/// The drawing <see cref="WallpaperSource"/> needs, given by the App: JPEGs of quality 90, at most
/// <see cref="DesktopPublisher.CoverSize"/> of the primary screen, with the fit and the colours the desktop shows it with
/// (<see cref="WallDraw.Still"/>). A call that throws is caught and its message said.
/// </summary>
public interface IWallpaperStills
{
    /// A picture file, or the first frame of a GIF.
    DesktopShot FromFile(string file, WallpaperLook look);
    /// What the desktop's player shows at this moment, without widgets.
    DesktopShot FromDesktop();
}

/// <summary>
/// The wallpaper on Mantle's desktop as look sync's source (lib/look-desktop.js makeStill and run). With no wallpaper of Mantle's picked it
/// hands over to <c>windows</c> (the App's reader of Windows' own wallpaper), or says there is none.
/// Ask <see cref="NotYet"/> before a check; <see cref="WallpaperShare"/> does that, with the wait for a video that is still starting.
/// </summary>
public sealed class WallpaperSource : IDesktopSource
{
    readonly Wallpapers _w;
    readonly IWallpaperStills _draw;
    readonly IDesktopSource? _windows;

    public WallpaperSource(Wallpapers wallpapers, IWallpaperStills draw, IDesktopSource? windows = null) { _w = wallpapers; _draw = draw; _windows = windows; }

    /// Why the last still is not the first choice ("…, so its thumbnail was used"); "" = it is.
    public string Note { get; private set; } = "";

    /// <summary>Why nothing should be shared now, or null. <c>Starting</c> = only until it plays, so not for ever.</summary>
    public (string Reason, bool Starting)? NotYet()
    {
        if (!_w.Library.Loaded) return ("the wallpaper library has not loaded yet", false);
        if (_w.RestingWhy is string rest) return (rest, false);
        if (_w.Current().Item is not { Ok: true, Type: WallpaperKinds.Video or WallpaperKinds.Web } i || i.State is "playing" or "ready" or "error") return null;
        return ($"Waiting for \"{i.Title}\" to start playing before sharing it", true);
    }

    public DesktopNow Current()
    {
        var (i, reason) = _w.Current();
        if (i != null) return new DesktopNow(new DesktopPick(i.Id, i.Type, i.Title, i.File) { Variant = Variant(Look) }, i.Ok ? null : i.Reason);
        return _w.Library.Selected == null && _windows != null ? _windows.Current() : DesktopNow.None(reason);
    }

    WallpaperLook Look => _w.Desktop().Item?.Look ?? WallpaperLook.Plain;

    /// "" for a picture shown as it is: covering the screen, in its own colours.
    static string Variant(WallpaperLook l) => l.Fit == WallpaperLook.Plain.Fit && !l.HasFilter ? ""
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{l.Fit} {l.Saturate} {l.HueDegrees} {l.Brightness} {l.Contrast}");

    public DesktopShot Still(DesktopPick pick)
    {
        Note = "";
        var i = _w.Current().Item;
        if (i == null && _w.Library.Selected == null && _windows != null) return _windows.Still(pick);
        if (i == null || i.Id != pick.Id) return DesktopShot.Fail("the wallpaper changed while a picture of it was being made");
        if (!i.Ok) return DesktopShot.Fail(i.Reason != "" ? i.Reason : "the wallpaper cannot play");
        switch (i.Type) {
            case "builtin": case WallpaperKinds.Picture: {
                string what = i.Type == "builtin" ? "built-in photo" : "picture";
                return Else(File(i.File, what), () => Desktop(what), a => $"the picture itself could not be used ({a}), so the desktop's drawing of it was");
            }
            case WallpaperKinds.Gif: return Else(File(i.File, "GIF"), () => Desktop("GIF"), a => a + ", so the frame on screen was used");
            case WallpaperKinds.Video: return Else(Desktop("video"), () => Thumb(i, "video's thumbnail"), a => a + ", so its thumbnail was used");
            case WallpaperKinds.Web: return Else(Desktop("web wallpaper"), () => Thumb(i, "package's thumbnail"), a => a + ", so the package's thumbnail was used");
            default: return DesktopShot.Fail($"Mantle does not know the wallpaper type \"{i.Type}\"");
        }
    }

    DesktopShot Else(DesktopShot a, Func<DesktopShot> second, Func<string, string> note)
    {
        if (a.Ok) return a;
        var b = second();
        if (!b.Ok) return DesktopShot.Fail(a.Reason + "; " + b.Reason);
        Note = note(a.Reason!);
        return b;
    }

    DesktopShot Thumb(WallpaperCurrent i, string what) => i.Thumb == null ? DesktopShot.Fail("it has no thumbnail") : File(i.Thumb, what);

    DesktopShot File(string? file, string what)
    {
        if (string.IsNullOrEmpty(file)) return DesktopShot.Fail($"the {what} has no file");
        if (!System.IO.File.Exists(file)) return DesktopShot.Fail($"the {what}'s file is missing");
        return Drawn(() => _draw.FromFile(file, Look), $"the {what} could not be read");
    }

    DesktopShot Desktop(string what) => Drawn(_draw.FromDesktop, $"the desktop could not hand over the {what}'s frame");

    static DesktopShot Drawn(Func<DesktopShot> draw, string failed)
    {
        DesktopShot s;
        try { s = draw() ?? DesktopShot.Fail("no reason came back"); } catch (Exception e) { s = DesktopShot.Fail(PlatformWords.Why(e)); }
        if (s.Ok && s.Jpeg is not { Length: > 0 }) s = DesktopShot.Fail("the picture came back empty");
        // the reason goes into the shared record and the log: no paths
        return s.Ok ? s : DesktopShot.Fail(failed + ": " + (string.IsNullOrEmpty(s.Reason) ? "no reason came back" : WallpaperPaths.Scrub(s.Reason)));
    }
}

/// <summary>
/// When to share the wallpaper (lib/look-desktop.js run): not while a game rests it, and a video or web wallpaper once it plays, or after
/// 20 seconds with what there is. <paramref name="check"/> is <see cref="DesktopPublisher.CheckAsync"/>. <see cref="Follow"/> calls
/// <see cref="Moved"/> whenever the library says something; it is cheap.
/// </summary>
public sealed class WallpaperShare(WallpaperSource source, Func<string, Task<DesktopOutcome>> check, Action<TimeSpan, Action> later)
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    readonly object _lock = new();
    string? _waiting;   // the wallpaper that is waited for
    bool _late;         // it was waited for long enough
    int _turn;

    /// "Waiting for …" while it is, else "".
    public string Waiting { get; private set; } = "";

    /// How long a slider has to stand still before its picture is made.
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(700);

    /// <summary>Looks again at every change of the library, each time through <paramref name="run"/> (the pool: the library is still busy
    /// while it tells). Changes that come together are looked at once, and a dragged slider once it stands still. Dispose to stop.</summary>
    public IDisposable Follow(Wallpapers w, Action<Action> run) => Watch(w, run, later, why => _ = Moved(why));

    /// <summary>Calls <paramref name="look"/> through <paramref name="run"/> after every change of what plays or how it is shown, as
    /// <see cref="Follow"/> does.</summary>
    public static IDisposable Watch(Wallpapers w, Action<Action> run, Action<TimeSpan, Action> later, Action<string> look)
    {
        int waiting = 0, drag = 0;
        bool off = false;
        void Look(string why)
        {
            if (off || System.Threading.Interlocked.Exchange(ref waiting, 1) == 1) return;
            run(() => { System.Threading.Interlocked.Exchange(ref waiting, 0); if (!off) look(why); });
        }
        void Slide()
        {
            int turn = System.Threading.Interlocked.Increment(ref drag);
            later(Quiet, () => { if (turn == System.Threading.Volatile.Read(ref drag)) Look("how the wallpaper is shown changed"); });
        }
        string? last = w.Current().Item?.Id;
        Action<DeskWallpaper> desk = d => {
            string? was = System.Threading.Interlocked.Exchange(ref last, d.Item?.Id);
            if (was != null && was == d.Item?.Id) Slide(); else Look("the wallpaper changed");
        };
        Action<PauseDecision> pause = _ => Look("the pause changed");
        Action library = () => Look("the wallpaper started or failed");
        Action<string, string, System.Text.Json.Nodes.JsonNode?> prop = (_, _, _) => Slide();
        w.DesktopChanged += desk; w.PauseChanged += pause; w.LibraryChanged += library; w.PropChanged += prop;
        return new Stop(() => { off = true; w.DesktopChanged -= desk; w.PauseChanged -= pause; w.LibraryChanged -= library; w.PropChanged -= prop; });
    }

    sealed class Stop(Action a) : IDisposable { public void Dispose() => a(); }

    /// <summary>Look again. Null = nothing is shared now (<see cref="Waiting"/>, or it rests).</summary>
    public Task<DesktopOutcome>? Moved(string why)
    {
        var no = source.NotYet();
        lock (_lock) {
            if (no is (_, false)) return null;
            if (no is ({ } text, true)) {
                string id = source.Current().Pick?.Id ?? "";
                if (_waiting != id) {
                    (_waiting, _late, Waiting) = (id, false, text);
                    int turn = ++_turn;
                    later(Wait, () => {
                        lock (_lock) { if (turn != _turn) return; _late = true; Waiting = ""; }
                        _ = Moved("the wallpaper took too long to start; sharing what there is");
                    });
                }
                if (!_late) return null;
            }
            else { _turn++; (_waiting, _late, Waiting) = (null, false, ""); }
        }
        return check(why);
    }
}
