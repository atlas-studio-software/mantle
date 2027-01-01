using System;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>What the player draws on: the desktop layer (or a test). Every wallpaper it loads has a number <c>n</c>.</summary>
public interface IWallScreen
{
    /// Loads it unseen, a video standing still when <paramref name="held"/>. Answers with <see cref="WallPlayer.Drawn"/> once its first frame is there, or <see cref="WallPlayer.Failed"/>.
    void Load(int n, DeskItem item, bool held);
    /// New settings for one that is loaded: fit, colours, speed.
    void Look(int n, WallpaperLook look);
    /// A loaded web page's settings as they are now.
    void Page(int n, DeskItem item);
    void Hold(int n, bool held);
    /// Shows it above the older one, fading (then <see cref="WallPlayer.Faded"/>) or at once.
    void Reveal(int n, bool fade);
    /// Takes it away and lets its file and decoder go.
    void Drop(int n);
    /// Puts a picture of the frame a held video stands on under it, and answers with <see cref="WallPlayer.Pictured"/>.
    void Picture(int n);
    /// Takes that picture away again, or stops making it: then there is no answer.
    void NoPicture(int n);
    /// Lets a video's file and decoder go; its picture stays, and where it was is kept.
    void LetGo(int n);
    /// Opens it again behind its picture, where it was. Answers as <see cref="Load"/> does.
    void Return(int n, bool held);
    /// Where a video is, in seconds; null when it has no clock.
    double? Position(int n);
    /// A web page whose web view Windows is still making, so the page was not even asked for yet; false for every other kind.
    bool Starting(int n);
}

/// <summary>
/// What is on the desktop and what happens next (lane n-wall-player; ui/desktop/desktop.js, the <c>#wall</c> part). At most the
/// one shown, the one it fades over and one that is still loading exist. Whatever goes wrong, everything is taken away and the
/// reason is told; what is seen then is the still picture of a web page that has one, or else Windows' own wallpaper.
/// A video that stood still for a minute is let go, with a picture of its frame in its place: the decoder of a 4K one holds some 230 MB.
/// One thread only (the UI thread).
/// </summary>
public sealed class WallPlayer : IDisposable
{
    public static readonly TimeSpan LoadWait = TimeSpan.FromSeconds(20), RetryWait = TimeSpan.FromSeconds(1.5), RetryGap = TimeSpan.FromSeconds(60), MoveWait = TimeSpan.FromSeconds(5), StillWait = TimeSpan.FromSeconds(60);
    public const string NoFrame = "it did not show a single frame within 20 seconds", NoPage = "the page did not finish loading within 20 seconds";
    public const string NoKind = "this version of Mantle cannot show this kind of wallpaper, so the desktop shows Windows' own wallpaper";
    public const string Stuck = "it did not move again after a pause";

    /// A video's player: there, there while its picture is made, let go, or opening again behind the picture.
    enum Body { Here, Pictured, Away, Returning }

    sealed class Slot
    {
        public required int N; public required DeskItem Item; public required string Key;
        public bool Held;
        /// The still picture of a web page that broke: its card already says why, so it has nothing to say.
        public bool Still;
        /// It got its one longer wait for the web view.
        public bool Longer;
        public Body Body;
        public double Asked;
        public bool Video => Item.Type == WallpaperKinds.Video;
    }

    readonly IWallScreen _screen;
    readonly Func<TimeSpan, Action, IDisposable> _after;
    readonly Func<double> _nowMs;
    readonly Action<string, string, string> _said;
    readonly Action<string>? _log;
    Slot? _top, _under, _coming;
    IDisposable? _load, _retry, _move, _rest, _return;
    DeskWallpaper? _desk;
    int _pick, _n, _w, _h;
    double _scale = 1;
    bool _visible, _gone;
    (string Id, string File, int Pick)? _failed;
    bool _noStill;
    string _retryId = "";
    double _retryAt = double.NegativeInfinity;

    /// <param name="after">a one-shot timer on this thread</param>
    /// <param name="said">id, state (loading, playing, ready, error, note), reason</param>
    public WallPlayer(IWallScreen screen, Func<TimeSpan, Action, IDisposable> after, Func<double> nowMs, Action<string, string, string> said, Action<string>? log = null)
        => (_screen, _after, _nowMs, _said, _log) = (screen, after, nowMs, said, log);

    /// The one that is seen now, or null: Windows' own.
    public DeskItem? Showing => _top?.Item;
    /// <see cref="Showing"/> became another one, or none.
    public event Action? Changed;
    /// How many are loaded (never more than three).
    public int Loaded => (_top != null ? 1 : 0) + (_under != null ? 1 : 0) + (_coming != null ? 1 : 0);

    /// <summary>What the desktop should show (<see cref="WallpaperOwner.Now"/>).</summary>
    public void Apply(DeskWallpaper desk, int pick) { (_desk, _pick) = (desk, pick); Sync(); }

    /// <summary>The layer is shown, or hidden: a hidden one plays nothing and keeps nothing.</summary>
    public void Visible(bool on) { if (_visible != on) { _visible = on; Sync(); } }

