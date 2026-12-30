using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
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
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>
/// Mantle's task manager as an ISLAND WINDOW, from the Product Designer's native spec apps-r3/native/TASK-MANAGER.md
/// (proto/designs b1854f3). FUNCTION from Electron master 6f5735bb lib/features/taskmgr.js. This file is the window's life:
/// <list type="bullet">
/// <item>A real top-level window ("Mantle Task Manager": on the bar's window list and in Alt+Tab), no system title bar, its
/// client area ONE island (radius 8, the Levitate layers) on a clear backdrop. A click outside does not close it.</item>
/// <item>Opens on taskmgr.open (Ctrl+Shift+Esc, the launcher row, the command); again = to the front, restored. Close
/// (its button, Alt+F4, the bar's Close) DESTROYS it, with its shell and every page, or only hides it, asleep, while "Keep Task Manager ready" is on (.Keep.cs). A game start closes it (taskmgr.close).</item>
/// <item>1000 x 700 centred on the work area with the pointer, at least 560 x 420, resizable from its edges, place and size
/// remembered (taskmgr.place). "Maximised" = the work area less 12 all round.</item>
/// <item>It tells the feature what it is (taskmgr.view: visible, focused, minimised); the feature samples only while visible.</item>
/// </list>
/// What it holds is TaskMgrSurface.Shell.cs (header, rail, bar, notes, states, foot, keys), .Menu.cs, .Ask.cs and .Host.cs (what
/// the shell may use of this PC). In --test it is out of the app lists, and
/// quiet (TestQuiet) means never activated, alpha 0, click-through.
/// </summary>
[Mantle.App.Shell.Surface("taskmgr", AtStart = true)]
internal sealed partial class TaskMgrSurface : Mantle.App.Shell.ISurface, Mantle.App.Shell.ISurfaceSaysGone
{
    Action? _saysGone;   // lane n-bar-panels: opened from the bar during a game, it rests again once its window is gone
    Action? Mantle.App.Shell.ISurfaceSaysGone.Gone { get => _saysGone; set => _saysGone = value; }

    public const double Radius = 8,   // LvRadiusCtlL (Theme/Levitate.xaml:104); DWMWCP_ROUND matches it (PD T2 t_420e84)
                         WDip = 1000, HDip = 700, MinW = 560, MinH = 420, Air = 12, HeaderDip = 56;

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _openSub, _closeSub;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _panelGrid = null!, _header = null!;
    Border _panel = null!;
    LevitatePanel? _lev;
    bool _dark, _shown, _closing, _focused, _minimized, _ownMax, _fixing;
    RectInt32 _beforeMax;
    TaskMgrPlace.Box _grownAt;                                              // where "maximised" put it
    double _scale = 1;
    DispatcherQueueTimer? _placeT;

