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
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Mantle.App.Surfaces.Screenshot;

// Where the card stands: the bottom right corner of the main screen's work area, 12 DIP in, as if there were no bar; and
// 12 above the bar's pill while that is up (SHOT-116..118, 402..409). The glide is a render transform inside the window,
// which hit testing and UI Automation both follow; the window itself never moves for the bar.
internal sealed partial class ShotCardSurface
{
    const double MinW = 240, MaxW = 372, MaxH = 320, Margin = 12, Reach = 96;
    /// How far round the card its window reaches (the shadow is drawn there, fading out by its edge).
    const double Halo = 20;
    const int UpMs = 336, DownMs = 300, DownLateMs = 60, FollowMs = 60;
    const string CornerKey = "the screenshot card";

    readonly TranslateTransform _lift = new();
    DispatcherQueueTimer? _follow;
    Storyboard? _glideBoard;
    DispatcherQueueTimerHandle? _glideEnd, _unlaid;
    double _s = 1, _liftTo, _liftFrom;
    (int X, int Y, int W, int H) _shape;
    bool _flat;
    Win32.RECT _work, _screen;
    string _shadowKey = "";

    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out Win32.RECT r);

    void Place()
    {
        var area = DisplayArea.Primary;
        if (area == null || area.WorkArea.Width <= 0) throw new InvalidOperationException("the main screen reports no size");
        var w = area.WorkArea; var o = area.OuterBounds;
        _work = new Win32.RECT { Left = w.X, Top = w.Y, Right = w.X + w.Width, Bottom = w.Y + w.Height };
        _screen = new Win32.RECT { Left = o.X, Top = o.Y, Right = o.X + o.Width, Bottom = o.Y + o.Height };
        var at = new Win32.POINT { X = w.X + w.Width - 1, Y = w.Y + w.Height - 1 };
        _s = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(at, 2 /* NEAREST */), 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
        double lift = LiftNow();
        if (!_visible)
        {
            // nothing on screen yet: straight to its place, and no shape until the card is laid out (nothing swallows a click)
            StopGlide();
            _liftFrom = _liftTo = lift;
            _lift.Y = _flat ? 0 : -lift;
            Shape(0, 0, 0, 0);
        }
        MoveWindow();
        if (_visible) GlideTo(lift);
        _root.UpdateLayout();
        Settle();
        Follow();
    }

    void MoveWindow()
    {
        double w = Halo + MaxW + Margin, h = Halo + MaxH + Reach + Margin;
        if (_flat) h = Halo + Math.Max(1, _cardEl.ActualHeight) + Margin;
        int pw = Math.Min(Px(w), _work.Right - _work.Left), ph = Math.Min(Px(h), _work.Bottom - _work.Top);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, _work.Right - pw, _work.Bottom - ph - (_flat ? Px(_liftTo) : 0), pw, ph, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
    }

    int Px(double dip) => (int)Math.Round(dip * _s);

    /// The card has a size (its first, or another one: "Path copied", a warning, Saved): shape, shadow, glass and corner follow.
    void Settle()
    {
        if (_card == null || _win == null || _cardEl.ActualWidth <= 0 || _cardEl.ActualHeight <= 0) return;
        if (_flat) MoveWindow();
        ShapeFor(Math.Min(_liftFrom, _liftTo), Math.Max(_liftFrom, _liftTo));
        Shadow();
        double w = _cardEl.ActualWidth, h = _cardEl.ActualHeight;
        double x = (_work.Right - _screen.Left) / _s - Margin - w, y = (_work.Bottom - _screen.Top) / _s - Margin - h;
        _lev?.Place((_screen.Right - _screen.Left) / _s, (_screen.Bottom - _screen.Top) / _s, x, y - _liftTo, w, h, _dark);
        CornerOccupants.Live.Set(CornerKey, (x + _screen.Left / _s, y + _screen.Top / _s, w, h), PillLift ?? 0, 0);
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

    /// The shape covers the card at every height between the two lifts, with the halo round it.
    void ShapeFor(double low, double high)
    {
        if (_flat) return;
        double rootW = _root.ActualWidth, rootH = _root.ActualHeight, w = _cardEl.ActualWidth, h = _cardEl.ActualHeight;
        if (rootW <= 0 || rootH <= 0) return;
        double left = rootW - Margin - w - Halo, right = rootW;
        double top = rootH - Margin - high - h - Halo, bottom = rootH - low;
        Shape(Px(left), Px(top), Px(right - left), Px(bottom - top));
    }

    void Shape(int x, int y, int w, int h)
    {
        if (_flat || _shape == (x, y, w, h) && w > 0) return;
        bool first = _shape.W <= 0 && w > 0;
        _shape = (x, y, w, h);
        WindowKinds.ClipToShape(_hwnd, x, y, w, h, Px(LevitateTokens.CardRadius + Margin));
        if (!first) return;
        // read back once from Windows: a shape that did not take would put an invisible window over the corner
        if (GetWindowRgnBox(_hwnd, out var r) > 0 && Math.Abs(r.Right - r.Left - w) <= 2 && Math.Abs(r.Bottom - r.Top - h) <= 2) return;
        _flat = true;
        _ctx.Log.Line("Windows did not take the card's shape: the window is the card's own size and jumps with the bar instead");
        StopGlide(); _lift.Y = 0;
        MoveWindow();
    }

    // ------------------------------------------------------------------ the bar

    double? PillLift;

    /// How far up from the corner the card has to stand: 12 above the pill when the bar is up and reaches under it.
    double LiftNow()
    {
        PillLift = null;
        if (OsdSurface.BarPill() is not { } pill) return 0;
        double right = _work.Right - Margin * _s, bottom = _work.Bottom - Margin * _s;
        double wide = Math.Max(MinW, _cardEl.ActualWidth);                                             // MinW to MaxW; 0 before the first layout
        if (pill.X + pill.Width <= right - wide * _s || pill.X >= right) return 0;                     // a pill that ends short of the corner
        if (pill.Y + pill.Height / 2 < (_work.Top + _work.Bottom) / 2.0) return 0;                     // a bar at the top
        PillLift = Math.Clamp((bottom - (pill.Y - Margin * _s)) / _s, 0, Reach);
        return PillLift.Value;
    }

    /// Looks at the bar while a card is up, and only then.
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
                double lift = LiftNow();
                if (Math.Abs(lift - _liftTo) >= .5) GlideTo(lift);
                if (lift > 0) OverTheBar();
                CheckHover();
            };
        }
        _follow.Start();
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
        StopGlide();
        CornerOccupants.Live.Set(CornerKey, null);
    }

    void StopGlide()
    {
        _glideEnd?.Dispose(); _glideEnd = null;
        _glideBoard?.Stop(); _glideBoard = null;
        _liftFrom = _liftTo;
    }

    void GlideTo(double lift)
    {
        if (Math.Abs(lift - _liftTo) < .5) return;
        bool up = lift > _liftTo;
        double from = -_lift.Y;
        _liftFrom = Math.Min(from, _liftTo); _liftTo = lift;
        if (!up) _liftFrom = Math.Max(from, _liftFrom);
        if (_ctx.Test) _ctx.Log.Line(FormattableString.Invariant($"the bar {(up ? "came up" : "went")}: the card goes to {lift:0} DIP above the corner"));
        if (_flat) { MoveWindow(); Settle(); return; }
        // every place it passes, before it moves
        ShapeFor(Math.Min(_liftFrom, lift), Math.Max(_liftFrom, lift));
        _glideBoard?.Stop(); _glideEnd?.Dispose();
        bool still = LevitateMotion.Reduced();
        int wait = up ? 0 : still ? DownMs : DownLateMs, ms = still ? 0 : up ? UpMs : DownMs;
        if (ms + wait == 0) { _lift.Y = -lift; Landed(); return; }
        _lift.Y = -from;
        var frames = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(wait) };
        frames.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = -from });
        frames.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Math.Max(1, ms))), Value = -lift,
            KeySpline = up ? new KeySpline { ControlPoint1 = new Point(.22, 1), ControlPoint2 = new Point(.36, 1) }
                           : new KeySpline { ControlPoint1 = new Point(.3, 0), ControlPoint2 = new Point(.8, .15) },
        });
        Storyboard.SetTarget(frames, _lift);
        Storyboard.SetTargetProperty(frames, "Y");
        _glideBoard = new Storyboard { Children = { frames } };
        _glideBoard.Begin();
        _glideEnd = new DispatcherQueueTimerHandle(_ctx.Dispatcher, wait + ms + 20, () =>
        {
            _lift.Y = -lift;
            _glideBoard?.Stop(); _glideBoard = null;
            Landed();
        });
    }

    void Landed() { _liftFrom = _liftTo; Settle(); }

    // ------------------------------------------------------------------ the shadow

    /// The float shadow round the card, one bitmap per card size, made off the UI thread. It fades to nothing by the edge
    /// of the window's shape, so the shape is never seen as a cut.
    void Shadow()
    {
        double w = _cardEl.ActualWidth, h = _cardEl.ActualHeight, s = _s;
        int wp = (int)Math.Ceiling((w + 2 * Halo) * s), hp = (int)Math.Ceiling((h + 2 * Halo) * s);
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        var dq = _ctx.Dispatcher;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, new[] { new CssShadow.Box(Halo, Halo, w, h, LevitateTokens.CardRadius) }, LevitateShadow.Float);
            Fade(px, wp, hp, s);
            dq.PostUi("the screenshot card's shadow", () =>
            {
                if (key != _shadowKey || _win == null) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    static void Fade(byte[] px, int w, int h, double s)
    {
        // right and below only 12 DIP are in the shape (the card's own margin), left and above all 20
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
        double right = _work.Right / _s - Margin, bottom = _work.Bottom / _s - Margin + _lift.Y - (_flat ? _liftTo : 0);
        double x = p.X / _s, y = p.Y / _s;
        SetHover(x >= right - _cardEl.ActualWidth && x < right && y >= bottom - _cardEl.ActualHeight && y < bottom && RootAt(p) == _hwnd);
    }
}