    /// <summary>The layer's size in pixels. A picture was decoded for the old one, so it is decoded again, without a fade.</summary>
    public void Resized(int w, int h, double scale) { if ((_w, _h, _scale) != (w, h, scale)) { (_w, _h, _scale) = (w, h, scale); if (_top is { } t) Anew(t); Sync(); } }

    string Key(DeskItem i) => i.Type == WallpaperKinds.Picture ? $"{i.Id}|{i.File}|{i.Look.Fit}|{_w}x{_h}@{_scale}" : $"{i.Id}|{i.File}";

    void Sync()
    {
        if (_gone) return;
        if (_desk is not { Ok: true, Item: { } item } d || !_visible || d.Unload) {
            if (_desk is { Unload: true }) (_failed, _noStill) = (null, false);   // after a rest a failed one gets another go
            Clear(); return;
        }
        bool still = false;
        if (_failed is { } f) {
            if (f != (item.Id, item.File, _pick)) (_failed, _noStill) = (null, false);
            else if (item is { Type: WallpaperKinds.Web, StillFile: { } file } && !_noStill) (item, still) = (item with { Type = WallpaperKinds.Picture, File = file, Look = WallpaperLook.Plain }, true);
            else return;
        }
        if (item.Type is not (WallpaperKinds.Picture or WallpaperKinds.Gif or WallpaperKinds.Video or WallpaperKinds.Web)) { Fail(item, NoKind, still); return; }
        if (_w < 1 || _h < 1) return;   // the layer has no size yet; Resized follows
        string key = Key(item);
        if (_retry != null) { if (_retryId == item.Id) return; StopRetry(); }
        if (_top?.Key == key) { DropComing(); Settle(_top, item, d.Paused); return; }
        if (_coming?.Key == key) { Settle(_coming, item, d.Paused); if (_top != null) Hold(_top, d.Paused); return; }
        Load(item, key, d.Paused, still);
    }

    void Load(DeskItem item, string key, bool held, bool still)
    {
        DropComing();
        EndFade();
        bool again = _top?.Item.Id == item.Id && _top.Item.File == item.File;   // the same one, decoded for another size
        _coming = new Slot { N = ++_n, Item = item, Key = key, Held = held, Still = still };
        if (!again && !still) _said(item.Id, "loading", "");
        if (_coming is not { } c) return;
        WatchLoad(c);
        _screen.Load(c.N, item, held);
    }

    /// A paused one may take as long as it likes: its 20 seconds start when it is let go on. A web page whose web view is not
    /// even there after them (a slow PC, just started) gets them once more.
    void WatchLoad(Slot s)
    {
        _load?.Dispose(); _load = null;
        if (!s.Held) _load = _after(LoadWait, () => {
            _load = null;
            if (_coming != s) return;
            bool web = s.Item.Type == WallpaperKinds.Web;
            if (web && !s.Longer && _screen.Starting(s.N)) {
                s.Longer = true;
                _log?.Invoke($"wallpaper {s.Item.Id}: its web view is still being made after {LoadWait.TotalSeconds:0} s, so it gets {LoadWait.TotalSeconds:0} s more");
                WatchLoad(s);
            }
            else Fail(s.Item, web ? NoPage : NoFrame, s.Still);
        });
    }

    void Settle(Slot s, DeskItem item, bool held)
    {
        if (item.Type == WallpaperKinds.Web) _screen.Page(s.N, item);   // it does its own colours, from its settings
        else if (s.Item.Look != item.Look) { _screen.Look(s.N, item.Look); Anew(s); }
        s.Item = item;
        Hold(s, held);
    }

    void Hold(Slot s, bool held)
    {
        if (s.Held == held) return;
        s.Held = held;
        if (held && s == _top) EndFade();
        if (s.Body == Body.Away) { Return(s); return; }
        if (s.Body == Body.Pictured) { s.Body = Body.Here; _screen.NoPicture(s.N); }
        if (s.Body == Body.Returning) { s.Asked = _nowMs(); _screen.Hold(s.N, held); WatchReturn(s); return; }
        _screen.Hold(s.N, held);
        Rest();
        if (s == _coming) { WatchLoad(s); return; }
        _move?.Dispose(); _move = null;
        if (held || !s.Video || _screen.Position(s.N) is not { } at) return;
        _move = _after(MoveWait, () => { _move = null; if (_top == s && !s.Held && _screen.Position(s.N) is { } now && now == at) Failed(s.N, Stuck); });
    }

    // ---- a video that stands still is let go

    /// Its minute starts now, if it stands still; whatever moved it starts the minute anew.
    void Rest()
    {
        _rest?.Dispose(); _rest = null;
        if (_top is not { Video: true, Held: true, Body: Body.Here } s) return;
        _rest = _after(StillWait, () => {
            _rest = null;
            if (_top != s || !s.Held || s.Body != Body.Here) return;
            s.Body = Body.Pictured;
            _screen.Picture(s.N);
        });
    }

