using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Mantle.App.Features.Unfold;

/// <summary>
/// The unfold's overlay windows: one per display at its own bounds, made ahead and kept hidden, never focusable, clicks
/// go through them, out of the taskbar and out of every screenshot. This class only does what it is told; when, and for
/// how long at the most, is Mantle.Core's (UnfoldFeature, and UnfoldFuse behind it).
/// <para>A black window must never be left on a screen, so <see cref="Vanish"/> needs nothing of the UI thread: it makes
/// the window clear, cloaks it and posts its hide from whichever thread calls. <see cref="Up"/> asks Windows.</para>
/// </summary>
internal sealed class UnfoldWindows : IUnfoldWindows
{
    public const string Title = "Mantle unfold";
    const string NoWindow = "the overlay window is gone", Closing = "Mantle is closing";
    const int PrimeMs = 1500, RaiseWaitMs = 1000;

    public static readonly UnfoldWindows Instance = new();

    sealed class Pane
    {
        public required UnfoldDisplay At;
        public required Window Win;
        public required IUnfoldDrawing Drawing;
        public IntPtr Hwnd;
        public volatile bool Ready;
        public bool Ours;   // we close it, so its Closed is no news
        public readonly List<TaskCompletionSource<UnfoldAnswer>> Owed = new();
    }

    DispatcherQueue? _queue;
    Action<string> _log = _ => { };
    volatile Pane[] _panes = Array.Empty<Pane>();   // replaced, never changed: read from any thread
    readonly UnfoldGate _gate = new();
    bool _lost;     // UI thread: a window died or could not be made, and that was said

    public event Action<string>? Gone;
    public event Action? Back;
    public event Action? DisplaysChanged;

    /// <summary>Before the features load.</summary>
    public UnfoldWindows Use(DispatcherQueue queue, Action<string> log)
    {
        _queue = queue; _log = log;
        return this;
    }

    public IReadOnlyList<UnfoldDisplay> Ready => _panes.Where(p => p.Ready).Select(p => p.At).ToArray();

    public bool Up => _gate.Wanted || _panes.Any(p => Win32.IsWindowVisible(p.Hwnd) && !WindowKinds.IsCloaked(p.Hwnd));

    /* ---- one window per display ---- */

    public Task SyncAsync() => OnUi("unfold windows", async () => { await SyncNowAsync(); return true; }, false);

    async Task SyncNowAsync()
    {
        var now = Displays();
        if (now.Count == 0) return;   // between two displays Windows can name none: what there is stays
        foreach (var p in _panes.Where(p => now.All(d => d.Id != p.At.Id)).ToArray()) Drop(p);
        var fresh = new List<Pane>();
        foreach (var d in now)
        {
            if (_panes.FirstOrDefault(p => p.At.Id == d.Id) is { } have)
            {
                have.At = d;
                Place(have);
                continue;
            }
            try { fresh.Add(Make(d)); }
            catch (Exception e)
            {
                _lost = true;
                Gone?.Invoke($"the unfold overlay did not load ({Mantle.Core.Platform.PlatformWords.Why(e)})");
                return;
            }
        }
        await Task.WhenAll(fresh.Select(PrimeAsync));
        if (!_lost || _panes.Length < now.Count) return;
        _lost = false;
        Back?.Invoke();
    }

    Pane Make(UnfoldDisplay d)
    {
        Pane? pane = null;
        var drawing = new GpuDrawing(_queue!, () => pane?.At ?? d, _log);
        var win = new Window { Title = Title, Content = drawing.Root };
        pane = new Pane { At = d, Win = win, Drawing = drawing, Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(win) };
        try
        {
            IntPtr h = pane.Hwnd;
            WindowKinds.Cloak(h, true);   // nothing of it is seen before the first show
            var p = OverlappedPresenter.Create();
            p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
            p.SetBorderAndTitleBar(false, false);
            win.AppWindow.SetPresenter(p);
            win.AppWindow.IsShownInSwitchers = false;
            win.SystemBackdrop = new SeeThroughBackdrop(_log);
            int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(h, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
            int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(h, Win32.DWMWA_BORDER_COLOR, ref none, 4);
            WindowKinds.Frameless(h);
            WindowKinds.StripFrame(h);
            // never focusable, never in the way of a click
            long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
            Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(ex));
            Clear(h, false);
            TransparentBackdrop.MakeSeeThrough(h);
            if (!FrameNative.SetWindowDisplayAffinity(h, FrameNative.WDA_EXCLUDEFROMCAPTURE))
                _log($"the overlay could not be excluded from capture (Windows error {Marshal.GetLastWin32Error()}): the picture of the screen may contain it");
            Listen(h);
            win.Closed += (_, _) => { if (!pane.Ours) Lose(pane, "the unfold overlay's window was closed"); };
        }
        catch { pane.Ours = true; try { win.Close(); } catch (Exception) { /* it is not on the screen: cloaked */ } throw; }
        _panes = _panes.Append(pane).ToArray();
        Place(pane);
        return pane;
    }

