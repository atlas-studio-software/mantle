using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.Core.Features.Desktop;
using Mantle.Core.Look;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Desktop;

// THE DESKTOP LAYER (ui/desktop/, lib/windows.js createDesktop, main.js attachDesktop; lane native-r7-desktop).
//
// Live: one frameless, transparent, never-activated, out-of-the-app-lists window the size of the PRIMARY display, put
// behind every app as part of the desktop by the sidecar's `desktop {hwnd}` (Win11 24H2+: a child of Progman straight
// UNDER the icon view and in front of the wallpaper, mode progman-front; else the WorkerW modes), rechecked every 30 s
// in progman-front. Explorer's icon view sits over it and takes every click; Mantle draws no icons of its own.
// --test: an ordinary 960x540 window that is NEVER attached (a dry run, logged), see-through so the test's own backdrop
// shows (Electron's #1a1c20 stand-in is a colour literal the native lint refuses), TestQuiet unless MANTLE_TEST_VISIBLE=1.
// MANTLE_TEST_DESKTOP (test only, DeskFixture) freezes the clock and replaces the readings so every runner draws the same.
//
// Log lines the tests read: "desktop: shown ...", "desktop: panes (physical px on screen) ...", "desktop: theme ...",
// "desktop: menu opened at ...", "desktop: menu: <row> ...", and every dry run.

[Mantle.App.Shell.Surface("desktop", AtStart = true)]
internal sealed partial class DesktopSurface : Mantle.App.Shell.ISurface
{
    // ---- wired by App.xaml.cs (block "desktop wiring") ----
    static IPlatform? _platform;
    static Action<Action>? _postHost;
    static Func<Func<ShellState, ShellState>, bool>? _setState;
    static Func<bool>? _paused;
    static long s_attached;   // the layer's hwnd while it is under the icons (live), for the put-back release

    /// The sidecar (for the live attach / recheck) and the "desktop" state piece, both on the host thread; paused = Windows
    /// was put back from the tray (a layer that closes then is not made again, DESK-013).
    public static void Wire(IPlatform platform, Action<Action> postHost, Func<Func<ShellState, ShellState>, bool> setState, Func<bool>? paused = null)
    {
        _platform = platform; _postHost = postHost; _setState = setState; _paused = paused;
    }

    /// Put back from the tray (DESK-013, main.js rest list): the layer is detached from Explorer's desktop window
    /// (desktop {detach:true}), on the host thread while the sidecar still runs. Nothing when it was never put there.
    public static IReadOnlyList<(string Label, Func<Task<PlatformReply>> Run)> Releases()
    {
        long h = System.Threading.Interlocked.Exchange(ref s_attached, 0);
        if (h == 0 || _platform is not { } p) return Array.Empty<(string, Func<Task<PlatformReply>>)>();
        if (Current is { } cur) cur._ctx.Dispatcher.TryEnqueue(() => cur._recheckT?.Stop());   // or it re-places the layer while it is detached
        return new (string, Func<Task<PlatformReply>>)[] { ("the desktop layer", async () => await p.CallAsync("desktop",
            new JsonObject { ["hwnd"] = h.ToString(CultureInfo.InvariantCulture), ["detach"] = true }, TimeSpan.FromMilliseconds(4000))) };
    }

    static bool Paused() { try { return _paused?.Invoke() == true; } catch { return false; } }

    /// The live instance (the deskmenu surface opens its menu through it).
    internal static DesktopSurface? Current { get; private set; }

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    Window? _win;
    Grid? _root;
    IntPtr _hwnd;
    DeskPanes? _panes;
    DeskFixture? _fx;
    bool _dark, _widgetsOn = true, _shown, _awake;
    readonly List<IDisposable> _subs = new();
    DispatcherQueueTimer? _clockT, _statsT, _mcT, _recheckT, _reportT;
    int _mcFails, _mcChain;
    SysStats _stats = new();
    string _lastRects = "";
    DeskMenuWindow? _menu;
    // made again (DESK-011..013) and fitted to the display (DESK-016)
    ShellWatch? _shellWatch;
    IReadOnlyList<long> _remakeAt = Array.Empty<long>();
    bool _held, _destroyed, _burstPending;
    string? _fitPending, _mode;
    string _burstWhy = "";
    DispatcherQueueTimer? _burstT;
    int _made, _shellBackCount;
    long _shellBackAt = long.MinValue / 2;
    DeskStats.View? _lastStats;
    DeskMenuKeys? _keys;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public bool Shown => _shown && _win != null && (AppWin() is { } a ? a.IsVisible : Win32.IsWindowVisible(_hwnd));

