using System;
using System.Collections.Generic;
using System.Diagnostics;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Toasts;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.Frame;

/// <summary>
/// The one glide of everything that stands at the bar (lib/bar-follow.js; BAR-125..131): the volume pop-up, the keep-on-top and
/// layouts results, the record panel, the screenshot card. One number (BannerGlide, as the banners'), so they rise and come
/// down together, ahead of the bar and behind it, never across it. The number moves with nothing on screen, so a pop-up that
/// arrives while the bar is leaving starts at the right height and catches up. A frame callback exists only while the bar is
/// on its way AND something that follows it is shown. UI thread only.
/// </summary>
internal static class BarFollow
{
    static readonly BannerGlide Glide = new(BannerGlide.Sampled(BarWindow.SpringCurve), BarMotion.Now?.Up ?? false);
    static readonly List<BarFollower> Shown = new();
    static DispatcherQueueTimerHandle? _hold;
    static double _poppedAt = double.NegativeInfinity;
    static bool _drawing;

    static BarFollow() { BarMotion.Moving += Moves; BarMotion.Placed += Placed; BarMotion.Popped += Popped; }

    /// The glide counts from the first thing that will follow it, shown or not (the constructor above runs once).
    internal static void Listen() { }

    internal static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// The bar is up, or on its way up.
    internal static bool Up => Glide.Up;
    internal static bool Moving => Glide.Moving(Now) || Now - _poppedAt < Slip.Ms;
    /// The step being told is for a pop-up of the bar: a new place is slid to, not jumped to.
    internal static bool Slides { get; private set; }

    /// How far up a thing with this reach and rest stands at this moment (DIP), and where it is going.
    internal static double Lift(double reach, double rest) => BannerGlide.Lift(reach, rest, Glide.At(Now));
    internal static double Target(double reach, double rest) => Up ? reach : rest;

    /// The bar's pill at rest with the gap under it, whether the bar is up or not (physical px); null: there is no bar.
    internal static OsdRect? Bar => Made ?? (BarMotion.Now?.Geometry is { } g
        ? new OsdRect(g.Pill.Left, g.Pill.Top, g.Pill.Right - g.Pill.Left, g.Window.Bottom - g.Pill.Top) : null);
    /// A --test run's made-up bar (MANTLE_TEST_OSD "bar"); null in every other run.
    internal static OsdRect? Made;
    /// The pill alone (physical px): hidden, it is parked .81 of this lower.
    internal static double PillHeight => BarMotion.Now?.Geometry is { } g ? g.Pill.Bottom - g.Pill.Top : 0;

    internal static void Set(BarFollower f, bool on)
    {
        if (!on) { Shown.Remove(f); if (Shown.Count == 0) Stop(); return; }
        Shown.Add(f);
        Run();
    }

    static void Moves(bool up, int ms)
    {
        Glide.Go(up, ms, Now, LevitateMotion.Reduced());
        Stop();
        Step(false);
        Run();
    }

    static void Placed()
    {
        bool up = BarMotion.Now?.Up ?? false;
        if (up != Glide.Up) { Glide.Go(up, 0, Now, false); Stop(); }
        Step(true);
    }

    /// A pop-up of the bar opened, moved or closed: what it stands under or no longer does slides there (240 ms).
    internal static void Popped()
    {
        Slides = !LevitateMotion.Reduced();
        try { Step(true); } finally { bool on = Slides; Slides = false; if (on) _poppedAt = Now; }
        Run();
    }

    static void Run()
    {
        if (Shown.Count == 0 || !Moving) return;
        if (Glide.Steps && Glide.Moving(Now))
        {
            // one step, once the bar has faded; nothing runs until then. The timer ends the hold itself: it may fire a hair
            // before the clock says so, and what follows would then be told "still held" and never again
            _hold ??= new DispatcherQueueTimerHandle(DispatcherQueue.GetForCurrentThread(), Glide.Left(Now), () => { _hold = null; Glide.Go(Glide.Up, 0, Now, false); Step(false); Run(); });
            return;
        }
        if (_drawing) return;
        _drawing = true;
        CompositionTarget.Rendering += Frame;
    }

    static void Stop()
    {
        _hold?.Dispose(); _hold = null;
        if (_drawing) { _drawing = false; CompositionTarget.Rendering -= Frame; }
    }