    /// Shown once under its cloak, so the first real show has a drawn frame and never asks for the focus.
    async Task PrimeAsync(Pane p)
    {
        var loaded = new TaskCompletionSource();
        RoutedEventHandler on = (_, _) => loaded.TrySetResult();
        p.Drawing.Root.Loaded += on;
        p.Win.AppWindow.Show(false);
        WindowKinds.StripFrame(p.Hwnd);
        if (p.Drawing.Root.IsLoaded) loaded.TrySetResult();
        await Task.WhenAny(loaded.Task, Task.Delay(PrimeMs));
        p.Drawing.Root.Loaded -= on;
        if (p.Ours || UiExitGate.App.Closed || !_panes.Contains(p)) return;
        if (!loaded.Task.IsCompleted) _log("an overlay window did not say it was drawn in 1.5 s; it is used all the same");
        p.Ready = true;
        if (!_gate.Wanted) Win32.ShowWindow(p.Hwnd, FrameNative.SW_HIDE);
    }

    void Place(Pane p)
    {
        // Twice when it crossed onto a display with another scale: Windows resizes it on the way.
        for (int i = 0; i < 2; i++)
        {
            Win32.SetWindowPos(p.Hwnd, IntPtr.Zero, p.At.X, p.At.Y, p.At.Width, p.At.Height, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
            if (FrameNative.GetWindowRect(p.Hwnd, out var r) && r.Left == p.At.X && r.Top == p.At.Y && r.Right - r.Left == p.At.Width && r.Bottom - r.Top == p.At.Height) return;
        }
    }

    void Drop(Pane p)
    {
        p.Ours = true; p.Ready = false;
        TakeAway(p.Hwnd);
        _panes = _panes.Where(o => o != p).ToArray();
        try { p.Drawing.Park(); } catch (Exception) { /* its window goes now */ }
        Owe(p, NoWindow);
        try { p.Win.Close(); } catch (Exception e) { _log($"an overlay window did not close ({Mantle.Core.Platform.PlatformWords.Kind(e)}); it is hidden"); }
    }

    void Lose(Pane p, string why)
    {
        p.Ours = true; p.Ready = false;
        _panes = _panes.Where(o => o != p).ToArray();
        Owe(p, NoWindow);
        if (UiExitGate.App.Closed) return;
        _lost = true;
        Gone?.Invoke(why);
    }

    static void Owe(Pane p, string why)
    {
        var owed = p.Owed.ToArray();
        p.Owed.Clear();
        foreach (var o in owed) o.TrySetResult(UnfoldAnswer.Failed(why));
    }

    public void Close()
    {
        _gate.Off();
        if (!_queue.PostUi("unfold close", () => { foreach (var p in _panes) Drop(p); }, Vanish)) Vanish();
    }

    /* ---- on the screen and off it ---- */

    public Task<string?> ShowAsync()
    {
        int turn = _gate.Show();
        return OnUi("unfold show", () => ShowNowAsync(turn), (string?)Closing);
    }

    async Task<string?> ShowNowAsync(int turn)
    {
        bool Off() => !_gate.Holds(turn);
        if (Off()) return null;
        var panes = _panes.Where(p => p.Ready).ToArray();
        if (panes.Length == 0) return "there is no overlay window";
        var now = Displays();   // resized or moved since: each window covers the display as it is now
        foreach (var p in panes) p.At = now.FirstOrDefault(d => d.Id == p.At.Id) ?? p.At;
        var tops = new List<Task<string?>>();
        foreach (var p in panes)
        {
            Place(p);
            Win32.ShowWindow(p.Hwnd, Win32.SW_SHOWNOACTIVATE);   // still cloaked
            WindowKinds.StripFrame(p.Hwnd);
            Clear(p.Hwnd, Host.Quiet);                           // a quiet test run draws nothing on the screen
            WindowKinds.Cloak(p.Hwnd, false);
            // Vanish may have come on another thread since the first look: it wins.
            if (Off()) { foreach (var o in panes) TakeAway(o.Hwnd); return null; }
            var top = new TaskCompletionSource<string?>();
            WindowKinds.Raise(p.Hwnd, _queue!, "the unfold overlay", default, (ok, why) => top.TrySetResult(ok ? null : why));
            tops.Add(top.Task);
        }
        var all = Task.WhenAll(tops);
        await Task.WhenAny(all, Task.Delay(RaiseWaitMs));
        if (Off()) return null;
        return all.IsCompletedSuccessfully ? all.Result.FirstOrDefault(w => w != null) : "Windows did not say whether it is on top";
    }

    public void Hide()
    {
        int turn = _gate.Off();
        if (!_queue.PostUi("unfold hide", () =>
            {
                if (!_gate.Holds(turn) || _gate.Wanted) return;   // shown again since
                foreach (var p in _panes) { Win32.ShowWindow(p.Hwnd, FrameNative.SW_HIDE); WindowKinds.Cloak(p.Hwnd, true); }
            }, Vanish)) Vanish();
    }

    public void Vanish()
    {
        _gate.Off();
        foreach (var p in _panes) TakeAway(p.Hwnd);
    }

    /// Any thread, and none of it waits for the window's own: clear, cloaked, its hide posted.
    static void TakeAway(IntPtr h)
    {
        Clear(h, true);
        WindowKinds.Cloak(h, true);
        ShowWindowAsync(h, FrameNative.SW_HIDE);
    }

    static void Clear(IntPtr h, bool clear) => Win32.SetLayeredWindowAttributes(h, 0, (byte)(clear ? 0 : 255), Win32.LWA_ALPHA);

    /* ---- orders ---- */

    public Task<UnfoldAnswer> SendAsync(UnfoldDisplay display, UnfoldOrder order) => OnUi("unfold order", async () =>
    {
        var p = _panes.FirstOrDefault(o => o.At.Id == display.Id);
        if (p == null) return UnfoldAnswer.Failed(NoWindow);
        var owed = new TaskCompletionSource<UnfoldAnswer>();
        p.Owed.Add(owed);
        try { return await await Task.WhenAny(Draw(p.Drawing, order), owed.Task); }
        catch (Exception e) { return UnfoldAnswer.Failed($"the overlay could not draw it ({Mantle.Core.Platform.PlatformWords.Why(e)})"); }
        finally { p.Owed.Remove(owed); }
    }, UnfoldAnswer.Failed(Closing));

    static Task<UnfoldAnswer> Draw(IUnfoldDrawing d, UnfoldOrder o)
    {
        switch (o.Op)
        {
            case UnfoldOp.Arm: d.Arm(); return Task.FromResult(UnfoldAnswer.Done);
            case UnfoldOp.Play: return d.PlayAsync(o);
            case UnfoldOp.Finish: return d.FinishAsync();
            case UnfoldOp.Cover: return d.CoverAsync(o);
            case UnfoldOp.Reveal: return d.RevealAsync(o);
            default: d.Park(); return Task.FromResult(UnfoldAnswer.Done);
        }
    }

    /// Runs on the UI thread and always answers: with <paramref name="closing"/> when Mantle is on its way out.
    Task<T> OnUi<T>(string what, Func<Task<T>> work, T closing)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = _queue.PostUi(what, async () =>
        {
            try { tcs.TrySetResult(await work()); }
            catch (Exception e) { tcs.TrySetException(e); }
        }, () => tcs.TrySetResult(closing));
        if (!queued) tcs.TrySetResult(closing);
        return tcs.Task;
    }

