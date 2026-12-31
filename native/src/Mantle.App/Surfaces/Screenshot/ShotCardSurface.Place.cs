using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Corners;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Screenshot;

// Where the card stands: the bottom right corner of the main screen's work area, 12 DIP in, as if there were no bar; 12
// above the bar's pill while that is up, on the hidden pill while it is not, 12 above a pop-up of the bar that is open over it
// (SHOT-116..118, 402..409; the rule: ShotCardPlace). It glides with the bar as every pop-up of the bar's corner does
// (BarFollow): a render transform inside the window, which hit testing and UI Automation both follow; the window itself never
// moves for the bar, only its shadow's does.
internal sealed partial class ShotCardSurface
{
    const double MinW = 240, MaxW = 372, MaxH = 320, Margin = ShotCardPlace.Margin;
    /// How far round the card its shadow reaches, fading out by there.
    const double Halo = 20;
    const int LandMs = 60, FollowMs = 60;
    const string CornerKey = "the screenshot card";

    readonly TranslateTransform _lift = new();
    DispatcherQueueTimer? _follow;
    BarFollower? _bar;
    DispatcherQueueTimerHandle? _landing, _unlaid;
    // DIP above the bare corner: with the bar up, with it hidden, where it is going, and the heights passed since it stood still
    double _s = 1, _reach, _rest, _liftTo, _low, _high;
    (int X, int Y, int W, int H) _shape;
    bool _flat;
    /// A pop-up of the bar holds it up; that pop-up is gone, but the pointer is on the card.
    bool _raised, _late;
    /// How things stood when it last took its place: the bar's pop-up, the bar, and whether it waited for the pointer (Why).
    Win32.RECT? _popWas;
    bool _upWas, _waited;
    readonly Slip _slip = new();
    ClickThroughPicture? _shade;
    int _shadeW, _shadeH, _slides;   // 1: the card slides in, -1: out
    double _slideAt;
    bool _slideReduced, _slideDraws, _shadeSaid;
    Win32.RECT _work, _screen;
    string _shadowKey = "";

    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out Win32.RECT r);

    void Place()
    {
        var area = DisplayArea.Primary;
        if (area == null || area.WorkArea.Width <= 0) throw new SaidException("the main screen reports no size");
        var w = area.WorkArea; var o = area.OuterBounds;
        _work = new Win32.RECT { Left = w.X, Top = w.Y, Right = w.X + w.Width, Bottom = w.Y + w.Height };
        _screen = new Win32.RECT { Left = o.X, Top = o.Y, Right = o.X + o.Width, Bottom = o.Y + o.Height };
        var at = new Win32.POINT { X = w.X + w.Width - 1, Y = w.Y + w.Height - 1 };
        _s = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(at, 2 /* NEAREST */), 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
        // nothing on screen yet: straight to its height, and no shape until the card is laid out (nothing swallows a click)
        if (!_visible) { _landing?.Dispose(); _landing = null; Shape(0, 0, 0, 0); }
        Aim();
        MoveWindow();
        _lift.Y = _flat ? 0 : -LiftNow;
        _parts?.Mark("the window placed");
        _root.UpdateLayout();
        _parts?.Mark("UpdateLayout");
        Settle();
        Follow();
    }

    void MoveWindow()
    {
        double w = Halo + MaxW + Margin, h = (_work.Bottom - _work.Top) / _s;
        if (_flat) h = Halo + Math.Max(1, _cardEl.ActualHeight) + Margin;
        int pw = Math.Min(Px(w), _work.Right - _work.Left), ph = Math.Min(Px(h), _work.Bottom - _work.Top);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, _work.Right - pw, _work.Bottom - ph - (_flat ? Px(LiftNow) : 0), pw, ph, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
    }

    int Px(double dip) => (int)Math.Round(dip * _s);

    /// The card has a size (its first, or another one: "Path copied", a warning, Saved): shape, shadow, glass and corner follow.
    void Settle()
    {
        if (_card == null || _win == null || _cardEl.ActualWidth <= 0 || _cardEl.ActualHeight <= 0) return;
        Aim();   // another width can reach under the pill, or no longer
        if (_flat) MoveWindow(); else _lift.Y = -LiftNow;
        ShapeFor(_low, _high);
        Shadow();
        PutShade();
        double w = _cardEl.ActualWidth, h = _cardEl.ActualHeight;
        double x = (_work.Right - _screen.Left) / _s - Margin - w, y = (_work.Bottom - _screen.Top) / _s - Margin - h;
        _lev?.Place((_screen.Right - _screen.Left) / _s, (_screen.Bottom - _screen.Top) / _s, x, y - _liftTo, w, h, _dark);
        CornerOccupants.Live.Set(CornerKey, (x + _screen.Left / _s, y + _screen.Top / _s, w, h), _reach, _rest);
        if (_ctx.Test) _ctx.Log.Line(FormattableString.Invariant($"placed: card {w:0}x{h:0} DIP, lift {_liftTo:0}, scale {_s:0.##}"));
    }

    /// A card WinUI never laid out has no shape, so it would be on screen for nobody: that is said, not left silent.
    void WatchLayout(int seq)
    {
        _unlaid?.Dispose();
        _unlaid = new DispatcherQueueTimerHandle(_ctx.Dispatcher, 1500, () =>
        {
            _unlaid?.Dispose(); _unlaid = null;
            if (_card?.Seq != seq || _shape.W > 0 || _flat && _cardEl.ActualHeight > 0) return;
            _ctx.Log.Line(FormattableString.Invariant($"#{seq}: the card is up but was not laid out in 1.5 s (card {_cardEl.ActualWidth:0}x{_cardEl.ActualHeight:0}, window {_root.ActualWidth:0}x{_root.ActualHeight:0}), so nothing of it can be seen"));
            Settle();
        });
    }

    /// The shape is the card, at every height between the two lifts (and where it slides in from, while it does), and one pixel
    /// round it: a shape has a hard edge, and the half-covered pixels of the card's round corners must not be cut off.
    void ShapeFor(double low, double high)
    {
        if (_flat) return;
        double rootW = _root.ActualWidth, rootH = _root.ActualHeight, w = _cardEl.ActualWidth, h = _cardEl.ActualHeight;
        if (rootW <= 0 || rootH <= 0) return;
        double left = rootW - Margin - w, right = rootW - Margin;
        double top = rootH - Margin - high - h, bottom = rootH - Margin - low + (_slides != 0 ? SlidePx : 0);
        // not past the window: only the top gets there, for a card pushed up as far as there is room
        int x = Math.Max(0, Px(left) - 1), y = Math.Max(0, Px(top) - 1);
        Shape(x, y, Math.Min(Px(rootW), Px(right) + 1) - x, Math.Min(Px(rootH), Px(bottom) + 1) - y);
    }

    void Shape(int x, int y, int w, int h)
    {
        if (_flat || _shape == (x, y, w, h) && w > 0) return;
        bool first = _shape.W <= 0 && w > 0;
        _shape = (x, y, w, h);
        WindowKinds.ClipToShape(_hwnd, x, y, w, h, Px(LevitateTokens.CardRadius) + 1);
        if (!first) return;
        // read back once from Windows: a shape that did not take would put an invisible window over the corner
        if (GetWindowRgnBox(_hwnd, out var r) > 0 && Math.Abs(r.Right - r.Left - w) <= 2 && Math.Abs(r.Bottom - r.Top - h) <= 2) return;
        _flat = true;
        _ctx.Log.Line("Windows did not take the card's shape: the window is the card's own size and jumps with the bar instead");
        _lift.Y = 0;
        MoveWindow();
    }

    // ------------------------------------------------------------------ the bar

    /// How far up it stands at this moment.
    double LiftNow => BarFollow.Lift(_reach, _rest) + _slip.At(BarFollow.Now);

    /// How far up from the corner the card stands (ShotCardPlace), in whole pixels: the card, its shape and its shadow agree.
    (double Reach, double Hidden) Over(Win32.RECT? popup)
    {
        OsdRect Dip(double x, double y, double w, double h) => new(x / _s, y / _s, w / _s, h / _s);
        OsdRect? bar = BarFollow.Bar is { } b ? Dip(b.X, b.Y, b.Width, b.Height) : null;
        OsdRect? pop = popup is { } u ? Dip(u.Left, u.Top, u.Right - u.Left, u.Bottom - u.Top) : null;
        double wide = Math.Max(MinW, _cardEl.ActualWidth);   // MinW to MaxW; 0 before the first layout
        var (reach, rest) = ShotCardPlace.Over(Dip(_work.Left, _work.Top, _work.Right - _work.Left, _work.Bottom - _work.Top), wide, _cardEl.ActualHeight, bar, BarFollow.PillHeight / _s, pop);
        return (Px(reach) / _s, Px(rest) / _s);
    }

    /// Up for a pop-up of the bar at once. Down again too, but not from under the pointer: a press on the card closes the
    /// pop-up, and the button that was pressed has to be there still when the finger comes up. Then it waits for ComeDown.
    void TakePlace()
    {
        var bare = Over(null);
        var next = BarMotion.Popup is { } p ? Over(p) : bare;
        _late = _visible && _hover && _raised && BarMotion.Popup == null && bare.Reach < _reach;
        if (_late) { _rest = bare.Hidden; return; }
        _raised = next.Reach > bare.Reach;
        (_reach, _rest) = next;
    }

    /// The pointer left a card that a pop-up of the bar had pushed up: it goes where it belongs.
    void ComeDown()
    {
        if (!_late || !_visible || _leaving) return;
        _late = false;
        BarFollow.Popped();
    }

    /// Where the bar sends it from here, and the window's shape made to cover every height on the way BEFORE it moves.
    void Aim()
    {
        double was = LiftNow;
        TakePlace();
        string why = Why();
        if (!_visible) _slip.Start(0, 0);
        else if (BarFollow.Slides) { _slip.Start(0, 0); _slip.Start(was - LiftNow, BarFollow.Now); }
        double now = LiftNow, to = BarFollow.Target(_reach, _rest);
        double low = Math.Min(now, to), high = Math.Max(now, to);
        if (!_visible) { _low = low; _high = high; _liftTo = to; return; }
        if (_ctx.Test && Math.Abs(to - _liftTo) >= .5) _ctx.Log.Line(FormattableString.Invariant($"{why}: the card goes to {to:0} DIP above the corner"));
        _liftTo = to;
        if (low >= _low && high <= _high) return;
        _low = Math.Min(_low, low); _high = Math.Max(_high, high);
        ShapeFor(_low, _high);
    }

    /// What is different from the last time it took its place, for the test log. Asked every time, so that a change that did not
    /// move the card is not named for a later one.
    string Why()
    {
        var pop = BarMotion.Popup;
        var (popWas, upWas, waited) = (_popWas, _upWas, _waited);
        (_popWas, _upWas, _waited) = (pop, BarFollow.Up, _late);
        if (pop is { } p)
        {
            if (popWas is not { } q) return "a pop-up of the bar opened";
            if (p.Right - p.Left != q.Right - q.Left || p.Bottom - p.Top != q.Bottom - q.Top) return "a pop-up of the bar changed size";
            if (!p.Equals(q)) return "a pop-up of the bar moved";
        }
        else if (popWas != null) return "a pop-up of the bar closed";
        if (_upWas != upWas) return _upWas ? "the bar came up" : "the bar went";
        return waited && !_late ? "the pointer left the card, and the pop-up under it had closed" : "the card or the bar was measured again";
    }

    /// The bar comes or goes under it, or was measured again.
    void WithBar(bool measured)
    {
        if (_card == null || !_visible) return;
        if (measured) { Place(); if (!BarFollow.Slides) Land(); return; }
        Aim();
        if (_flat) MoveWindow(); else _lift.Y = -LiftNow;
        PutShade();
        if (!BarFollow.Moving) Land();
    }

    void Land()
    {
        // it stands still: the shape is the card's own again, once the last step is drawn
        _landing?.Dispose();
        _landing = new DispatcherQueueTimerHandle(_ctx.Dispatcher, LandMs, () => { _landing = null; if (BarFollow.Moving) return; _low = _high = _liftTo; Settle(); });
    }

    /// Looks at the pointer, and at the bar's window over it, while a card is up and only then.
    void Follow()
    {
        if (_follow == null)
        {
            _follow = _ctx.Dispatcher.CreateTimer();
            _follow.Interval = TimeSpan.FromMilliseconds(FollowMs);
            _follow.IsRepeating = true;
            _follow.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                if (_card == null) return;
                if (BarFollow.Up && _reach > 0) OverTheBar();
                _shade?.Under(_hwnd);
                CheckHover();
            };
        }
        _follow.Start();
        (_bar ??= new BarFollower("the screenshot card", WithBar)).On = true;
    }

    /// The bar puts its own window at the very top when it comes up, and that window reaches 56 DIP above the pill (its
    /// shadow's room): it would lie over the lower half of the card and take the clicks meant for its buttons. Only the bar:
    /// a panel or a menu that opens over the card stays over it.
    void OverTheBar()
    {
        double x = _work.Right - (Margin + _cardEl.ActualWidth / 2) * _s, y = _work.Bottom - (Margin + _liftTo + 4) * _s;
        IntPtr top = RootAt(new Win32.POINT { X = (int)x, Y = (int)y });
        if (top == _hwnd || top == IntPtr.Zero || Win32.WindowText(top) != "Mantle bar") return;
        Win32.GetWindowThreadProcessId(top, out uint pid);
        if (pid != (uint)Environment.ProcessId) return;
        const uint f = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, f);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0, f);
        if (_ctx.Test) _ctx.Log.Line("the bar's window lay over the card: the card is on top again");
    }

    static IntPtr RootAt(Win32.POINT p)
    {
        IntPtr h = FrameNative.WindowFromPoint(p);
        return h == IntPtr.Zero ? h : Win32.GetAncestor(h, 2 /* GA_ROOT */);
    }

    void StopFollow()
    {
        _follow?.Stop();
        if (_bar != null) _bar.On = false;
        _landing?.Dispose(); _landing = null;
        _raised = _late = _waited = false;
        StopSliding();
        CornerOccupants.Live.Set(CornerKey, null);
    }

    // ------------------------------------------------------------------ the shadow

    /// The float shadow round the card, one bitmap per card size, made off the UI thread.
    void Shadow()
    {
        double w = _cardEl.ActualWidth, h = _cardEl.ActualHeight, s = _s;
        int wp = (int)Math.Ceiling((w + 2 * Halo) * s), hp = (int)Math.Ceiling((h + 2 * Halo) * s);
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (key == _shadowKey || _shade == null) return;
        _shadowKey = key;
        var dq = _ctx.Dispatcher;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, new[] { new CssShadow.Box(Halo, Halo, w, h, LevitateTokens.CardRadius) }, LevitateShadow.Float);
            Fade(px, wp, hp, s);
            dq.PostUi("the screenshot card's shadow", () =>
            {
                if (key != _shadowKey || _win == null || _shade == null) return;
                bool ok = _shade.Picture(px, wp, hp);
                (_shadeW, _shadeH) = ok ? (wp, hp) : (0, 0);
                if (!ok) { ShadeFailed("it could not be made"); return; }
                PutShade();
            });
        });
    }

    /// Where the card is at this moment, as strong as the card is, right under it.
    void PutShade()
    {
        if (_shade == null || _shadeW == 0 || !_visible || _card == null) return;
        var (alpha, dy) = Sliding();
        int x = _work.Right - Px(Margin - Halo) - _shadeW, y = _work.Bottom - Px(Margin - Halo + LiftNow - dy) - _shadeH;
        if (!_shade.Put(x, y, alpha, _hwnd)) { _shade.Hide(); ShadeFailed("Windows did not draw it"); }
    }

    void ShadeFailed(string why)
    {
        if (_shadeSaid) return;
        _shadeSaid = true;
        _ctx.Log.Line("the card has no shadow: " + why);
    }

    /// The card slides in (1) or out (-1) on composition; its shadow goes the same way, a frame at a time. 0: it just stands.
    void ShadeSlides(int way)
    {
        StopSliding();
        (_slides, _slideAt, _slideReduced) = (way, BarFollow.Now, LevitateMotion.Reduced());
        ShapeFor(_low, _high);
        PutShade();
        if (way == 0) return;
        _slideDraws = true;
        CompositionTarget.Rendering += SlideFrame;
    }

    void SlideFrame(object? sender, object e)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        PutShade();
        if (BarFollow.Now - _slideAt < (_slideReduced ? ReducedMs : _slides > 0 ? SlideInMs : SlideOutMs) + LandMs) return;
        if (_slides < 0) { StopDrawing(); return; }   // it stays gone until the window is hidden
        StopSliding();
        ShapeFor(_low, _high);
    }

    void StopDrawing()
    {
        if (!_slideDraws) return;
        _slideDraws = false;
        CompositionTarget.Rendering -= SlideFrame;
    }

    void StopSliding() { StopDrawing(); _slides = 0; }

    /// The same two tracks SlideIn and SlideOut play on the card.
    (double Alpha, double Dy) Sliding()
    {
        if (_slides == 0) return (1, 0);
        double t = BarFollow.Now - _slideAt;
        double seen = LevitateTokens.Ease.Y(t / (_slideReduced ? ReducedMs : _slides > 0 ? FadeInMs : SlideOutMs));
        double way = LevitateTokens.Ease.Y(t / (_slides > 0 ? SlideInMs : SlideOutMs));
        return _slides > 0 ? (seen, _slideReduced ? 0 : SlidePx * (1 - way)) : (1 - seen, _slideReduced ? 0 : SlidePx * way);
    }

    static void Fade(byte[] px, int w, int h, double s)
    {
        // right and below it ends after 12 DIP (the card's own margin): the edge of the screen, or another screen, is there
        double near = (Halo - Margin) * s, run = 10 * s;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double d = Math.Min(Math.Min(x, y), Math.Min(w - near - x, h - near - y));
                double k = Math.Clamp(d / run, 0, 1);
                if (k >= 1) continue;
                k = k * k * (3 - 2 * k);
                int i = (y * w + x) * 4;
                for (int c = 0; c < 4; c++) px[i + c] = (byte)(px[i + c] * k);
            }
    }

    /// Only while a card is up: whether the pointer is on the card, looked at and not only heard. A card that comes up, grows
    /// or glides under a resting pointer (or out from under it) gets no enter and no leave from Windows.
    void CheckHover()
    {
        if (!FrameNative.GetCursorPos(out var p)) return;
        double right = _work.Right / _s - Margin, bottom = _work.Bottom / _s - Margin + _lift.Y - (_flat ? LiftNow : 0);
        double x = p.X / _s, y = p.Y / _s;
        SetHover(x >= right - _cardEl.ActualWidth && x < right && y >= bottom - _cardEl.ActualHeight && y < bottom && RootAt(p) == _hwnd);
    }
}