    static void Frame(object? sender, object e)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (!Moving) Stop();   // this is the last step
        Step(false);
    }

    /// One that fails never stops the others, nor the bar.
    static void Step(bool measured)
    {
        foreach (var f in Shown.ToArray())
            try { f.Step(measured); }
            catch (Exception e) { Host.Log.Line("bar follow: " + f.Name + " could not follow the bar (" + e.GetType().Name + ")"); }
    }
}

/// <summary>One thing that follows the bar while it is <see cref="On"/>. Its step is told on every move of the glide, and with
/// true when the bar was measured again (another screen, size or scale), when its own place has to be found again.</summary>
internal sealed class BarFollower
{
    readonly Action<bool> _step;
    bool _on;
    internal BarFollower(string name, Action<bool> step) { Name = name; _step = step; BarFollow.Listen(); }
    internal string Name { get; }
    internal void Step(bool measured) => _step(measured);
    internal bool On { get => _on; set { if (_on == value) return; _on = value; BarFollow.Set(this, value); } }
}

/// <summary>
/// The bottom-centre place the volume pop-up and the small results share (lib/features/osd.js spot): on the display the pointer
/// is on, its low spot the work area's bottom, lifted clear of the bar with the bar's own glide. Sizes are DIP of that display.
/// </summary>
internal sealed class LowWindow
{
    internal sealed record Place(OsdSpot Spot, double Scale, string Screen);

    Place? _at;
    readonly Slip _slip = new();
    (int X, int Y, int W, int H) _put;

    internal static Win32.POINT Pointer() { FrameNative.GetCursorPos(out var p); return p; }

    internal static Place At(Win32.POINT pt, double width, double height)
    {
        var area = DisplayArea.GetFromPoint(new global::Windows.Graphics.PointInt32(pt.X, pt.Y), DisplayAreaFallback.Primary) ?? DisplayArea.Primary;
        var wa = area.WorkArea; var o = area.OuterBounds;
        var mid = new Win32.POINT { X = o.X + o.Width / 2, Y = o.Y + o.Height / 2 };
        double s = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(mid, 2), 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        OsdRect Dip(double x, double y, double w, double h) => new(x / s, y / s, w / s, h / s);
        OsdRect? bar = BarFollow.Bar is { } b ? Dip(b.X, b.Y, b.Width, b.Height) : null;
        OsdRect? pop = BarMotion.Popup is { } u ? Dip(u.Left, u.Top, u.Right - u.Left, u.Bottom - u.Top) : null;
        var spot = OsdModel.PlaceLow(bar, Dip(wa.X, wa.Y, wa.Width, wa.Height), width, height, Dip(o.X, o.Y, o.Width, o.Height), OsdModel.ReachOver, BarFollow.PillHeight / s, pop);
        return new(spot, s, FormattableString.Invariant($"{o.X},{o.Y} {o.Width}x{o.Height} {wa.X},{wa.Y} {wa.Width}x{wa.Height} @{s}"));
    }

    internal Place Find(Win32.POINT pt, double width, double height)
    {
        double was = Lift; bool here = _at != null;
        _at = At(pt, width, height);
        if (BarFollow.Slides && here) { _slip.Start(0, 0); _slip.Start(was - Lift, BarFollow.Now); }
        return _at;
    }

    /// Where it stands now and where the glide takes it, above its low spot (DIP).
    internal double Lift => _at is { Spot: { Below: false } p } ? BarFollow.Lift(p.Reach, p.Rest) + _slip.At(BarFollow.Now) : 0;
    internal double Target => _at is { Spot: { Below: false } p } ? BarFollow.Target(p.Reach, p.Rest) : 0;

    /// The window goes to its place at this moment; false: it is there already. <paramref name="moving"/>: one frame of the glide.
    internal bool Put(IntPtr hwnd, bool moving = false)
    {
        if (_at is not { } at) return false;
        double s = at.Scale;
        (int X, int Y, int W, int H) r = ((int)Math.Round(at.Spot.X * s), (int)Math.Round((at.Spot.Y - Lift) * s), (int)Math.Ceiling(at.Spot.Width * s), (int)Math.Ceiling(at.Spot.Height * s));
        if (moving && r == _put) return false;
        _put = r;
        const uint quiet = Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER;
        Win32.SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.W, r.H, quiet);
        // crossing to a display of another scale, Windows resizes the window itself: once more, now that it is there
        if (!moving && FrameNative.GetWindowRect(hwnd, out var is_) && (is_.Right - is_.Left != r.W || is_.Bottom - is_.Top != r.H))
            Win32.SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.W, r.H, quiet);
        return true;
    }
}
