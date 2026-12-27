using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Bar.Tasks;
using Mantle.Core.Features.Icons;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.WindowList;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Switcher;

/// <summary>
/// The window half Core's Alt+Tab talks to (<see cref="ISwitcherOverlay"/>): one process-wide instance, handed to
/// SwitcherFeature.Configure before any window exists. The surface attaches its window when it has made one and
/// detaches it on every road out. All of it runs on the host thread and none of it waits for the UI thread: the window
/// is moved with SWP_ASYNCWINDOWPOS, so a hung UI thread cannot hold the host (and with it Alt+Tab) up.
///
/// The real window is bigger than Core's: Core's sizes hold an 18 px margin round the panel, which is not enough room
/// for the floating shadow, so <see cref="Side"/> is added left and right and <see cref="Below"/> underneath. Core never
/// sees it: it is told the inner size, and its preview boxes are shifted here.
/// </summary>
internal sealed class SwitcherOverlay : ISwitcherOverlay
{
    /// Extra room for the shadow, DIP (LevitateTokens.FloatHi reaches 44 px at the sides and 88 below; 18 is Core's margin).
    public const int Side = 26, Below = 70;

    public static readonly SwitcherOverlay Instance = new();

    /// How the host reads an app's picture from its file (App.xaml.cs, the shared IconResolver); null = none.
    public IconResolver? IconSource;

    sealed record Seat(IntPtr Hwnd, Action<string, object> Sink);

    volatile Seat? _seat;
    readonly Thumbs _thumbs = new("the switcher", l => Mantle.App.Host.Log.Line(l.Replace("bar previews:", "switcher previews:", StringComparison.Ordinal)));
    readonly Dictionary<string, WinEntry> _windows = new(StringComparer.Ordinal);
    (int W, int H) _asked;
    PhysRect _mon = new(0, 0, 1920, 1080);   // the monitor Core last laid out for
    int _iconRound;
    readonly HashSet<string> _iconAsked = new(StringComparer.Ordinal);   // windows whose picture was asked for before (host thread)

    SwitcherOverlay() { }

    /// The window is made and its content is in the tree. <paramref name="sink"/> is called on the host thread and must only post.
    public void Attach(IntPtr hwnd, Action<string, object> sink) => _seat = new Seat(hwnd, sink);

    /// The window is going, gone or broken. Any thread; from here on Core finds no window and leaves Alt+Tab to Windows.
    public void Detach(IntPtr hwnd)
    {
        if (_seat is { } s && s.Hwnd == hwnd) _seat = null;
    }

    public bool Alive => _seat is { } s && Win32.IsWindow(s.Hwnd);

    public double Room => Below;

    /// The size last asked for, physical px of the real window (the surface compares it after a DPI change).
    public (int W, int H) Asked => _asked;

    public string? Place(int x, int y, int w, int h, bool show)
    {
        if (_seat is not { } s) return "there is no switcher window";
        bool size = w > 0 && h > 0;
        double scale = ScaleAt(x + Math.Max(0, w) / 2, y + Math.Max(0, h) / 2);
        if (size) _asked = ((int)Math.Round(w + 2 * Side * scale), (int)Math.Round(h + Below * scale));
        uint flags = SWP_ASYNCWINDOWPOS | Win32.SWP_NOACTIVATE | (size ? 0 : Win32.SWP_NOSIZE);
        if (!SetWindowPos(s.Hwnd, Win32.HWND_TOPMOST, x - (int)Math.Round(Side * scale), y, _asked.W, _asked.H, flags))
            return "SetWindowPos: " + PlatformWords.Windows(Marshal.GetLastWin32Error());
        // Shown by the surface when it was made and never hidden while it is attached (parked off-screen in between):
        // a hidden WinUI window draws nothing, and the first frame would then come after the reveal.
        return show && !Win32.IsWindowVisible(s.Hwnd) ? "the window is hidden" : null;
    }

