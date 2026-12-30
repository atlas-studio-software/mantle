using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Look;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>
/// The wallpaper the library plays, as the glass wants it. <paramref name="Signature"/> is <see cref="GlassStill.Signature"/>.
/// <paramref name="Resting"/>: why a game rests it, else null.
/// </summary>
public sealed record GlassWall(DesktopPick Pick, bool Ok, bool Starting, string? Resting, string Signature)
{
    /// Which picture this is: another fit or other colours are another picture.
    public string Key => $"{Pick.Id}|{Pick.Type}|{Pick.Variant}";

    /// <summary>What <paramref name="w"/> plays now, or null: nothing is picked, or it has not loaded.</summary>
    public static GlassWall? Of(Wallpapers w, WallpaperSource source)
    {
        if (!w.Library.Loaded || w.Current().Item is not { } i) return null;
        return source.Current().Pick is { } p && p.Id == i.Id ? new(p, i.Ok, source.NotYet() is { Starting: true }, w.RestingWhy, GlassStill.Signature(w.State())) : null;
    }
}

/// <summary>The still in look sync's record: the wallpaper it is of, and its key (another key = another picture).</summary>
public sealed record GlassShared(string Id, string Key);

/// <summary>What lies under the dark glass: look sync's still (<paramref name="Shared"/>), a JPEG of the library's, or nothing and why.</summary>
public sealed record GlassGot(bool Shared, string Key, byte[]? Jpeg, string Why)
{
    public static readonly GlassGot Record = new(true, "", null, "");
}

/// <summary>The keeper's state, without a picture, title or path.</summary>
public sealed record GlassReport(int Layers, string From, int Asks, int Changes, int LetGo, long LastMs, string Why);

public sealed class GlassKeeperOptions
{
    /// Makes the library's still of a pick; called through <see cref="Pool"/>.
    public required Func<DesktopPick, DesktopShot> Still { get; init; }
    /// Runs work off the UI thread.
    public required Action<Action> Pool { get; init; }
    /// Runs work on the UI thread.
    public required Action<Action> Post { get; init; }
    /// Runs work on the UI thread after a time.
    public required Action<TimeSpan, Action> Later { get; init; }
    /// Milliseconds that only go up.
    public required Func<long> Clock { get; init; }
    public Action<string> Log { get; init; } = _ => { };
}

/// <summary>
/// Which picture lies under the dark glass, for every dark layer together (lib/wall-still.js, lib/features/_wall-window.js). The still in
/// look sync's record is used when it is of the wallpaper the library plays; otherwise the library is asked, once, and its picture is
/// kept in memory while something dark is open. With no wallpaper picked it is the record's, which is then Windows' own.
/// UI thread only. Light layers never come here, so in light nothing is asked.
/// </summary>
public sealed class GlassKeeper(GlassKeeperOptions o)
{
    /// How long the record gets to follow a new wallpaper, in a run that shares it, before the library is asked for a second drawing.
    public static readonly TimeSpan Share = TimeSpan.FromSeconds(3);
    /// How long the picture is kept after the last dark layer went.
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(10);
    public const string Loading = "the wallpaper is still starting";

    readonly HashSet<object> _layers = [];
    GlassWall? _wall;
    GlassShared? _shared;
    string? _old;            // a record that is of the wallpaper but shows it as it was before, or will not open
    bool _shares;            // this run writes the record
    long _since, _asked = -86_400_000;
    GlassHas? _has;
    byte[]? _jpeg;
    GlassGot? _got;
    GlassChoice? _last;
    TaskCompletionSource<GlassGot>? _wait;
    int _turn, _gone;
    bool _asking;
    int _asks, _changes, _letGo;
    long _ms;

    /// The picture is another one, or there is none any more: layers that are up take it again.
    public event Action<string>? Changed;
    /// Nothing dark is open: whatever was made of the picture can go.
    public event Action? Dropped;

    public bool Open => _layers.Count > 0;
    /// The dark glass shows something else than the record, so a change of theme changes the picture.
    public bool Own => _wall != null && _got is not { Shared: true };
    /// Why there is no picture, or null.
    public string? Why => _got is { Shared: false, Jpeg: null } g ? g.Why : null;
    public string? Key => _got is { Jpeg: not null } g ? g.Key : null;

    public GlassReport Report => new(_layers.Count, _got switch {
        null => _wait != null ? "asking" : "nothing asked", { Shared: true } => "shared still", { Jpeg: not null } => "library", _ => "nothing",
    }, _asks, _changes, _letGo, _ms, Why ?? "");

    /// <summary>A layer shows dark glass now. Again for the same layer is nothing.</summary>
    public void Up(object layer) { if (_layers.Add(layer)) _gone++; }

    /// <summary>It does not any more: hidden, closed, or light.</summary>
    public void Down(object layer)
    {
        if (!_layers.Remove(layer) || _layers.Count > 0) return;
        int gone = ++_gone;
        o.Later(Keep, () => { if (gone == _gone && !Open) Drop(); });
    }

    void Drop()
    {
        _letGo++; _turn++;
        _asking = false; _jpeg = null; _has = null; _got = null; _last = null;
        End(new(false, "", null, "nothing dark is open"));
        Dropped?.Invoke();
    }

    /// <summary>What the library plays and what the record holds, after a change of either. Null <paramref name="wall"/>: nothing is picked.</summary>
    public void Moved(GlassWall? wall, GlassShared? shared, bool shares, string why)
    {
        bool another = wall?.Key != _wall?.Key, news = another || wall?.Signature != _wall?.Signature, record = shared != _shared;
        // the same wallpaper with another fit, and the record has not moved: it still shows the old one
        if (another && !record && _wall != null && wall != null && _wall.Pick.Id == wall.Pick.Id) _old = shared?.Key;
        if (another) _since = o.Clock();
        (_wall, _shared, _shares) = (wall, shared, shares);
        if (!another && !news && !record) return;
        if (another) { _turn++; _asking = false; }   // a newer wallpaper wins over the one that is being asked for
        if (!Open) { if (another) { _got = null; _has = null; _jpeg = null; _last = null; Missed(); } return; }
        Choose(news, why);
    }