    /// <summary>The picture of its frame is on the screen, under it; or there is none (<paramref name="why"/>), and then the player stays.</summary>
    public void Pictured(int n, string? why)
    {
        if (_top is not { Body: Body.Pictured } s || s.N != n) return;
        if (why != null) {
            s.Body = Body.Here;                         // tried again the next time it stands still
            _log?.Invoke($"wallpaper {s.Item.Id}: stands still, but is not let go: {why}");
            return;
        }
        s.Body = Body.Away;
        _screen.LetGo(n);
        _log?.Invoke($"wallpaper {s.Item.Id}: let go after {StillWait.TotalSeconds:0} s standing still");
    }

    /// Its picture is no longer right (other settings, another size): the video itself has to show it.
    void Anew(Slot s)
    {
        if (s.Body == Body.Away) Return(s);
        else if (s.Body == Body.Pictured) { s.Body = Body.Here; _screen.NoPicture(s.N); Rest(); }
    }

    void Return(Slot s)
    {
        (s.Body, s.Asked) = (Body.Returning, _nowMs());
        WatchReturn(s);
        _screen.Return(s.N, s.Held);
    }

    /// As with a load, one that stands still may take as long as it likes: its picture is there.
    void WatchReturn(Slot s)
    {
        _return?.Dispose(); _return = null;
        if (!s.Held) _return = _after(LoadWait, () => { _return = null; if (_top == s && s.Body == Body.Returning) Failed(s.N, NoFrame); });
    }

    void Returned(Slot s)
    {
        _return?.Dispose(); _return = null;
        s.Body = Body.Here;
        _screen.NoPicture(s.N);
        _log?.Invoke($"wallpaper {s.Item.Id}: {(s.Held ? "there again, standing still," : "playing again")} {_nowMs() - s.Asked:0} ms after it was asked");
        Rest();
    }

    void NoRest()
    {
        _rest?.Dispose(); _rest = null;
        _return?.Dispose(); _return = null;
    }

    /// <summary>Its first frame is there.</summary>
    public void Drawn(int n)
    {
        if (_top is { Body: Body.Returning } r && r.N == n) { Returned(r); return; }
        if (_coming is not { } c || c.N != n) return;
        NoRest();
        _load?.Dispose(); _load = null;
        _move?.Dispose(); _move = null;
        bool again = _top is { } t && t.Item.Id == c.Item.Id && t.Item.File == c.Item.File, fade = !c.Held && !again;
        (_under, _top, _coming) = (_top, c, null);
        _screen.Reveal(n, fade);
        if (!fade) EndFade();
        Rest();
        if (!again && !c.Still) _said(c.Item.Id, c.Video ? "playing" : "ready", "");
        Changed?.Invoke();
    }

    /// <summary>Its fade is over: the one under it can go.</summary>
    public void Faded(int n) { if (_top?.N == n && _under is { } u) { _under = null; _screen.Drop(u.N); } }

    void EndFade()
    {
        if (_under is not { } u) return;
        _under = null;
        if (_top != null) _screen.Reveal(_top.N, false);
        _screen.Drop(u.N);
    }

    /// <summary>It could not be loaded, or it broke. A video that was playing gets one new start, at most one a minute.</summary>
    public void Failed(int n, string reason)
    {
        if (_top is { } t && t.N == n && t.Video) Again(t, reason);
        else if (_top?.N == n) Fail(_top.Item, reason, _top.Still);
        else if (_coming?.N == n) Fail(_coming.Item, reason, _coming.Still);
        else if (_under?.N == n) EndFade();
    }

    /// <summary>Windows reset the graphics card: whatever was drawn is gone. It comes back once by itself.</summary>
    public void Reset(string reason) { if (_top is { } t) Again(t, reason); }

    void Again(Slot s, string reason)
    {
        double now = _nowMs();
        if (_retryId == s.Item.Id && now - _retryAt < RetryGap.TotalMilliseconds) { Fail(s.Item, reason, s.Still); return; }
        Clear();
        (_retryId, _retryAt) = (s.Item.Id, now);
        _retry = _after(RetryWait, () => { _retry = null; Sync(); });
    }

    void Fail(DeskItem item, string reason, bool still)
    {
        if (still) _noStill = true; else (_failed, _noStill) = ((item.Id, item.File, _pick), false);
        Clear();
        if (!still) _said(item.Id, "error", reason);
        if (item.Type == WallpaperKinds.Web) Sync();
    }

    void StopRetry() { _retry?.Dispose(); _retry = null; }

    void DropComing()
    {
        _load?.Dispose(); _load = null;
        if (_coming is { } c) { _coming = null; _screen.Drop(c.N); }
    }

    void Clear()
    {
        StopRetry();
        NoRest();
        _move?.Dispose(); _move = null;
        DropComing();
        var (top, under) = (_top, _under);
        _top = _under = null;
        if (under != null) _screen.Drop(under.N);
        if (top != null) { _screen.Drop(top.N); Changed?.Invoke(); }
    }

    public void Dispose() { Clear(); _gone = true; Changed = null; }
}