    // lane r17-desktop-show: every window has a number; a late show meant for a closed or replaced one is dropped
    readonly DeskShowGate _gate = new();
    bool _saidNoApp;
    const long WS_CHILD = 0x40000000L;

    /// WinUI's AppWindow for the layer's window, or null: none made yet, closed, or (live) a child of Explorer's desktop
    /// after the sidecar's attach (SetParent + WS_CHILD), where Window.AppWindow can be null. The first null on a live
    /// window is said once; the shows, hides and reads then go through the window handle (DeskShowGate.Road).
    AppWindow? AppWin()
    {
        if (_win == null) return null;
        AppWindow? a;
        try { a = _win.AppWindow; } catch (Exception) { a = null; }
        if (a == null && !_saidNoApp) {
            _saidNoApp = true;
            _ctx.Log.Line($"its window has no AppWindow now ({(IsChild() ? "a child of Explorer's desktop" : "not a child window")}): it is shown, hidden and read through its window handle");
        }
        return a;
    }

    bool IsChild() => _hwnd != IntPtr.Zero && (Win32.GetWindowLongPtr(_hwnd, Win32.GWL_STYLE).ToInt64() & WS_CHILD) != 0;

    /// The window's place and size in physical px on screen: the AppWindow's for a top-level window (as before), the
    /// window rect for a child of Explorer's desktop (an AppWindow's Position is not screen px there) or with no AppWindow.
    (global::Windows.Graphics.PointInt32 Pos, global::Windows.Graphics.SizeInt32 Size) Where()
    {
        if (!IsChild() && AppWin() is { } a) return (a.Position, a.Size);
        if (_hwnd != IntPtr.Zero && Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var r))
            return (new global::Windows.Graphics.PointInt32(r.Left, r.Top), new global::Windows.Graphics.SizeInt32(r.Right - r.Left, r.Bottom - r.Top));
        return (default, default);
    }

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        if (DesktopLayer.NotMade(Host.Args) is { } none) {   // DESK-014: no window, nothing subscribed, no menu; the state says why
            SetDesktopPiece(new DesktopPiece(false, null, none));
            ctx.Log.Line(none);
            return;
        }
        Current = this;
        if (ctx.Test) {
            _fx = DeskFixture.Parse(Host.Env("MANTLE_TEST_DESKTOP"), out var err);
            if (err != null) ctx.Log.Line(err);
            if (_fx != null) ctx.Log.Line("a --test run with MANTLE_TEST_DESKTOP: the clock, numbers, Mission Control and strip are its made-up readings");
        }
        MakeWindow();
        _subs.Add(ctx.On<ThemePayload>("theme", t => { _dark = t.Theme == "dark"; Paint(); ctx.Log.Line($"theme {t.Theme}: the panes repainted"); }));
        _subs.Add(ctx.OnState(s => Strip(s)));
        _subs.Add(ctx.On<DeskWidgets>("deskmenu.widgets", w => SetWidgets(w.On, "the switch")));
        // with made-up readings the card counts as seen unless they say "never": what this PC remembers plays no part
        if (_fx != null) { _mcSeen = !_fx.McNever; ShowMc(); }
        else _subs.Add(ctx.On<DeskMcSeen>("deskmenu.mcseen", m => { _mcSeen = McProbe.Shown(_mcSeen, m.Answered); ShowMc(); }));
        _subs.Add(ctx.On<WidgetHideOn>("widgethide.on", w => { _coverOn = w.On; CoverSync(w.On ? "the feature is on" : "the feature is off"); }));
        _subs.Add(ctx.On<DeskMenuShow>("deskmenu.show", m => OpenMenu(m.X, m.Y, m.Seq, "a right-click on the desktop")));
        _subs.Add(ctx.On<DeskMenuHide>("deskmenu.hide", h => CloseMenu(h.Why)));
        if (_fx?.WidgetsOff == true) SetWidgets(false, "MANTLE_TEST_DESKTOP");
        Paint();
        Strip(ctx.State);
        PaintClock();
        SetDesktopPiece(ctx.Test ? new DesktopPiece(false, null, DesktopLayer.TestNeverAttached) : null);
        ctx.Log.Line($"made hidden ({(ctx.Test ? Host.Quiet ? "test: quiet" : "test: visible" : "live")}); the clock, the System numbers and the Mission Control check wait until it is shown");
        // shown here, before the bar's first show, so the bar lands in front of it (the app's front window is the bar's)
        // A --test run shows the layer only when it brings MANTLE_TEST_DESKTOP (the desktop's own tests and screenshot
        // pair): an ordinary 960x540 window in every other run became the app's front window ahead of the bar (ci smoke)
        // and sat where the bench's focus checks open their apps (run 43029127051).
        if (ctx.Test && _fx == null) ctx.Log.Line("not shown: a --test run without MANTLE_TEST_DESKTOP keeps the layer made and parked");
        else FirstShow();
    }

    /// The layer's window and panes (at start, and again when it closed while Mantle runs).
    void MakeWindow()
    {
        var ctx = _ctx;
        _panes = new DeskPanes(B, ctx.Log.Line);
        _root = new Grid { Background = new SolidColorBrush() };
        _root.Children.Add(_panes.Shade);
        _root.Children.Add(_panes.Cluster);
        WallMake();   // lane n-wall-player: Mantle's own wallpaper, under the panes
        AutomationProperties.SetAutomationId(_root, "desktop.layer");
        AutomationProperties.SetName(_root, "Desktop layer");   // a panel with no name has no automation peer: the tests read its theme here
        _win = new Window { Title = "Mantle desktop", Content = _root };
        _gate.Made();
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false;   // not resizable even in --test: a resizable borderless window stayed a white sheet on the runner
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new Mantle.App.Surfaces.Osd.SeeThroughBackdrop(ctx.Log.Line);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        Mantle.App.Shell.Windowing.WindowKinds.Frameless(_hwnd);
        Mantle.App.Shell.Windowing.WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _panes.Glass(_hwnd);   // the see-through look (look.md SEE-013): each pane's picture follows the window
        _win.AppWindow.Changed += (_, e) => { if (e.DidPositionChange && _shown) _panes?.GlassMoved("moved"); };
        Place();
        _root.SizeChanged += (_, _) => { Fit(); QueueReport("a resize"); };
        _panes.Cluster.SizeChanged += (_, _) => QueueReport("a layout change");
        // the strip's room is what the other three leave, so it follows their sizes too (the Mission Control tile shrinks
        // from its 132 DIP frame to a note when the dashboard is down: the strip was left at the old room, cut short)
        foreach (var pane in new FrameworkElement[] { _panes.Clock, _panes.Stats, _panes.Mc })
            pane.SizeChanged += (_, _) => { if (_root != null && _root.ActualHeight > 0) _panes?.FitHeight(_root.ActualHeight); };

        // closed while Mantle runs (Explorer restarted and took its child with it; a test closes it): made again (DESK-011)
        var win = _win;
        win.Closed += (_, _) => Gone(win, "its window closed");
        win.AppWindow.Destroying += (_, _) => Gone(win, "its window was destroyed");
    }

    void FirstShow()
    {
        if (_win == null) return;
        StartShellWatch();
        if (_ctx.Test) {
            Show("Mantle started");
            _ctx.Log.Line("dry run (--test): would ask the sidecar to put the layer under the icons (desktop {hwnd}); nothing was sent, Explorer was not touched");
            return;
        }
        // live: held hidden until it is under the icons (main.js applyLive 0b, 'at start'). Shown first, a refused attach
        // left a full-screen window over every app (the bench's passive sidecar: its focus checks failed, run 43038770664);
        // out of tries it is closed, never shown (GiveUp)
        _held = true;
        _ctx.Log.Line("held hidden until it is under the icons (shown over the apps it would sit above every window)");
        DeskShowGate.Observe(RemakeAsync(0, false, "at start"), _ctx.Log.Line, "the first try to put it under the icons");
    }

    /// The window's place: the primary display's bounds live; an ordinary 960x540 window in --test, at the work area's corner + 40.
    void Place()
    {
        var mon = Win32.MonitorFromPoint(new Win32.POINT { X = 0, Y = 0 }, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfoW(mon, ref mi);
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        if (_ctx.Test) {
            int w = (int)Math.Round(DesktopLayer.TestWidth * scale), h = (int)Math.Round(DesktopLayer.TestHeight * scale);
            _win!.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(mi.rcWork.Left + 40, mi.rcWork.Top + 40, w, h));
        } else {
            var r = mi.rcMonitor;
            _win!.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
        }
    }

    void Fit()
    {
        if (_root == null || _panes == null) return;
        bool shortWin = _root.ActualHeight > 0 && _root.ActualHeight <= 760;
        _panes.Paint(_dark, shortWin);
        _panes.FitHeight(_root.ActualHeight);
    }

    void Paint()
    {
        if (_root == null || _panes == null) return;
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _panes.Paint(_dark, _root.ActualHeight > 0 && _root.ActualHeight <= 760);
        AutomationProperties.SetItemStatus(_root, _dark ? "dark" : "light");
        _menu?.Paint(_dark);
    }

    // ---- ISurface ----

    public void Show(string why)
    {
        if (_win == null) { if (DesktopLayer.NotMade(Host.Args) is { } none) _ctx.Log.Line($"nothing to show ({why}): {none}"); return; }
        // showInactive, never activated: an Activate (the menu's road) made the layer the app's front window, ahead of
        // the bar (ci smoke: MainWindowHandle) and took the foreground for a moment (bench focus checks). It draws without
        // one; what kept it a white sheet was a resizable presenter (CI 43023226210).
        // Live, this runs after the sidecar made the window a child of Explorer's desktop, where Window.AppWindow can be
        // null (lane r17-desktop-show: showing through it threw a NullReferenceException from UnderTheIconsAsync):
        // then the handle is shown, without activation
        var app = AppWin();
        if (DeskShowGate.Road(app != null) == "app") app!.Show(false);
        else Win32.ShowWindow(_hwnd, Win32.SW_SHOWNOACTIVATE);
        // the presenter puts frame bits back at a show; StripFrame writes WS_POPUP, so never on a child (it would undo the attach)
        if (DeskShowGate.StripFrame(IsChild())) Mantle.App.Shell.Windowing.WindowKinds.StripFrame(_hwnd);
        _shown = true;
        _panes?.GlassUp(_dark);
        _wall?.Visible(true);
        var (pos, size) = Where();
        string where = _ctx.Test ? "as an ordinary window (a test run never puts it under the icons)" : "on the primary display";
        _ctx.Log.Line($"shown {where} at {pos.X},{pos.Y} {size.Width}x{size.Height} px, scale {(Win32.GetDpiForWindow(_hwnd) / 96.0).ToString("0.##", CultureInfo.InvariantCulture)} ({why})");
        StartShellWatch();
        Wake(why);
        CoverSync("shown");
        QueueReport("shown");
    }

    public void Hide(string why)
    {
        if (_win == null) return;
        CloseMenu(why);
        if (AppWin() is { } app) app.Hide();
        else Win32.ShowWindow(_hwnd, 0 /* SW_HIDE */);
        _shown = false;
        _wall?.Visible(false);
        _panes?.GlassDown();
        _ctx.Log.Line($"parked, hidden ({why})");
        Rest(why);
    }

    public void Destroy(string why)
    {
        _destroyed = true;
        _gate.Destroyed();
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        _awake = false;
        foreach (var t in new[] { _clockT, _statsT, _mcT, _recheckT, _reportT, _burstT }) t?.Stop();
        _ladder?.Cancel();
        _shellWatch?.Dispose(); _shellWatch = null;
        StopCover();
        System.Threading.Interlocked.Exchange(ref s_attached, 0);
        _mcChain++;
        CloseMenu(why);
        WallEnd();
        _panes?.GlassRelease();
        try { _win?.Close(); } catch (Exception e) { _ctx.Log.Line("its window did not close: " + PlatformWords.Kind(e)); }
        _win = null; _root = null; _panes = null; _shown = false;
        if (Current == this) Current = null;
        _ctx.Log.Line($"destroyed ({why})");
    }

    // ---- the state piece and the live attach (never in --test) ----

    void SetDesktopPiece(DesktopPiece? d)
    {
        if (d == null || _setState == null || _postHost == null) return;
        var set = _setState;
        _postHost(() => set(s => s with { Desktop = d }));
    }

    /// <paramref name="gen"/>: the number of the window this try is for (DeskShowGate); an answer that lands after that
    /// window closed or was replaced changes nothing (Late says why) and the try counts as not run.
    async Task<(bool Ok, string? Mode, string? Error, string? Late)> AttachAsync(string why, int gen)
    {
        var hwnd = _hwnd;
        var r = await Sidecar("desktop", new JsonObject { ["hwnd"] = hwnd.ToInt64().ToString(CultureInfo.InvariantCulture) });
        if (_gate.Late(gen) is { } late) return (false, null, null, late);
        if (!r.Ok) {
            SetDesktopPiece(new DesktopPiece(false, null, DesktopLayer.AttachFailed(r.Error ?? "no reason came back", _held)));
            _ctx.Log.Line($"NOT under the icons: {r.Error} ({why})");
            return (false, null, r.Error ?? "no reason came back", null);
        }
        string? mode = r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        _mode = mode;
        _gate.Attached(gen);
        System.Threading.Interlocked.Exchange(ref s_attached, hwnd.ToInt64());
        SetDesktopPiece(new DesktopPiece(true, mode, DesktopLayer.Attached(mode)));
        _ctx.Log.Line($"under the icons ({mode ?? "mode not reported"}) ({why})");
        if (mode == "progman-front") {
            _recheckT ??= Timer(TimeSpan.FromMilliseconds(DesktopLayer.RecheckMs), () => _ = RecheckAsync(), repeat: true);
            _recheckT.Start();
        }
        return (true, mode, null, null);
    }

    /// Explorer just drew its wallpaper again: look at the layer's place once, a moment after (WALL-313). Any thread; nothing when the
    /// layer is not under the icons.
    internal static void RecheckSoon()
    {
        if (System.Threading.Interlocked.Read(ref s_attached) == 0 || Current is not { } d) return;
        d._ctx.Dispatcher.TryEnqueue(() => {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || Current != d) return;
            d._soonT ??= d.Timer(TimeSpan.FromMilliseconds(1500), () => { if (System.Threading.Interlocked.Read(ref s_attached) != 0) _ = d.RecheckAsync(); });
            d._soonT.Stop();
            d._soonT.Start();
        });
    }
    DispatcherQueueTimer? _soonT;

    bool _recheckBad;
    async Task RecheckAsync()
    {
        if (Vanished("it was gone at a look at its place")) return;
        int gen = _gate.Gen;
        var r = await Sidecar("desktop", new JsonObject { ["hwnd"] = _hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["recheck"] = true });
        if (_gate.Late(gen) != null) return;   // an answer about a window that was replaced or closed since
        if (!r.Ok) { _recheckBad = true; SetDesktopPiece(new DesktopPiece(false, "progman-front", DesktopLayer.RecheckFailed(r.Error ?? "no reason came back"))); return; }
        if (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("moved", out var mv) && mv.ValueKind == JsonValueKind.True)
            _ctx.Log.Line(DesktopLayer.RecheckMoved(r.Result.TryGetProperty("covering", out var cv) && cv.ValueKind == JsonValueKind.String ? cv.GetString() : null));
        if (_recheckBad) { _recheckBad = false; SetDesktopPiece(new DesktopPiece(true, "progman-front", DesktopLayer.RecheckBack)); }
    }

    /// A sidecar call from this UI thread: sent on the host thread, answered back here.
    Task<PlatformReply> Sidecar(string verb, JsonObject args)
    {
        var tcs = new TaskCompletionSource<PlatformReply>();
        var q = _ctx.Dispatcher;
        if (_platform == null || _postHost == null) { tcs.SetResult(PlatformReply.Fail(PlatformOutcome.Refused, "the desktop layer was not wired to the sidecar")); return tcs.Task; }
        var p = _platform;
        _postHost(async () => {
            PlatformReply r;
            try { r = await p.CallAsync(verb, args, TimeSpan.FromMilliseconds(4000)); }
            catch (Exception e) { r = PlatformReply.Fail(PlatformOutcome.Refused, PlatformWords.Why(e)); }
            if (!q.TryEnqueue(() => tcs.TrySetResult(r))) tcs.TrySetResult(r);
        });
        return tcs.Task;
    }

    // ---- the widgets ----

    DispatcherQueueTimer Timer(TimeSpan due, Action tick, bool repeat = false)
    {
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = due; t.IsRepeating = repeat;
        t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; tick(); };
        return t;
    }

    /// The widgets run only while the layer is shown: the clock's tick, the System numbers' read every 5 s and the Mission
    /// Control check start here, and a parked, held or closed layer has none of them (no timer, no read, no request).
    /// Electron's page kept ticking under a hidden window; here a hidden layer costs nothing (the idle-CPU promise).
    void Wake(string why)
    {
        if (_awake || _destroyed) return;
        _awake = true;
        StartClock(); StartStats(); StartMc(why);
        _ctx.Log.Line($"widgets awake: the clock, the System numbers and the Mission Control check run while it is shown ({why})");
    }

    void Rest(string why)
    {
        if (!_awake) return;
        _awake = false;
        _clockT?.Stop(); _statsT?.Stop(); _mcT?.Stop();
        _mcChain++;   // a check still out is stale when it lands
        _ctx.Log.Line($"widgets resting: no clock tick, no System read and no Mission Control check while it is hidden ({why})");
        CoverSync(why);   // nothing shown, nothing watched
    }

    void StartClock()
    {
        PaintClock();
        if (_fx?.Now != null) { _ctx.Log.Line($"the clock is frozen at {DeskClock.Of(_fx.Now.Value).Text} (MANTLE_TEST_DESKTOP)"); return; }
        if (_clockParked) return;   // under a window, faded out: Unpark starts it again
        _clockT ??= Timer(TimeSpan.FromMilliseconds(1000), () => {
            if (!_awake || _clockParked) return;
            PaintClock();
            _clockT!.Interval = TimeSpan.FromMilliseconds(DeskClock.NextDelayMs(DateTime.Now));
            _clockT.Start();
        });
        _clockT.Interval = TimeSpan.FromMilliseconds(DeskClock.NextDelayMs(DateTime.Now));
        _clockT.Start();
    }

    void PaintClock()
    {
        var now = _fx?.Now ?? DateTime.Now;
        _panes?.SetClock(DeskClock.Of(now), _dateLine.Of(now));
    }
    readonly DeskClock.DateLineCache _dateLine = new();

    void StartStats()
    {
        if (_fx?.Stats != null) { _panes?.SetStats(_fx.Stats); return; }
        _panes?.SetStats(_lastStats ?? DeskStats.Boot);
        _stats = new SysStats();   // the CPU share is since the last read: after a rest that would be the whole rest, so sample afresh
        ReadStats();
        _statsT ??= Timer(TimeSpan.FromMilliseconds(DeskStats.EveryMs), ReadStats, repeat: true);
        if (!_statsParked) _statsT.Start();
    }

    void ReadStats()
    {
        if (!_awake || _statsParked) return;
        var s = _stats;
        _ = Task.Run(() => s.Read()).ContinueWith(t => _ctx.Dispatcher.PostUi("the desktop stats", () => { _lastStats = t.Result; if (_awake) _panes?.SetStats(t.Result); }), TaskScheduler.Default);
    }

    void StartMc(string why)
    {
        int chain = ++_mcChain;
        _mcFails = 0;
        if (_fx != null) {
            _mcSeen = McProbe.Shown(_mcSeen, _fx.McOk);   // made up, so nothing is kept
            ShowMc();
            if (_fx.McOk) _panes?.SetMc(true, McNote.Live);
            else _panes?.SetMc(false, McProbe.Offline(_fx.McReason!, McProbe.NextDelayMs(1), _fx.Now ?? DateTime.Now));
            return;
        }
        _ = ProbeAsync(chain);
    }

    async Task ProbeAsync(int chain)
    {
        if (chain != _mcChain) return;   // rested or restarted since this check was planned
        bool ok = false; string reason = "";
        try {
            using var r = await Http.GetAsync(McProbe.Origin + "/", HttpCompletionOption.ResponseHeadersRead);
            ok = (int)r.StatusCode < 500;
            if (!ok) reason = $"it answered {(int)r.StatusCode} {r.ReasonPhrase}";
        } catch (Exception e) { reason = PlatformWords.Why(e); }
        if (string.IsNullOrEmpty(reason) && !ok) reason = McProbe.NoReason;
        if (chain != _mcChain) return;   // stopped or restarted while it was out: stale
        _mcFails = ok ? 0 : _mcFails + 1;
        int next = McProbe.NextDelayMs(_mcFails);
        _panes?.SetMc(ok, ok ? McNote.Live : McProbe.Offline(reason, next, DateTime.Now));
        _mcT?.Stop();
        _mcT = Timer(TimeSpan.FromMilliseconds(next), () => _ = ProbeAsync(chain));
        _mcT.Start();
        bool first = ok && !_mcSeen;
        _mcSeen = McProbe.Shown(_mcSeen, ok);
        ShowMc();
        if (!first) return;
        var kept = await _ctx.CallAsync("deskmenu.mcSeen", new JsonObject());   // kept for the next start; a failed save is said there
        if (!kept.Ok) _ctx.Log.Line("that Mission Control answered was not kept: " + kept.Error);
    }

    /// Mission Control has answered on this PC, in an earlier run or this one: its card is drawn (McProbe.Shown).
    bool _mcSeen;
    void ShowMc() { if (_panes?.SetMcShown(_mcSeen) == true) QueueReport("the Mission Control card"); }

    static class McNote
    {
        /// The dashboard answers: Electron mounts it at half scale in an iframe; that needs WebView2 natively (not yet).
        public const string Live = "Mission Control answers at 127.0.0.1:7373; its live view is not drawn here yet.";
    }

    void Strip(ShellState s)
    {
        if (_panes == null) return;
        var rows = _fx?.Strip ?? DeskStrip.Rows(s, hasWall: _wall?.Showing != null);
        if (!_panes.SetStrip(rows, s.Mode == ShellMode.Test)) return;   // the same rows: no rebuild, no report
        string line = rows.Count == 0 ? "nothing" : string.Join("; ", System.Linq.Enumerable.Select(rows, r => r.Title));
        if (line != _stripSaid) { _stripSaid = line; _ctx.Log.Line($"strip: {(rows.Count == 0 ? "hidden (nothing needs attention)" : rows.Count + " row(s): " + line)}"); }
        QueueReport("the strip changed");
    }
    string _stripSaid = "";

    void SetWidgets(bool on, string why)
    {
        _widgetsOn = on;
        _panes?.SetWidgets(on);
        _ctx.Log.Line($"widgets {(on ? "shown" : "hidden")} ({why})");
        if (_ctx != null && _panes != null) CoverSync("the widgets switch");
    }

    internal bool WidgetsOn => _widgetsOn;

    // ---- the pane rects (DESK-094 / 095): physical px on screen, coalesced 120 ms, only when they changed ----

    void QueueReport(string why)
    {
        if (_reportT == null) { _reportT = Timer(TimeSpan.FromMilliseconds(120), Report); }
        _reportT.Stop(); _reportT.Start();
    }

    void Report()
    {
        if (_win == null || _panes == null || _root?.XamlRoot == null || !_shown) return;
        // no size: not laid out yet (its first layout asks again), or Windows Explorer ended and took the window with it a
        // moment ago. Nobody sees widgets there, and "all of them at 0,0,0,0" was told as if somebody did
        if (_root.ActualWidth <= 0 || _root.ActualHeight <= 0) return;
        double scale = _root.XamlRoot.RasterizationScale;
        var pos = Where().Pos;
        var parts = new List<string>();
        var rects = new List<(string, int, int, int, int)>();
        foreach (var p in new[] { _panes.Clock, _panes.Stats, _panes.Mc, _panes.Strip }) {
            string key = (string)p.Tag;
            if (p.Visibility != Visibility.Visible || p.ActualWidth <= 0) { parts.Add($"{key}=0,0,0,0"); continue; }
            var at = p.TransformToVisual(_root).TransformPoint(new global::Windows.Foundation.Point(0, 0));
            var r = DesktopLayer.ToScreen(at.X, at.Y, p.ActualWidth, p.ActualHeight, pos.X, pos.Y, scale);
            parts.Add($"{key}={r.X},{r.Y},{r.Width},{r.Height}");
            rects.Add((key, (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
        }
        string line = string.Join(" ", parts);
        if (line == _lastRects) return;
        _lastRects = line;
        _panes.GlassMoved("laid out");   // a pane that moved inside the window: its picture is lined up again
        _areas = WidgetCover.Areas(rects);
        _ctx.Log.Line($"panes (physical px on screen): {line} (scale {scale.ToString("0.##", CultureInfo.InvariantCulture)}, window {_root.ActualWidth.ToString("0", CultureInfo.InvariantCulture)}x{_root.ActualHeight.ToString("0", CultureInfo.InvariantCulture)} DIP)");
        CoverSync("the widgets moved");
    }

    // ---- the menu ----

    /// Open the menu with its panel's corner on the screen point (physical px).
    internal void OpenMenu(int x, int y, int seq, string why)
    {
        var since = System.Diagnostics.Stopwatch.StartNew();
        if (_menu != null) CloseMenu("another right-click on the desktop");
        _menu = new DeskMenuWindow(_ctx, _dark, _widgetsOn, PickAsync, () => CloseMenu("a click outside it"), () => CloseMenu("Esc"));
        var r = _menu.Open(x, y, () => since.Elapsed.TotalMilliseconds);
        _ctx.Log.Line($"menu opened at {r.X},{r.Y} {r.Width}x{r.Height} px for the point {x},{y} ({why})");
        // MENU KEYS (DESK-118..120): live always; a --test run only with MANTLE_TEST_DESKMENU_KEYS=1 (DeskMenuKeys)
        bool keysTest = _ctx.Test && Host.Env(DeskMenuKeys.TestEnv) == "1";
        if (!_ctx.Test || keysTest) {
            _keys ??= new DeskMenuKeys(_ctx.Dispatcher, MenuKey, _ctx.Log.Line, keysTest);
            if (_keys.Arm()) _ctx.Log.Line($"menu keys: Up, Down, Home, End and Enter are the menu's while it is open{(keysTest ? $" ({DeskMenuKeys.TestEnv}=1)" : "")}");
        }
        if (seq > 0) _ = _ctx.CallAsync("deskmenu.ack", new JsonObject { ["seq"] = seq });
    }

    /// The test road (deskmenu surface): open at the fixture's point, else 300,200 px into the layer.
    internal void OpenMenuForTest(string why)
    {
        var pos = _win != null ? Where().Pos : new global::Windows.Graphics.PointInt32();
        var at = _fx?.MenuAt ?? (300, 200);
        OpenMenu(pos.X + at.X, pos.Y + at.Y, 0, why);
    }

    internal bool MenuOpen => _menu != null;

    internal void CloseMenu(string why)
    {
        if (_menu == null) return;
        _keys?.Disarm();
        _menu.Close();
        _menu = null;
        _ctx.Log.Line($"menu closed ({why})");
    }

    void MenuKey(string key)
    {
        if (_menu == null) return;
        _ctx.Log.Line("menu key " + _menu.Key(key, () => CloseMenu("Enter with no row highlighted")));
    }

    async Task<string?> PickAsync(DeskMenuRow row)
    {
        if (row.Id == "widgets") {
            bool on = !_widgetsOn;
            var r = await _ctx.CallAsync("deskmenu.setWidgets", new JsonObject { ["on"] = on });
            string? why = !r.Ok ? r.Error : r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False
                ? (r.Result.TryGetProperty("reason", out var rr) ? rr.GetString() : "no reason was given") : null;
            _ctx.Log.Line($"menu: {row.Label}: {(why == null ? "done" : "did not work: " + why)}");
            if (why == null) { SetWidgets(on, "the desktop menu"); CloseMenu("a pick"); }
            return why;
        }
        var args = new JsonObject();
        if (row.Section != null) args["section"] = row.Section;
        if (row.Command == "settings.open") args["via"] = DeskMenu.Via;
        var res = await _ctx.CallAsync(row.Command!, args);
        _ctx.Log.Line($"menu: {row.Label}: {(res.Ok ? "done" : "did not work: " + res.Error)} ({row.Command}{(row.Section != null ? " " + row.Section : "")})");
        if (res.Ok) CloseMenu("a pick");
        return res.Ok ? null : res.Error;
    }

    // ---- tokens ----

    readonly HashSet<string> _missing = new();
    Brush B(string key)
    {
        string theme = _dark ? "Dark" : "Light";
        foreach (var d in Application.Current.Resources.MergedDictionaries)
            if (Find(d, key, theme) is Brush b) return b;
        if (_missing.Add(key)) _ctx?.Log.Line($"the theme token {key} is missing from Theme/Tokens.xaml, so that part is drawn clear");
        return new SolidColorBrush();
    }
    static object? Find(ResourceDictionary d, string key, string theme)
    {
        if (d.ThemeDictionaries.TryGetValue(theme, out var td) && td is ResourceDictionary t && t.TryGetValue(key, out var v)) return v;
        foreach (var m in d.MergedDictionaries) if (Find(m, key, theme) is { } x) return x;
        return null;
    }
}

/// <summary>The test road for the menu: <c>--test-surface=show:deskmenu</c> opens it on the desktop layer, hide closes it.</summary>
[Mantle.App.Shell.Surface("deskmenu")]
internal sealed class DeskMenuSurface : Mantle.App.Shell.ISurface
{
    Mantle.App.Shell.ISurfaceContext? _ctx;
    public bool Shown => DesktopSurface.Current?.MenuOpen == true;
    public void Create(Mantle.App.Shell.ISurfaceContext ctx) { _ctx = ctx; }
    public void Show(string why)
    {
        if (DesktopSurface.Current is not { } d) { _ctx?.Log.Line($"no desktop layer to open the menu on ({why})"); return; }
        d.OpenMenuForTest(why);
    }
    public void Hide(string why) => DesktopSurface.Current?.CloseMenu(why);
    public void Destroy(string why) => DesktopSurface.Current?.CloseMenu(why);
}