    /// Nothing dark is open and no answer is coming any more: whoever waits is told, so the next dark layer asks afresh instead of waiting for ever.
    void Missed() => End(new(false, "", null, "nothing dark is open"));

    /// <summary>The record's still will not open: choose again without it.</summary>
    public void SharedFailed()
    {
        if (_wall == null || _shared == null || _old == _shared.Key || _got is not { Shared: true }) return;
        _old = _shared.Key;
        _since = o.Clock() - (long)Share.TotalMilliseconds;   // the record has had its time
        Choose(true, "the shared still could not be used");
    }

    /// <summary>The picture for a dark layer that is up. Known: the task is done already. Everyone who asks meanwhile gets the same one.</summary>
    public Task<GlassGot> Want()
    {
        if (_wait != null) return _wait.Task;
        if (_got == null || (Why != null && GlassStill.AskAgain(false, TimeSpan.FromMilliseconds(o.Clock() - _asked), _last))) Choose(false, "asked");
        return _got != null && _wait == null ? Task.FromResult(_got) : (_wait ??= new()).Task;
    }

    void Choose(bool changed, string why)
    {
        if (_wall is not { } w) { _turn++; _asking = false; _last = null; Give(GlassGot.Record, why); return; }
        (string, string)? shared = _shared != null && _shared.Id == w.Pick.Id && _shared.Key != _old ? (w.Key, _shared.Key) : null;
        // the picture there is, else the record's: only without either is anything drawn
        var c = GlassStill.Choose(PlayerStill.None, w.Resting ?? "the desktop plays none", _has, w.Key, w.Ok, shared, windows: false);
        if (c.From == GlassFrom.Nothing && w.Starting) c = GlassStill.Choose(PlayerStill.Loading, Loading, _has, w.Key, w.Ok, shared, windows: false);
        else if (c.From == GlassFrom.Nothing && w.Resting == null) {
            long left = _shares ? (long)Share.TotalMilliseconds - (o.Clock() - _since) : 0;
            if (left > 0) { _wait ??= new(); int t = ++_turn; o.Later(TimeSpan.FromMilliseconds(left), () => { if (t != _turn) return; if (Open) Choose(true, why); else Missed(); }); }
            else Ask(w, why, changed);
            return;
        }
        _turn++; _asking = false;
        Settle(c, w, why);
    }

    void Settle(GlassChoice c, GlassWall w, string why)
    {
        _last = c;
        if (c.From == GlassFrom.Nothing) { _has = null; _jpeg = null; }
        Give(c.From switch {
            GlassFrom.Shared => GlassGot.Record,
            GlassFrom.Kept or GlassFrom.Player when _jpeg != null => new(false, "wall|" + w.Key + "|" + _has!.Key, _jpeg, ""),
            _ => new(false, "", null, c.Reason),
        }, why);
    }

    void Ask(GlassWall w, string why, bool changed)
    {
        if (_asking && !changed) return;
        _asking = true; _wait ??= new(); _asks++;
        int turn = ++_turn;
        long t0 = _asked = o.Clock();
        o.Pool(() => {
            DesktopShot s;
            try { s = o.Still(w.Pick); } catch (Exception e) { s = DesktopShot.Fail("asking for the wallpaper picture failed (" + PlatformWords.Why(e) + ")"); }
            o.Post(() => {
                if (turn != _turn) return;   // another wallpaper, or nothing dark is open any more
                _asking = false;
                _ms = o.Clock() - t0;
                bool ok = s is { Ok: true, Jpeg.Length: > 0 };
                var c = GlassStill.Choose(ok ? PlayerStill.Drawn : PlayerStill.Unreadable, Clean(s.Reason, w.Pick.Title), _has, w.Key, w.Ok, null, windows: false);
                if (ok) { _jpeg = s.Jpeg; _has = new(GlassFrom.Player, _asks.ToString(System.Globalization.CultureInfo.InvariantCulture), w.Key); }
                Settle(c, w, why);
            });
        });
    }

    void Give(GlassGot g, string why)
    {
        bool first = _got == null, other = _got != g;
        _got = g;
        // the record's still was used all along and has no more need of a drawing of its own
        if (g.Shared) { _jpeg = null; _has = null; }
        if (other) {
            _changes++;
            o.Log($"the glass now shows {(g.Shared ? "the shared still" : g.Jpeg != null ? $"the library's still ({g.Jpeg.Length / 1024} KB, made in {_ms} ms)" : "no picture: " + g.Why)} ({why})");
        }
        End(g);
        if (other && !first) Changed?.Invoke(why);   // the first answer goes to the layers that asked for it
    }

    void End(GlassGot g) { var w = _wait; _wait = null; w?.TrySetResult(g); }

    /// <summary>The reason without a path or the wallpaper's title: it goes into the log.</summary>
    public static string Clean(string? reason, string? title)
    {
        string r = WallpaperPaths.Scrub(string.IsNullOrEmpty(reason) ? "no reason came back" : reason);
        if (string.IsNullOrEmpty(title)) return r;
        r = r.Replace("\"" + title + "\"", "the wallpaper", StringComparison.Ordinal);
        return title.Length < 4 ? r : r.Replace(title, "the wallpaper", StringComparison.Ordinal);
    }
}
