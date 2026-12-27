using System;

namespace Mantle.Core.Features.Switcher;

/// <summary>
/// The "could not switch" notice (SWI-113, SWI-118, SWI-119, SWI-121; lib/switcher.js notice, hideNotice): the switcher's own
/// window, small, near the bottom of the monitor the Alt+Tab was on. Drawn while parked, put on screen once it has really
/// drawn, taken down after 4.5 s, by a click, by a newer one, or the moment an Alt+Tab opens. It never takes the focus, and a
/// notice that cannot be shown is a line in the log (no title), never an error for the switch.
/// </summary>
public sealed partial class SwitcherSessions
{
    public const int NoticeMs = 4500, NoticeUpDip = 120;

    sealed class Note
    {
        public long Id;
        public double WinW, WinH;
        public PhysRect Rect;
        public ParkPlace Park;
        public double HideAt;
        public bool Shown;
    }

    Note? _note;
    long _noteIds;

    /// When the notice up now comes down (the owner's clock ms); null = none up.
    public double? NoticeHideAt => _note?.HideAt;
    /// The notice up or being drawn (0 = none) and whether it is on screen.
    public (long Id, bool Shown) Notice => _note is { } n ? (n.Id, n.Shown) : (0, false);

    /// <summary>Say it. Null when it is on its way, else the words why not (logged too).</summary>
    public string? ShowNotice(NoticeText text, PhysRect? on, double now, bool pageReady, string? pageReason)
    {
        HideNotice("a newer notice");
        string? no = !_w.Alive ? "there is no switcher window" : _test ? "test mode" : Current is not null ? "an Alt+Tab is open"
            : !pageReady ? (string.IsNullOrEmpty(pageReason) ? "the switcher is not ready" : pageReason) : null;
        if (no is null)
        {
            var mon = on ?? _w.PrimaryMon;
            double scale = _w.ScaleFor(mon);
            if (!(scale > 0) || !double.IsFinite(scale)) scale = 1;
            var lay = SwitcherLayout.Notice();
            int w = (int)Math.Round(lay.W * scale), h = (int)Math.Round(lay.H * scale);
            var n = new Note
            {
                Id = ++_noteIds, WinW = lay.W, WinH = lay.H, HideAt = now + NoticeMs,
                Rect = new PhysRect((int)Math.Round(mon.X + (mon.W - w) / 2.0), (int)Math.Round(mon.Y + mon.H - h - NoticeUpDip * scale), w, h),
                Park = ParkSpot(mon, w, h, scale),
            };
            var how = SizeParked(mon, n.Park, w, h);
            if (how is null)
            {
                _note = n;
                _w.Send("switcher.notice", new SwitcherNoticeMsg(n.Id, text.Title, text.Text, n.WinW, n.WinH, mon, n.Rect));
                return null;
            }
            no = $"the switcher window could not be sized ({how})";
        }
        Log($"a \"could not switch\" notice was not shown ({no})");
        return no;
    }

    /// <summary><c>switcher.painted {notice}</c>: it has drawn, so it comes on screen. "stale" for one already taken down,
    /// "waiting" while the page's size is not the window's.</summary>
    public string? NoticePainted(long id, double vw, double vh)
    {
        if (_note is not { } n || n.Id != id) return "stale";
        if (!(Math.Abs(vw - n.WinW) <= 1.5) || !(Math.Abs(vh - n.WinH) <= 1.5))
            return $"waiting: the page is {Fmt(vw)}x{Fmt(vh)}, the window is going to {Fmt(n.WinW)}x{Fmt(n.WinH)}";
        if (n.Shown) return null;
        var how = PlaceTracked(n.Rect.X, n.Rect.Y, 0, 0, true);
        if (how is not null)
        {
            Log($"a \"could not switch\" notice was not shown ({how})");
            HideNotice("it could not come on screen");
            return null;
        }
        n.Shown = true;
        return null;
    }

    /// <summary>Take it down: parked first, then emptied. True when one was up.</summary>
    public bool HideNotice(string why)
    {
        if (_note is not { } n) return false;
        _note = null;
        if (!_w.Alive) return true;
        if (n.Shown && PlaceTracked(n.Park.X, n.Park.Y, 0, 0, false) is { } how)
            Log($"the \"could not switch\" notice could not be parked ({why}): {how}");
        _w.Send("switcher.notice.end", new SwitcherNoticeEndMsg(n.Id, why));
        return true;
    }

    void TickNotice(double now)
    {
        if (_note is { } n && now >= n.HideAt) HideNotice("it has been up long enough");
    }
}