    public void Send(string name, object payload)
    {
        if (_seat is not { } s) return;
        switch (payload)
        {
            case SwitcherOpenMsg m:
                s.Sink("switcher.at", SpotOf(m.WinW, m.WinH));
                s.Sink(name, payload);
                _ = SendIcons(m.Seq, m.List);
                break;
            case SwitcherListMsg m:
                s.Sink("switcher.at", SpotOf(m.WinW, m.WinH));
                s.Sink(name, payload);
                _ = SendIcons(m.Seq, m.List);
                break;
            case SwitcherNoticeMsg m:
                {
                    double k = ScaleAt(m.Mon.X + m.Mon.W / 2, m.Mon.Y + m.Mon.H / 2);
                    s.Sink("switcher.at", new SpotMsg(m.Mon.W / k, m.Mon.H / k, (m.Rect.X - m.Mon.X) / k, (m.Rect.Y - m.Mon.Y) / k));
                    s.Sink(name, payload);
                    break;
                }
            default: s.Sink(name, payload); break;
        }
    }

    /// Where the panel's window (Core's inner size) will be shown on its monitor, DIP: the material behind the panel is that
    /// part of the picture, and it is painted while the window is still parked. Core centres it in the work area.
    public sealed record SpotMsg(double MonW, double MonH, double X, double Y);

    SpotMsg SpotOf(double winW, double winH)
    {
        var (mon, work) = InfoOf(Win32.MonitorFromPoint(new Win32.POINT { X = _mon.X + _mon.W / 2, Y = _mon.Y + _mon.H / 2 }, 2)) ?? Primary();
        double s = ScaleAt(mon.X + mon.W / 2, mon.Y + mon.H / 2);
        return new(mon.W / s, mon.H / s, (work.X - mon.X + (work.W - winW * s) / 2) / s, (work.Y - mon.Y + (work.H - winH * s) / 2) / s);
    }

    public ThumbResult SyncThumbs(IReadOnlyList<PreviewBox> boxes, double dpr, int originX, int originY)
    {
        if (_seat is not { } s) return new(false, "there is no switcher window", 0);
        var want = new List<Thumbs.Entry>(boxes.Count);
        foreach (var b in boxes)
            if (b.Hwnd is { Length: > 0 }) want.Add(new Thumbs.Entry(b.Hwnd, (b.X + Side) * dpr, b.Y * dpr, b.W * dpr, b.H * dpr));
        var items = new List<ThumbState>(want.Count);
        int live = 0;
        string? first = null;
        foreach (var r in _thumbs.Sync(s.Hwnd, want))
        {
            if (r.Ok) live++; else first ??= r.Reason;
            items.Add(new ThumbState(r.Hwnd, r.Ok, r.Ok ? null : r.Reason));
        }
        bool ok = want.Count == 0 || live > 0;
        return new(ok, ok ? null : first ?? "no preview could be drawn", live, items);
    }

    public void ClearThumbs(string why) => _thumbs.Clear(why);

    public double ScaleFor(PhysRect mon)
    {
        _mon = mon;
        return ScaleAt(mon.X + mon.W / 2, mon.Y + mon.H / 2);
    }

    static double ScaleAt(int x, int y)
    {
        var m = Win32.MonitorFromPoint(new Win32.POINT { X = x, Y = y }, 2 /* nearest */);
        return m != IntPtr.Zero && Win32.GetDpiForMonitor(m, 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
    }

    public IReadOnlyList<PhysRect> Displays
    {
        get
        {
            var all = new List<PhysRect>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
            {
                if (InfoOf(m) is { } i) all.Add(i.Mon);
                return true;
            }, IntPtr.Zero);
            return all;
        }
    }

    public PhysRect PrimaryMon => Primary().Mon;
    public PhysRect PrimaryWork => Primary().Work;

    static (PhysRect Mon, PhysRect Work) Primary() =>
        InfoOf(Win32.MonitorFromPoint(new Win32.POINT { X = 0, Y = 0 }, 1 /* primary */)) ?? (new(0, 0, 1920, 1080), new(0, 0, 1920, 1040));