    /* ---- the displays ---- */

    // Windows tells every top-level window about a changed display; these are ours, so no window more is needed for it.
    static readonly HashSet<FrameNative.SubclassProc> s_procs = new();   // kept while Windows may call them

    void Listen(IntPtr hwnd)
    {
        const uint WM_DISPLAYCHANGE = 0x007E, WM_DPICHANGED = 0x02E0, WM_NCDESTROY = 0x0082;
        FrameNative.SubclassProc? proc = null;
        proc = (h, msg, wp, lp, id, data) =>
        {
            if (msg is WM_DISPLAYCHANGE or WM_DPICHANGED) DisplaysChanged?.Invoke();
            else if (msg == WM_NCDESTROY) s_procs.Remove(proc!);
            return FrameNative.DefSubclassProc(h, msg, wp, lp);
        };
        s_procs.Add(proc);
        if (!FrameNative.SetWindowSubclass(hwnd, proc, new UIntPtr(0x0F01D), IntPtr.Zero))
            _log("an overlay window cannot hear about changed displays: it is placed again at the next lock");
    }

    static List<UnfoldDisplay> Displays()
    {
        var all = new List<UnfoldDisplay>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
        {
            var i = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>(), szDevice = "" };
            if (!GetMonitorInfoW(m, ref i)) return true;
            double scale = Win32.GetDpiForMonitor(m, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
            var r = i.rcMonitor;
            all.Add(new UnfoldDisplay(i.szDevice.TrimStart('\\', '.'), r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, scale));
            return true;
        }, IntPtr.Zero);
        return all;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEXW { public int cbSize; public Win32.RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
    delegate bool MonitorEnum(IntPtr mon, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum each, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFOEXW mi);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
}
