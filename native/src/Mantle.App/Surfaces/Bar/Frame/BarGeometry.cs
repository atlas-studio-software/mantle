using System;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Look.Levitate;

namespace Mantle.App.Surfaces.Bar.Frame;

/// main.js barGeometry for the pill, in physical px, always from the CURRENT primary monitor (BAR-084, BAR-087,
/// BAR-088): the pill is min(1120, screen - 28) DIP wide (at least 120), 48 DIP tall, resting 14 DIP above the
/// bottom edge. The window holds the pill plus room for the light drop shadow above and beside it; its bottom
/// is the screen's physical bottom, never a rounded height. The reveal band is the bottom 4 DIP (BAR-026).
/// Lane r13-bar-islands: unless MANTLE_TEST_GLASS=electron (the Electron screenshot pairs keep the pill above), "the
/// pill" is the islands' band (Mantle.Core BarIslands): the screen less 12 DIP each side, 44 DIP tall, 12 DIP above the
/// bottom; the window is the monitor's width with the same 56 DIP of shadow room above. BarIntent's zones and timings
/// apply to the band unchanged.
internal readonly record struct BarGeometry(uint Dpi, double Scale, Win32.RECT Monitor, double PillWdip, Win32.RECT Window, Win32.RECT Pill, int BandTop)
{
    public const double BarH = 48, Lift = 14, SideGapTotal = 28, MaxW = 1120, BandDip = 4;
    public const double ShadowTop = 56, ShadowSide = 28;   // room in the window for the light drop shadow

    /// The bar is three islands (every run but MANTLE_TEST_GLASS=electron).
    public static bool Islands => !Mantle.App.Shell.Glass.DesktopGlass.ElectronLook;
    /// The bar's height, its air to the bottom edge and the room beside it in the window (DIP), for the look in effect.
    public static double BarHNow => Islands ? BarIslands.BarH : BarH;
    public static double LiftNow => Islands ? BarIslands.Gap : Lift;
    public static double SideNow => Islands ? BarIslands.Gap : ShadowSide;

    public static BarGeometry Compute()
    {
        IntPtr mon = Win32.MonitorFromPoint(new Win32.POINT { X = 0, Y = 0 }, 1 /* PRIMARY */);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfoW(mon, ref mi);
        uint dpi = Win32.GetDpiForMonitor(mon, 0, out uint d, out _) == 0 ? d : 96;
        return For(mi.rcMonitor, dpi);
    }

    public static BarGeometry For(Win32.RECT m, uint dpi)
    {
        double s = dpi / 96.0;
        if (Islands) {
            var (bl, bt, br, bb) = BarIslands.BandPx(m.Left, m.Top, m.Right, m.Bottom, s);
            var band = new Win32.RECT { Left = bl, Top = bt, Right = br, Bottom = bb };
            double bandW = BarIslands.Band((m.Right - m.Left) / s, (m.Bottom - m.Top) / s).W;
            var bwin = new Win32.RECT { Left = m.Left, Top = bt - (int)Math.Round(ShadowTop * s), Right = m.Right, Bottom = m.Bottom };
            return new BarGeometry(dpi, s, m, bandW, bwin, band, m.Bottom - (int)Math.Round(BandDip * s));
        }
        double wDip = Math.Min(MaxW, Math.Max(120, (m.Right - m.Left) / s - SideGapTotal));
        int wPx = (int)Math.Round((wDip + 2 * ShadowSide) * s), hPx = (int)Math.Round((ShadowTop + BarH + Lift) * s);
        int x = m.Left + ((m.Right - m.Left) - wPx) / 2, y = m.Bottom - hPx;
        var pill = new Win32.RECT { Left = x + (int)Math.Round(ShadowSide * s), Top = y + (int)Math.Round(ShadowTop * s) };
        pill.Right = pill.Left + (int)Math.Round(wDip * s);
        pill.Bottom = pill.Top + (int)Math.Round(BarH * s);
        var win = new Win32.RECT { Left = x, Top = y, Right = x + wPx, Bottom = m.Bottom };
        return new BarGeometry(dpi, s, m, wDip, win, pill, m.Bottom - (int)Math.Round(BandDip * s));
    }

    /// The same bar moved so its pill fills a dock slot Explorer gave (BAR-106): centred in the slot's height.
    public BarGeometry InSlot(Win32.RECT slot)
    {
        int ph = Pill.Bottom - Pill.Top, top = slot.Top + ((slot.Bottom - slot.Top) - ph) / 2, dy = top - Pill.Top;
        var p = Pill; p.Top += dy; p.Bottom += dy;
        var w = Window; w.Top += dy; w.Bottom += dy;
        return this with { Pill = p, Window = w };
    }

    public bool SameAs(BarGeometry o) => Dpi == o.Dpi && Pill.Equals(o.Pill) && Window.Equals(o.Window);

    public string Describe() =>
        $"primary {FrameNative.Rect(Monitor)} at {Math.Round(Scale * 100)} % (dpi {Dpi}); pill {FrameNative.Rect(Pill)} ({PillWdip:0.#} DIP); window {FrameNative.Rect(Window)}; band from y {BandTop}";
}

/// The front of Mantle.Core's reveal rules (Features/BarShell: BarIntent, RevealGate) for this bar: its geometry in their
/// terms, and one read of the window in front. The rules and their numbers live in Core, where the unit tests reach them.
internal static class BarFront
{
    static BarBox Box(Win32.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    public static BarPlace Place(this in BarGeometry g) => new(Box(g.Monitor), Box(g.Pill), g.BandTop, g.Scale);

    /// The window in front, for RevealGate. Anything Windows refuses to say comes back as FrontWindow.Error.
    public static FrontWindow Read()
    {
        IntPtr h = Win32.GetForegroundWindow();
        if (h == IntPtr.Zero) return FrontWindow.None;
        if (Win32.ClassName(h) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return FrontWindow.None;
        Win32.GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0) return FrontWindow.None;   // the window closed while it was read
        if (pid == (uint)Environment.ProcessId) return new FrontWindow((int)pid, Self: true);
        string exe = Win32.ExeOf(pid);
        if (exe.Length == 0) exe = NameOf((int)pid);   // an elevated game or one with an anti-cheat refuses its path, not its name
        var title = new System.Text.StringBuilder(256);
        _ = Win32.GetWindowTextW(h, title, title.Capacity);
        var f = new FrontWindow((int)pid, exe, title.ToString());
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        IntPtr mon = FrameNative.MonitorFromWindow(h, 2 /* NEAREST */);
        if (mon == IntPtr.Zero || !Win32.GetMonitorInfoW(mon, ref mi)) return f with { Error = "Windows did not say which display the window in front is on" };
        if (!FrameNative.GetWindowRect(h, out var r)) return f with { Error = "Windows did not say where the window in front is" };
        long style = Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64();
        return f with { Fullscreen = RevealGate.Covers(FrameNative.IsZoomed(h), style, Box(r), Box(mi.rcMonitor)) };
    }

    static string NameOf(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName + ".exe"; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
    }
}
