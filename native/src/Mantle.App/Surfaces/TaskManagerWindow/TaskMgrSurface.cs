using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>
/// Round 3c, App half: Mantle's task manager, RAM first (TM-001), as an ISLAND WINDOW, from the Product Designer's native spec
/// apps-r3/native/TASK-MANAGER.md (proto/designs b1854f3). FUNCTION from Electron master 6f5735bb lib/features/taskmgr.js.
/// <list type="bullet">
/// <item>A real top-level window ("Mantle Task Manager": on the bar's window list and in Alt+Tab), no system title bar, its
/// client area ONE island (radius 20, the Levitate layers) on a clear backdrop. A click outside does not close it.</item>
/// <item>Opens on taskmgr.open (Ctrl+Shift+Esc, the launcher row, the command); again = to the front, restored. Close
/// (its button, Alt+F4, the bar's Close) DESTROYS it; minimise is allowed. A game start closes it (taskmgr.close).</item>
/// <item>640 x 560 centred on the work area with the pointer, at least 520 x 420, resizable from its edges, place and size
/// remembered (taskmgr.place). "Maximised" = the work area less 12 all round.</item>
/// <item>It tells the feature what it is (taskmgr.view: visible, focused, minimised); the feature samples only while visible.</item>
/// </list>
/// The rows, find, keys and states are in TaskMgrSurface.List.cs. In --test it follows TestQuiet (never activated; quiet:
/// alpha 0, click-through; out of the app lists).
/// </summary>
[Mantle.App.Shell.Surface("taskmgr", AtStart = true)]
internal sealed partial class TaskMgrSurface : Mantle.App.Shell.ISurface
{
    public const double Radius = 8,   // LvRadiusCtlL (Theme/Levitate.xaml:104); DWMWCP_ROUND matches it (PD T2 t_420e84)
                         WDip = 640, HDip = 560, MinW = 520, MinH = 420, Air = 12, HeaderDip = 56;

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _openSub, _closeSub, _modelSub, _iconsSub;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _panelGrid = null!, _header = null!;
    Border _panel = null!;
    LevitatePanel? _lev;
    bool _dark, _shown, _closing, _focused, _minimized, _ownMax, _fixing;
    RectInt32 _beforeMax;
    double _scale = 1;
    DispatcherQueueTimer? _placeT;

    public bool Shown => _shown;

