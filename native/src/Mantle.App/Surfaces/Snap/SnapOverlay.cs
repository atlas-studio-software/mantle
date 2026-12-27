using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.Snap;

namespace Mantle.App.Surfaces.Snap;

/// <summary>
/// The window half Core's snapping talks to (<see cref="ISnapSeat"/>): one process-wide instance, handed to
/// SnapFeature.Configure before any window exists. The surface attaches its window when it has made one and detaches it on
/// every road out. It runs on the host thread and never waits for the UI thread: it only posts what is to be drawn. The
/// displays are read fresh at each ask, so a display plugged in or a changed scale is never a stale number.
/// </summary>
internal sealed class SnapOverlay : ISnapSeat
{
    public static readonly SnapOverlay Instance = new();

    internal sealed record ShowMsg(SnapShow Show, SnapSpot Spot);
    internal sealed record HideMsg(int Seq);
    internal sealed record NoticeMsg(SnapNotice Notice, SnapDesk Desk, SnapBox Work);
    internal sealed record ClearMsg(string Why);

    sealed record Seat(IntPtr Hwnd, Action<string, object> Sink);

    volatile Seat? _seat;

    SnapOverlay() { }

    /// The window is made and its content is in the tree. <paramref name="sink"/> is called on the host thread and must only post.
    public void Attach(IntPtr hwnd, Action<string, object> sink) => _seat = new Seat(hwnd, sink);

    /// The window is going, gone or broken. Any thread; from here on Core finds no window and leaves Win+Z to Windows.
    public void Detach(IntPtr hwnd)
    {
        if (_seat is { } s && s.Hwnd == hwnd) _seat = null;
    }

    public bool Alive => _seat is { } s && Win32.IsWindow(s.Hwnd);
    public bool Focused => _seat is { } s && Win32.GetForegroundWindow() == s.Hwnd;

    public SnapBox ToDip(SnapBox pixels) => Desk().ToDip(pixels);
    public SnapBox? WorkOf(SnapBox dip) => Desk().WorkOf(dip);

    public bool Show(SnapShow show)
    {
        if (!Alive || _seat is not { } s) return false;
        if (SnapSpot.For(Desk(), show.Rect, show.Mode == "assist" ? SnapSpot.AssistMargin : SnapSpot.Margin) is not { } spot) return false;
        s.Sink(show.Mode, new ShowMsg(show, spot));
        return true;
    }

    public void Hide(int seq) => _seat?.Sink("closing", new HideMsg(seq));

    public bool Notice(SnapNotice notice)
    {
        if (!Alive || _seat is not { } s) return false;
        var desk = Desk();
        var work = notice.Work is { } px ? desk.WorkOf(desk.ToDip(px)) : null;
        work ??= Primary() is { } first ? desk.WorkOf(desk.ToDip(first.Bounds)) : null;
        if (work is not { } at) return false;
        s.Sink("notice", new NoticeMsg(notice, desk, at));
        return true;
    }

    public void Clear(string why) => _seat?.Sink("clearing", new ClearMsg(why));

    /* ---- the displays --------------------------------------------------------------------------- */

    delegate bool MonitorEnum(IntPtr mon, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum each, IntPtr data);

    static SnapBox Box(Win32.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    static SnapDisplay? Read(IntPtr mon)
    {
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        if (!Win32.GetMonitorInfoW(mon, ref mi)) return null;
        double scale = Win32.GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
        return new SnapDisplay(Box(mi.rcMonitor), Box(mi.rcWork), scale);
    }

    static SnapDisplay? Primary() => Read(Win32.MonitorFromPoint(default, 1));

    public static SnapDesk Desk()
    {
        var all = new List<SnapDisplay>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) => { if (Read(m) is { } d) all.Add(d); return true; }, IntPtr.Zero);
        return new SnapDesk(all);
    }

    /* ---- is it on top? -------------------------------------------------------------------------- */

    /// SNAP-096: is another window over ours? Its window class is not read and nothing about it is logged. (The smallest
    /// copy of the switcher's own check.)
    public static bool Covered(IntPtr hwnd)
    {
        if (!FrameNative.GetWindowRect(hwnd, out var me)) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint own);
        int left = 200;
        for (var h = Win32.GetWindow(hwnd, 3); h != IntPtr.Zero && left-- > 0; h = Win32.GetWindow(h, 3))
        {
            if (!Win32.IsWindowVisible(h) || !FrameNative.GetWindowRect(h, out var r)) continue;
            if (r.Left >= me.Right || r.Right <= me.Left || r.Top >= me.Bottom || r.Bottom <= me.Top) continue;
            if ((Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() & Win32.WS_EX_TRANSPARENT) != 0) continue;   // the pointer goes through it
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid != own) return true;
        }
        return false;
    }
}