    static (PhysRect Mon, PhysRect Work)? InfoOf(IntPtr m)
    {
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        if (m == IntPtr.Zero || !Win32.GetMonitorInfoW(m, ref mi)) return null;
        static PhysRect R(Win32.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return (R(mi.rcMonitor), R(mi.rcWork));
    }

    /// Nothing but Mantle's own windows may cover the panel. Logged by Core after a reveal; it changes nothing.
    public (bool? OnTop, string? Why) OnTop()
    {
        if (_seat is not { } s || !FrameNative.GetWindowRect(s.Hwnd, out var me)) return (null, "there is no switcher window");
        int left = 200;
        for (var h = Win32.GetWindow(s.Hwnd, 3 /* GW_HWNDPREV */); h != IntPtr.Zero && left-- > 0; h = Win32.GetWindow(h, 3))
        {
            if (!Win32.IsWindowVisible(h) || !FrameNative.GetWindowRect(h, out var r)) continue;
            if (r.Right <= me.Left || r.Left >= me.Right || r.Bottom <= me.Top || r.Top >= me.Bottom) continue;
            if ((Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() & 0x20 /* WS_EX_TRANSPARENT */) != 0) continue;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Environment.ProcessId) continue;
            return (false, FormattableString.Invariant($"another program's window (process {pid}) is above it"));
        }
        return (true, null);
    }

    /* ---- icons --------------------------------------------------------------------------------- */

    /// The sidecar's windows push (host thread): which file, or which Store app, each window belongs to.
    public void Windows(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("list", out var l) || l.ValueKind != JsonValueKind.Array) return;
        _windows.Clear();
        foreach (var e in l.EnumerateArray())
            if (WinEntry.From(e) is { } w) _windows[w.Hwnd] = w;
    }

    /// One app's picture for one window: a data URL, or why there is none.
    public sealed record IconMsg(long Seq, string Hwnd, string? Url, string? Reason);

    /// After the list, never before it: the tiles are up with their titles (and letters) and each picture lands when it is
    /// read. The apps asked about before come first, so an app never seen before holds back only itself: the resolver keeps
    /// the answers, and the sidecar reads new ones one at a time.
    async Task SendIcons(long seq, IReadOnlyList<SwitcherItem> list)
    {
        int round = Interlocked.Increment(ref _iconRound);
        foreach (var it in list.OrderBy(it => _iconAsked.Contains(it.Hwnd) ? 0 : 1))
        {
            _windows.TryGetValue(it.Hwnd, out var w);
            string? url = w?.Icon, reason = null;
            if (url == null && IconSource is { } icons)
            {
                string? exe = w?.Exe ?? ExeOf(it.Pid);
                try
                {
                    (url, reason) = await icons.ForAsync(new[] { exe, w?.Aumid is { } id ? IconResolver.AppsFolder + id : null }).ConfigureAwait(true);
                }
                catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or OperationCanceledException)
                {
                    reason = PlatformWords.Why(e);
                }
            }
            if (_iconAsked.Count > 500) _iconAsked.Clear();             // handles of windows long gone
            _iconAsked.Add(it.Hwnd);
            if (round != Volatile.Read(ref _iconRound)) return;   // a newer list is being served
            if (_seat is not { } s) return;
            s.Sink("switcher.icon", new IconMsg(seq, it.Hwnd, url, url != null ? null : reason ?? "Windows gave no icon for this app"));
        }
    }

    static string? ExeOf(int pid)
    {
        if (pid <= 0) return null;
        IntPtr p = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            uint n = (uint)buf.Length;
            return QueryFullProcessImageNameW(p, 0, buf, ref n) && n > 0 ? new string(buf, 0, (int)n) : null;
        }
        finally { CloseHandle(p); }
    }

    /* ---- the keyboard and the foreground (SwitcherFeature.Host) -------------------------------- */

    /// Is Alt physically down right now? Read from the keyboard's own state, not from any window's queue.
    public static bool? AltDown() => (GetAsyncKeyState(0x12 /* VK_MENU */) & 0x8000) != 0;

    /// Lets the sidecar bring the chosen window forward for a click (the click's own right to do so is Mantle's).
    public static bool AllowForeground(int pid) => AllowSetForegroundWindow(pid);

    const uint SWP_ASYNCWINDOWPOS = 0x4000;

    delegate bool MonitorEnum(IntPtr mon, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum fn, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr p, uint flags, [Out] char[] name, ref uint size);
}