    public bool Shown => _shown;
    /// An invisible test. A test the PC shows takes the keyboard like the real window, or no key test can reach it (as Files does).
    static bool Quiet => Mantle.App.Host.Quiet;
    Mantle.App.Shell.Diagnostics.OpenWatch? _timing;                         // NOTE-906..911: how long an open takes, one log line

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
        _live = this;
        _timing = new(ctx.Dispatcher, ctx.Log.Line, () => _hwnd, ctx.Test);
        ctx.Log.Line("listening for Ctrl+Shift+Esc and the launcher row; no window until the first open");
    }

    // ---- open: made each time (Close destroys it) ----

    void Open(JsonElement e)
    {
        // which step of the open is running: a failure names it (diagnosis for r3-all run 46513358930, an empty COMException)
        string step = "again";
        try
        {
            if (_win != null && !_closing && _shown)
            {
                // again: to the front, restored if minimised
                if (_win.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) op.Restore();
                if (!Quiet) { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Win32.SetForegroundWindow(_hwnd); }
                if (Str(e, "view") is { Length: > 0 } go) _shell?.Go(go);
                _ctx.Log.Line("brought to the front");
                Told(true, null);
                return;
            }
            step = "Make";
            bool kept = Kept;
            _timing?.Start(Asked(e), kept, Str(e, "via") ?? "open", Str(e, "view") is { Length: > 0 } on ? " at " + on : "");
            if (kept) Unfold(); else { ForgetShell(); Make(); }
            step = "Place";
            Place(e.ValueKind == JsonValueKind.Object && e.TryGetProperty("place", out var p) ? p : default);
            step = "Show";
            WindowFrame.Off(_hwnd);                                         // no bare frame before the island is there
            Crumb(Quiet ? "show: AppWindow.Show(false)" : "show: Activate");
            if (Quiet) _win!.AppWindow.Show(false);
            // asked for from a shortcut, the launcher or the bar: Activate alone may leave the keyboard in the app before it
            else { _win!.Activate(); Win32.SetForegroundWindow(_hwnd); }
            step = "after Show";
            _timing?.Shown();
            _shown = true;
            _closing = false;
            if (kept) LevPlace();                                           // the same size and place as last time raises no event of its own
            Play(true, WindowFrame.BackAfter(_hwnd));
            step = "Open the page";
            if (kept) _shell!.Open(Str(e, "view"));                         // still asleep: it reads once, at View
            View();                                                         // before the page opens: it may read at once
            if (!kept) _shell!.Open(Str(e, "view"));
            FocusPage();
            RowsSeen();
            _ctx.Log.Line("shown (" + (Str(e, "via") ?? "open") + (kept ? ", it was kept ready" : "") + ")");
            Told(true, null);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            if (step != "again") _timing?.Failed();
            _ctx.Log.Line($"did not open at {step}: {Brief(x)}");
            foreach (var line in Details(x)) _ctx.Log.Line("  " + line);
            if (step != "again") LetGo("it failed at " + step);                               // the next open really makes a new window
            _shown = false;
            Told(false, $"at {step}: {PlatformWords.Why(x)}");
            _ = _ctx.CallAsync("taskmgr.closed");
        }
    }

    /// <summary>A window that failed while it was made, placed or shown is let go: closed (its Closing handler stands
    /// aside, _closing), its layers released, every handle and the rows cleared. Before this, _win stayed set and the next
    /// open only said "brought to the front" over a window that never opened (r3-all run 46519094348).</summary>
    void LetGo(string why)
    {
        var win = _win;
        _closing = true;
        ForgetShell();
        WindowFrame.Close(win);
        _lev?.Release(); _lev = null;
        _win = null; _hwnd = IntPtr.Zero; _focused = false; _minimized = false; _ownMax = false;
        _closing = false;
        _ctx.Log.Line($"let the window go ({why}); the next open makes a new one");
    }

    /// When it was asked for (<see cref="TaskMgrFeature.Open"/> says it); now, when it does not say.
    static long Asked(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("at", out var v) && v.TryGetInt64(out long at) ? at : System.Diagnostics.Stopwatch.GetTimestamp();

    /// NOTE-907: the page has something to use: its rows, or the word that there are none. Reading and a failure are neither.
    void RowsSeen() { if (_shell?.State.Kind is StateKind.Ready or StateKind.Empty or StateKind.NoResults) _timing?.Rows(); }

    /// The window's own outcome to the feature (taskmgr.shown), so a waiting taskmgr.open (the top bar) says the truth.
    void Told(bool ok, string? error) =>
        _ = _ctx.CallAsync("taskmgr.shown", new JsonObject { ["ok"] = ok, ["error"] = error });

    /// --test: one line before each WinUI / Win32 call of the open, so the last one names the call that failed.
    void Crumb(string what) { if (_ctx.Test) _ctx.Log.Line(what); }

    static string OneLine(string? s) => string.IsNullOrEmpty(s) ? "(no message)" : s.Replace('\r', ' ').Replace('\n', ' ').Trim();

    /// "COMException 0x80004005 < ...": the type and the HResult in hex, inner ones too.
    static string Brief(Exception x) => PlatformWords.Kind(x);

    /// The stack (its first 15 methods, no file names).
    static System.Collections.Generic.IEnumerable<string> Details(Exception x)
    {
        var frames = (x.StackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (frames.Length == 0) yield return "stack: (none)";
        int n = 0;
        foreach (var f in frames) { if (++n > 15) { yield return $"... {frames.Length - 15} more frame(s)"; break; } yield return PlatformWords.Frame(f); }
    }

    void Make()
    {
        Crumb("make: Build (the island's contents)");
        Build();                                                            // TaskMgrSurface.Shell.cs: the island's contents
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
        if (_ctx.Test) ex |= Win32.WS_EX_TOOLWINDOW;
        if (Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        Crumb("make: TransparentBackdrop.MakeSeeThrough");
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        Crumb("make: DwmSetWindowAttribute dark frame");
        WindowFrame.Theme(_hwnd, _dark, _ctx.Log.Line);
        Crumb("make: GetDpiForWindow");
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        Crumb("make: WindowIdentity.Set (icon, taskbar group)");
        if (!WindowIdentity.Set(_win.AppWindow, _hwnd, "mantle-taskmgr.ico", "Mantle.TaskManager", _ctx.Log.Line))
            _shell?.SetNote("icon", "The task manager's own icon is missing from Mantle's folder, so the bar shows the default one.");
        Crumb("make: Activated, AppWindow.Changed and AppWindow.Closing handlers");
        _win.Activated += (_, a) => { _focused = a.WindowActivationState != WindowActivationState.Deactivated; if (!_focused) _shell?.CloseMenu(); View(); };
        _win.AppWindow.Changed += OnChanged;
        _win.AppWindow.Closing += (_, a) =>
        {
            // Close, Alt+F4, the bar's Close: sink out, then the window is destroyed (it is here to free RAM)
            if (_closing) return;
            a.Cancel = true;
            CloseNow("closed", told: false);
        };
        _root.SizeChanged += (_, _) => Fit();
        var root = _root;
        root.Loaded += (_, _) =>
        {
            if (root.XamlRoot is not { } x) return;
            x.Changed += (_, _) =>                                          // on another screen, or Windows' scale changed
            {
                if (_closing || !ReferenceEquals(root, _root) || root.XamlRoot is not { } now || Math.Abs(_scale - now.RasterizationScale) < .001) return;
                _scale = now.RasterizationScale;
                DragRegions(); LevPlace();
            };
        };
        OnTop();
        Crumb("make: ApplyTheme");
        ApplyTheme();
        _ctx.Log.Line("made the window (" + (!_ctx.Test ? "live" : Quiet ? "test: never activated, alpha 0, click-through" : "test, visible: takes the keyboard") + ")");
    }

    /// <summary>The saved place if it still fits a work area, else 1000 x 700 centred on the work area with the pointer.</summary>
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
            if (!CanGrab(r, s)) { _ctx.Log.Line("the saved place is on no display now; centred instead"); r = Centred(work, s); }
        }
        else r = Centred(work, s);
        Crumb($"place: AppWindow.MoveAndResize {r.X},{r.Y} {r.Width}x{r.Height}");
        _win!.AppWindow.MoveAndResize(r);
    }

    static bool CanGrab(RectInt32 r, double s)
    {
        var all = DisplayArea.FindAll();
        var areas = new System.Collections.Generic.List<TaskMgrPlace.Box>();
        for (int i = 0; i < all.Count; i++) areas.Add(BoxOf(all[i].WorkArea));   // by index: the projected list has no enumerator under AOT
        return TaskMgrPlace.CanGrab(BoxOf(r), areas, s);
    }

    static RectInt32 Centred(RectInt32 work, double s)
    {
        var b = TaskMgrPlace.Centred(BoxOf(work), WDip, HDip, Air, s);
        return new RectInt32(b.X, b.Y, b.W, b.H);
    }

    static TaskMgrPlace.Box BoxOf(RectInt32 r) => new(r.X, r.Y, r.Width, r.Height);
    static TaskMgrPlace.Box BoxOf(AppWindow w) => new(w.Position.X, w.Position.Y, w.Size.Width, w.Size.Height);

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
                if (min != _minimized)
                {
                    _minimized = min;
                    if (min && _shell?.Settings.HideWhenMinimized == true && !_closing) { CloseNow("minimised, and \"Hide when minimized\" is on", told: false); return; }
                    if (min) _shell?.CloseMenu();
                    View();
                }
                if (p.State == OverlappedPresenterState.Maximized) { p.Restore(); ToggleMax(); return; }
            }
            int mw = (int)Math.Round(MinW * _scale), mh = (int)Math.Round(MinH * _scale);
            if (e.DidSizeChange && (w.Size.Width < mw || w.Size.Height < mh))
            {
                _fixing = true;
                try { w.Resize(new SizeInt32(Math.Max(mw, w.Size.Width), Math.Max(mh, w.Size.Height))); } finally { _fixing = false; }
            }
            if (!_minimized && (e.DidSizeChange || e.DidPositionChange))
            {
                if (_ownMax && !TaskMgrPlace.StillGrown(_ownMax, _grownAt, BoxOf(w))) { _ownMax = false; DrawMax(); }   // dragged or resized by hand
                SavePlaceSoon(); LevPlace();
            }
        }
    }

    /// The maximise button, a double click on the header, Win+Up: the work area less 12 all round, and back.
    void ToggleMax()
    {
        if (_win == null) return;
        var w = _win.AppWindow;
        _fixing = true;
        try
        {
            if (_ownMax) { w.MoveAndResize(_beforeMax); _ownMax = false; }
            else
            {
                _beforeMax = new RectInt32(w.Position.X, w.Position.Y, w.Size.Width, w.Size.Height);
                var work = (DisplayArea.GetFromWindowId(w.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
                int a = (int)Math.Round(Air * _scale);
                w.MoveAndResize(new RectInt32(work.X + a, work.Y + a, work.Width - 2 * a, work.Height - 2 * a));
                _grownAt = BoxOf(w);
                _ownMax = true;
            }
        }
        finally { _fixing = false; }
        DrawMax();
        LevPlace();
    }

    /// Settings > Always on top. Never in a test: its window stays under everything.
    void OnTop()
    {
        if (_win?.AppWindow.Presenter is not OverlappedPresenter p || _shell == null) return;
        bool want = _shell.Settings.AlwaysOnTop;
        if (_ctx.Test) { if (want) _ctx.Log.Line("always on top is on (not in a test)"); return; }
        if (p.IsAlwaysOnTop == want) return;
        p.IsAlwaysOnTop = want;
        _ctx.Log.Line("always on top " + (want ? "on" : "off"));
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

    /// <summary>The header is the drag area, except its controls: the strips between them, in the window's pixels
    /// (InputNonClientPointerSource). A menu, the open rail or a question over it takes the clicks instead.</summary>
    void DragRegions()
    {
        if (_win == null) return;
        try
        {
            double w = _root.ActualWidth, at = 0;
            var strips = new System.Collections.Generic.List<RectInt32>();
            void To(double end) { if (end - at >= 4) strips.Add(new RectInt32((int)Math.Ceiling(at * _scale), 0, (int)Math.Floor((end - at) * _scale), (int)Math.Round(HeaderDip * _scale))); }
            if (!Covered)
                foreach (var e in new FrameworkElement[] { _railBtn, _findPlate, _caption })
                {
                    if (e.ActualWidth <= 0) continue;
                    double x = e.TransformToVisual(_root).TransformPoint(default).X;
                    To(x);
                    at = x + e.ActualWidth;
                }
            if (!Covered) To(w);
            InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, strips.ToArray());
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
        _shell?.View(_shown && !_closing, _focused, _minimized);
        DrawFoot();                                                         // it says the real rate
    }

    /// LiftIn on open, SinkOut on close (about the centre); reduced motion: a 120 ms fade only.
    void Play(bool inward, Action? done)
    {
        Track[] tracks = LevitateMotion.Reduced()
            ? new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, LevitateTokens.Ease) }
            : inward ? Motion.LiftIn : Motion.SinkOut;
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0.5);
    }

    /// <summary>Close: the island sinks out, then the window is destroyed (or hidden, .Keep.cs) and the feature told (unless it asked).</summary>
    void CloseNow(string why, bool told)
    {
        if (_win == null || _closing || !_shown) return;
        if (_keep) Sleep(); else ForgetShell();
        _closing = true;
        _shown = false;
        _timing?.Gone();
        _ctx.Log.Line("closing (" + why + ")");
        _ = _ctx.CallAsync("taskmgr.view", new JsonObject { ["visible"] = false, ["focused"] = false, ["minimized"] = false });
        if (!told) _ = _ctx.CallAsync("taskmgr.closed");
        var win = _win;
        WindowFrame.Off(_hwnd);                                             // nothing but the island sinks out
        Play(false, () =>
        {
            if (_keep && ReferenceEquals(_win, win) && _shell != null) { HideKept(win); return; }
            if (ReferenceEquals(_win, win)) ForgetShell();                  // the switch went off on the way out
            WindowFrame.Close(win);                                         // off the screen first, then taken down
            if (ReferenceEquals(_win, win)) { _lev?.Release(); _lev = null; _win = null; _hwnd = IntPtr.Zero; _ownMax = false; _minimized = false; _pages.Clear(); }
            bool gone = _win == null;
            _closing = false;
            _ctx.Log.Line("destroyed");
            if (gone) _saysGone?.Invoke();
        });
    }

    public void Show(string why) => _ = _ctx.CallAsync("taskmgr.open", new JsonObject { ["via"] = why });
    public void Hide(string why) => CloseNow(why, told: false);

    public void Destroy(string why)
    {
        _themeSub?.Dispose(); _openSub?.Dispose(); _closeSub?.Dispose();
        if (ReferenceEquals(_live, this)) _live = null;
        _closing = true;
        _timing?.Gone();
        ForgetShell(); _placeT?.Stop();
        WindowFrame.Close(_win);
        _lev?.Release(); _lev = null;
        _win = null; _shown = false;
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    void ApplyTheme()
    {
        WindowFrame.Theme(_hwnd, _dark, _ctx.Log.Line);
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        ShellTheme();                                                       // TaskMgrSurface.Shell.cs
    }

    static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Num(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