    Brush Lv(string key) => IslandsInk.Token(_dark, key, _ctx.Log.Line);

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark && _win != null) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
        _openSub = ctx.On<JsonElement>(TaskMgrFeature.OpenEvent, e => Open(e));
        _closeSub = ctx.On<JsonElement>(TaskMgrFeature.CloseEvent, e => CloseNow(Str(e, "why") ?? "the feature closed it", told: true));
        _modelSub = ctx.On<JsonElement>(TaskMgrFeature.ModelEvent, OnModel);
        _iconsSub = ctx.On<JsonElement>(TaskMgrFeature.IconsEvent, OnIcons);
        ctx.Log.Line("listening for Ctrl+Shift+Esc and the launcher row; no window until the first open");
    }

    // ---- open: made each time (Close destroys it) ----

    void Open(JsonElement e)
    {
        // which step of the open is running: a failure names it (diagnosis for r3-all run 46513358930, an empty COMException)
        string step = "again";
        try
        {
            if (_win != null && !_closing)
            {
                // again: to the front, restored if minimised
                if (_win.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) op.Restore();
                if (!_ctx.Test) { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Win32.SetForegroundWindow(_hwnd); }
                _ctx.Log.Line("brought to the front");
                Told(true, null);
                return;
            }
            step = "Make";
            Make();
            step = "Place";
            Place(e.ValueKind == JsonValueKind.Object && e.TryGetProperty("place", out var p) ? p : default);
            step = "Show";
            Crumb(_ctx.Test ? "show: AppWindow.Show(false)" : "show: Activate");
            if (_ctx.Test) _win!.AppWindow.Show(false);
            else _win!.Activate();
            step = "after Show";
            _shown = true;
            _closing = false;
            Play(true, null);
            Loading();                                                      // placeholders if the first sample is over 300 ms
            View();
            _ctx.Log.Line("shown (" + (Str(e, "via") ?? "open") + ")");
            Told(true, null);
        }
        catch (Exception x) when (x is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line($"did not open at {step}: {Brief(x)}");
            foreach (var line in Details(x)) _ctx.Log.Line("  " + line);
            if (step != "again") LetGo(step);                               // the next open really makes a new window
            _shown = false;
            Told(false, $"at {step}: {Brief(x)}");
            _ = _ctx.CallAsync("taskmgr.closed");
        }
    }

    /// <summary>A window that failed while it was made, placed or shown is let go: closed (its Closing handler stands
    /// aside, _closing), its layers released, every handle and the rows cleared. Before this, _win stayed set and the next
    /// open only said "brought to the front" over a window that never opened (r3-all run 46519094348).</summary>
    void LetGo(string step)
    {
        var win = _win;
        _closing = true;
        StopTimers();
        try { win?.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _lev?.Release(); _lev = null;
        _win = null; _hwnd = IntPtr.Zero; _focused = false; _minimized = false; _ownMax = false;
        ForgetRows();
        _closing = false;
        _ctx.Log.Line($"let the half-made window go (it failed at {step}); the next open makes a new one");
    }

    /// The window's own outcome to the feature (taskmgr.shown), so a waiting taskmgr.open (the top bar) says the truth.
    void Told(bool ok, string? error) =>
        _ = _ctx.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = ok, ["error"] = error });

    /// --test: one line before each WinUI / Win32 call of the open, so the last one names the call that failed.
    void Crumb(string what) { if (_ctx.Test) _ctx.Log.Line(what); }

    static string OneLine(string? s) => string.IsNullOrEmpty(s) ? "(no message)" : s.Replace('\r', ' ').Replace('\n', ' ').Trim();

    /// "COMException 0x80004005: message": the type, the HResult in hex and the message.
    static string Brief(Exception x) => $"{x.GetType().Name} 0x{x.HResult:X8}: {OneLine(x.Message)}";

    /// The stack (its first 15 frames) and every inner exception.
    static System.Collections.Generic.IEnumerable<string> Details(Exception x)
    {
        var frames = (x.StackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (frames.Length == 0) yield return "stack: (none)";
        int n = 0;
        foreach (var f in frames) { if (++n > 15) { yield return $"... {frames.Length - 15} more frame(s)"; break; } yield return f.Trim(); }
        for (var i = x.InnerException; i != null; i = i.InnerException) yield return "inner: " + Brief(i);
    }

    void Make()
    {
        Crumb("make: Build (the island's contents)");
        Build();                                                            // TaskMgrSurface.List.cs: the island's contents
        Crumb("make: new Window");
        _win = new Window { Title = TaskMgrLook.WindowTitle, Content = _root };
        Crumb("make: OverlappedPresenter.Create");
        var p = OverlappedPresenter.Create();
        Crumb("make: presenter IsResizable/IsMaximizable/IsMinimizable");
        p.IsResizable = true; p.IsMaximizable = true; p.IsMinimizable = true;
        // the system's border (its resize grips round the edges) but no title bar: the island draws its own header
        Crumb("make: SetBorderAndTitleBar(true, false)");
        p.SetBorderAndTitleBar(true, false);
        Crumb("make: AppWindow.SetPresenter");
        _win.AppWindow.SetPresenter(p);
        Crumb("make: AppWindow.IsShownInSwitchers");
        _win.AppWindow.IsShownInSwitchers = !_ctx.Test;                     // a real window: in Alt+Tab (TestQuiet: not)
        Crumb("make: SystemBackdrop = TransparentBackdrop");
        _win.SystemBackdrop = new TransparentBackdrop();
        Crumb("make: GetWindowHandle");
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        Crumb("make: DwmSetWindowAttribute border colour");
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        // T2: the system border, grips and shadow stay, rounded by DWM (8 at 96 DPI) to match the island's radius 8
        Crumb("make: DwmSetWindowAttribute corner preference");
        int round = Win32.DWMWCP_ROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        Crumb("make: ex-style (GetWindowLongPtr, SetWindowLongPtr)");
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if (_ctx.Test) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        Crumb("make: TransparentBackdrop.MakeSeeThrough");
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        Crumb("make: GetDpiForWindow");
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        Crumb("make: Activated, AppWindow.Changed and AppWindow.Closing handlers");
        _win.Activated += (_, a) => { _focused = a.WindowActivationState != WindowActivationState.Deactivated; View(); };
        _win.AppWindow.Changed += OnChanged;
        _win.AppWindow.Closing += (_, a) =>
        {
            // Close, Alt+F4, the bar's Close: sink out, then the window is destroyed (it is here to free RAM)
            if (_closing) return;
            a.Cancel = true;
            CloseNow("closed", told: false);
        };
        _root.SizeChanged += (_, _) => DragRegions();
        Crumb("make: ApplyTheme");
        ApplyTheme();
        _ctx.Log.Line("made the window (" + (!_ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: never activated, alpha 0, click-through" : "test, visible: never activated") + ")");
    }

    /// <summary>The saved place if it still fits a work area, else 640 x 560 centred on the work area with the pointer.</summary>
    void Place(JsonElement saved)
    {
        double s = _scale;
        Crumb("place: GetCursorPos");
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var pt);
        Crumb("place: DisplayArea.GetFromPoint");
        var area = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest) ?? DisplayArea.Primary;
        Crumb("place: DisplayArea.WorkArea");
        var work = area.WorkArea;
        RectInt32 r;
        if (saved.ValueKind == JsonValueKind.Object && Num(saved, "x") is double x && Num(saved, "y") is double y && Num(saved, "w") is double w && Num(saved, "h") is double h)
        {
            r = new RectInt32((int)Math.Round(x * s), (int)Math.Round(y * s), (int)Math.Round(Math.Max(MinW, w) * s), (int)Math.Round(Math.Max(MinH, h) * s));
            var onIt = DisplayArea.GetFromRect(r, DisplayAreaFallback.None);
            if (onIt == null) { _ctx.Log.Line("the saved place is on no display now; centred instead"); r = Centred(work, s); }
        }
        else r = Centred(work, s);
        Crumb($"place: AppWindow.MoveAndResize {r.X},{r.Y} {r.Width}x{r.Height}");
        _win!.AppWindow.MoveAndResize(r);
    }

    static RectInt32 Centred(RectInt32 work, double s)
    {
        int w = (int)Math.Round(Math.Min(WDip * s, work.Width - 2 * Air * s)), h = (int)Math.Round(Math.Min(HDip * s, work.Height - 2 * Air * s));
        return new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
    }

    /// <summary>Size, place and state changes: the minimum size held, "maximised" = the work area less 12 (never edge to
    /// edge), the place saved 500 ms after the last move, and the feature told when it is minimised or back.</summary>
    void OnChanged(AppWindow w, AppWindowChangedEventArgs e)
    {
        if (_fixing) return;
        if (e.DidPresenterChange || e.DidSizeChange || e.DidPositionChange)
        {
            if (w.Presenter is OverlappedPresenter p)
            {
                bool min = p.State == OverlappedPresenterState.Minimized;
                if (min != _minimized) { _minimized = min; View(); }
                if (p.State == OverlappedPresenterState.Maximized)
                {
                    _fixing = true;
                    try
                    {
                        p.Restore();
                        if (_ownMax) { w.MoveAndResize(_beforeMax); _ownMax = false; }
                        else
                        {
                            _beforeMax = new RectInt32(w.Position.X, w.Position.Y, w.Size.Width, w.Size.Height);
                            var work = (DisplayArea.GetFromWindowId(w.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
                            int a = (int)Math.Round(Air * _scale);
                            w.MoveAndResize(new RectInt32(work.X + a, work.Y + a, work.Width - 2 * a, work.Height - 2 * a));
                            _ownMax = true;
                        }
                    }
                    finally { _fixing = false; }
                    return;
                }
            }
            int mw = (int)Math.Round(MinW * _scale), mh = (int)Math.Round(MinH * _scale);
            if (e.DidSizeChange && (w.Size.Width < mw || w.Size.Height < mh))
            {
                _fixing = true;
                try { w.Resize(new SizeInt32(Math.Max(mw, w.Size.Width), Math.Max(mh, w.Size.Height))); } finally { _fixing = false; }
            }
            if (!_minimized && (e.DidSizeChange || e.DidPositionChange)) { SavePlaceSoon(); LevPlace(); }
        }
    }

    void SavePlaceSoon()
    {
        _placeT ??= _ctx.Dispatcher.CreateTimer();
        _placeT.Interval = TimeSpan.FromMilliseconds(500);
        _placeT.IsRepeating = false;
        _placeT.Tick -= OnPlaceTick; _placeT.Tick += OnPlaceTick;
        _placeT.Stop(); _placeT.Start();
    }

    void OnPlaceTick(DispatcherQueueTimer t, object o)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        t.Stop();
        if (_win == null || _ownMax) return;                                // a "maximised" size is not the one to remember
        var a = _win.AppWindow;
        double s = _scale;
        _ = _ctx.CallAsync("taskmgr.place", new JsonObject
        {
            ["x"] = Math.Round(a.Position.X / s), ["y"] = Math.Round(a.Position.Y / s), ["w"] = Math.Round(a.Size.Width / s), ["h"] = Math.Round(a.Size.Height / s),
        });
    }

    /// <summary>The header is the drag area, except its controls (Minimise and Close at right); InputNonClientPointerSource
    /// takes the caption rect in the window's pixels.</summary>
    void DragRegions()
    {
        if (_win == null) return;
        try
        {
            double s = _scale;
            double w = _root.ActualWidth;
            double controls = 8 + 2 * 32 + 4;                               // Minimise and Close, 32 each, padding 8 at right
            var caption = new RectInt32(0, 0, (int)Math.Round(Math.Max(0, w - controls) * s), (int)Math.Round(HeaderDip * s));
            InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, new[] { caption });
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line("the header could not be made the drag area (" + e.GetType().Name + "); the window moves only by keyboard (Alt+Space)");
        }
    }

    /// The feature's sampling follows this (1.5 s focused, 3 s behind, none minimised or hidden).
    void View()
    {
        _ = _ctx.CallAsync("taskmgr.view", new JsonObject { ["visible"] = _shown && !_closing, ["focused"] = _focused, ["minimized"] = _minimized });
        if (_updates != null) _updates.Text = TaskMgrLook.UpdatesLine(_focused);   // the foot follows the real rate
    }

    /// LiftIn on open, SinkOut on close (about the centre); reduced motion: a 120 ms fade only.
    void Play(bool inward, Action? done)
    {
        Track[] tracks = LevitateMotion.Reduced()
            ? new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, LevitateTokens.Ease) }
            : inward ? Motion.LiftIn : Motion.SinkOut;
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0.5);
    }

    /// <summary>Close: the island sinks out, then the window is destroyed and the feature told (unless it asked).</summary>
    void CloseNow(string why, bool told)
    {
        if (_win == null || _closing) return;
        _closing = true;
        _shown = false;
        StopTimers();
        _ctx.Log.Line("closing (" + why + ")");
        if (!told) _ = _ctx.CallAsync("taskmgr.closed");
        var win = _win;
        Play(false, () =>
        {
            try { win.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            if (ReferenceEquals(_win, win)) { _lev?.Release(); _lev = null; _win = null; _hwnd = IntPtr.Zero; ForgetRows(); }
            _closing = false;
            _ctx.Log.Line("destroyed");
        });
    }

    public void Show(string why) => _ = _ctx.CallAsync("taskmgr.open", new JsonObject { ["via"] = why });
    public void Hide(string why) => CloseNow(why, told: false);

    public void Destroy(string why)
    {
        _themeSub?.Dispose(); _openSub?.Dispose(); _closeSub?.Dispose(); _modelSub?.Dispose(); _iconsSub?.Dispose();
        StopTimers(); _placeT?.Stop();
        _lev?.Release(); _lev = null;
        _closing = true;
        try { _win?.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _win = null; _shown = false;
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        ListTheme();                                                        // TaskMgrSurface.List.cs
    }

    static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Num(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
