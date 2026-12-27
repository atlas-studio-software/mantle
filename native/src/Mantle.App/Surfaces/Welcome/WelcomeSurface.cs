using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Welcome;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Welcome;

/// <summary>
/// The welcome window (Electron's ui/welcome/*): three cards on a new profile, and again from Settings. When it is due and what
/// is recorded is Core's <see cref="WelcomeHost"/> and <see cref="WelcomeCommands"/>; which card, which button and which words is
/// <see cref="WelcomeFlow"/>'s. This surface only draws that and sends back what was pressed.
/// <list type="bullet">
/// <item>Made on first use, a new window each time, and nothing of it stays after it closes.</item>
/// <item>An ordinary window: in the taskbar and Alt+Tab, never on top of other windows, and a click elsewhere leaves it open.</item>
/// <item>Taken away by a rest (a game) it is unanswered: <c>welcome.closed {taken}</c>, and Core brings it back later.</item>
/// </list>
/// The content is in .View.cs, the keyboard in .Keys.cs. In --test it follows TestQuiet: never activated by Mantle; quiet, it is
/// also alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("welcome")]
internal sealed partial class WelcomeSurface : Mantle.App.Shell.ISurface
{
    public const double Radius = 14;
    const int PaintedByMs = 120, DisplaysMs = 400, GoneByMs = 600;
    static readonly Thickness Room = new(44, 24, 44, 88);                  // the float shadow's room

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _cornersSub;
    Window? _win;
    IntPtr _hwnd;
    Image _shadow = null!;
    LevitatePanel? _lev;
    bool _dark = true, _shown, _closing, _painted;
    int _seq, _frames;
    string _shadowKey = "", _placeKey = "";
    double _need, _scale = 1;
    (double X, double Y, double W, double H, double OX, double OY, double OW, double OH) _at;
    DispatcherQueueTimerLike? _paintTimer, _goneTimer, _displayTimer;
    DisplayAreaWatcher? _displays;
    bool _displaysCounted;
    CornersState? _corners;

    public bool Shown => _shown;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
        _cornersSub = ctx.On<JsonElement>("corners.state", OnCorners);
    }

    /// The live corners: replayed on listening, and a change while the card is open swaps the block in place.
    void OnCorners(JsonElement st)
    {
        if (CornersState.Read(st) is not { } live) return;
        _corners = live;
        if (_win == null || _closing) return;
        _flow.CornersAnswer(live);
        Guarded("could not be drawn", () => { DrawCorners(); Fit(); });
    }

    // ---- open ----

    /// surface.show welcome, only from Core's WelcomeCommands. Already open = the same window, restored and in front.
    public void Show(string why)
    {
        if (_win != null && !_closing)
        {
            if (_win.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore(_takeKeys);
            if (_takeKeys) { string said = Focus.Raise(_hwnd); if (Win32.GetForegroundWindow() != _hwnd) _ctx.Log.Line("asked to the front: " + said); }
            return;
        }
        string? no = null;
        try { Open(); }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { no = e.GetType().Name; }
        if (no == null) return;
        DropWindow();
        throw new InvalidOperationException("the welcome window could not be drawn (" + no + ")");   // the caller says it, with this reason
    }

    void Open()
    {
        DropWindow();                                                      // the one still leaving
        _painted = false; _frames = 0;
        int open = ++_seq;
        KeysMode();                                                        // WelcomeSurface.Keys.cs
        _flow = new WelcomeFlow();
        _flow.State(_ctx.Test, Mantle.App.Host.Installed);                 // an installed copy is uninstalled in Windows, any other by its task
        _flow.CornersAnswer(_corners);
        Make();
        Draw();                                                            // WelcomeSurface.View.cs
        Measure();
        Place();
        KeyboardBefore();
        if (!_takeKeys) _win!.AppWindow.Show(false);                       // TestQuiet: never activated by Mantle
        else _win!.Activate();
        WindowKinds.StripFrame(_hwnd);
        _shown = true;
        Play(true, null);
        CompositionTarget.Rendering += Frame;
        _paintTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, PaintedByMs, () => Painted(open));   // a hidden test window draws no frames
        WatchDisplays();
        FocusOn("next");
    }

    /// Two frames after the show the first one is on screen.
    void Frame(object? sender, object e) { if (++_frames >= 2) Painted(_seq); }

    void Painted(int open)
    {
        CompositionTarget.Rendering -= Frame;
        _paintTimer?.Stop(); _paintTimer = null;
        if (_painted || !_shown || open != _seq) return;
        _painted = true;
        if (_win != null) Guarded("could not be drawn", Fit);              // the real fonts are measured by now
        KeyboardCheck(open, (has, why) => _ = _ctx.CallAsync("welcome.shown", new JsonObject { ["keyboard"] = has, ["why"] = why }));
    }

    /// It broke while open: gone, and Core keeps it owed to the next start.
    async void Broke(string why)
    {
        DropWindow();
        _ctx.Log.Line("the welcome " + why);
        var r = await _ctx.CallAsync("welcome.failed", new JsonObject { ["why"] = why });
        if (!r.Ok) _ctx.Log.Line("welcome.failed did not go through: " + r.Error);
    }

    bool Guarded(string what, Action run)
    {
        try { run(); return true; }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            Broke($"{what} ({e.GetType().Name})");
            return false;
        }
    }

    void Make()
    {
        Build();                                                           // WelcomeSurface.View.cs
        _win = new Window { Title = FirstRun.Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        if (Mantle.App.Host.Quiet)
        {
            long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
            Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
            Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        }
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        Window made = _win;
        _win.AppWindow.Closing += (_, e) => { e.Cancel = true; if (made == _win) ClosedByHand(); };        // Alt+F4, or Close in the taskbar
        _win.Closed += (_, _) => { if (made == _win && !_closing) { _win = null; Broke("closed by itself"); } };
        // no icon of its own was ever drawn (Electron showed its own default one): the Settings window's stands for Mantle here
        if (!WindowIdentity.Set(_win.AppWindow, _hwnd, "mantle-settings.ico", "Mantle.Welcome", _ctx.Log.Line)) _ctx.Log.Line("the welcome's icon file is missing next to the app");
        ApplyTheme();
    }

    // ---- where ----

    void Fit() { Measure(); Place(); }

    /// Centred on the primary display's work area, unless it was dragged.
    void Place()
    {
        DisplayArea? area = DisplayArea.Primary;
        if (area == null || area.WorkArea.Width <= 0) { _ctx.Log.Line("the display reports no size; the welcome stays where it is"); return; }
        var wa = area.WorkArea;
        var mid = new Win32.POINT { X = wa.X + wa.Width / 2, Y = wa.Y + wa.Height / 2 };
        double s = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(mid, 2), 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
        var r = WelcomeHost.Card(wa.X / s, wa.Y / s, wa.Width / s, wa.Height / s, _need);
        if (_panel.Height != r.H) _panel.Height = r.H;
        if (_panel.Width != r.W) _panel.Width = r.W;
        int x = (int)Math.Round((r.X - Room.Left) * s), y = (int)Math.Round((r.Y - Room.Top) * s);
        int w = (int)Math.Round((r.W + Room.Left + Room.Right) * s), h = (int)Math.Round((r.H + Room.Top + Room.Bottom) * s);
        string key = FormattableString.Invariant($"{x},{y},{w},{h}@{s}");
        if (key == _placeKey) return;                                      // a drag is kept until the size or the display changes
        _placeKey = key; _scale = s;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var now);
        if (now.Right - now.Left != w || now.Bottom - now.Top != h)        // it crossed to a display with another scale, which resized it
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Shadow(w, h, s, r.W, r.H);
        var o = area.OuterBounds;
        _at = (r.X, r.Y, r.W, r.H, o.X / s, o.Y / s, o.Width / s, o.Height / s);
        Glass(0, 0);
    }

    /// The wallpaper behind the glass, for where the card is now.
    void Glass(double byX, double byY) => _lev?.Place(_at.OW, _at.OH, _at.X + byX - _at.OX, _at.Y + byY - _at.OY, _at.W, _at.H, _dark);

    void Shadow(int wp, int hp, double s, double cardW, double cardH)
    {
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (wp <= 0 || hp <= 0 || key == _shadowKey) return;
        _shadowKey = key;
        var boxes = new[] { new CssShadow.Box(Room.Left, Room.Top, cardW, cardH, Radius) };
        var dq = DispatcherQueue.GetForCurrentThread();
        Window? made = _win;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, boxes, LevitateShadow.Float);
            dq?.PostUi("the welcome's shadow", () =>
            {
                if (key != _shadowKey || _win == null || made != _win) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    /// Only while it is open: a display plugged in, unplugged or changed puts the card back in the middle.
    void WatchDisplays()
    {
        try
        {
            _displaysCounted = false;
            var made = _displays = DisplayArea.CreateWatcher();
            void Changed() => _ctx.Dispatcher.PostUi("displays changed", () =>
            {
                if (!_displaysCounted || _displays != made) return;
                _displayTimer?.Stop();
                _displayTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, DisplaysMs, () =>
                {
                    _displayTimer = null;
                    if (_win == null || _closing) return;
                    _placeKey = "";
                    Guarded("could not be placed", Fit);
                });
            });
            made.EnumerationCompleted += (_, _) => _displaysCounted = true;
            made.Added += (_, _) => Changed();
            made.Removed += (_, _) => Changed();
            made.Updated += (_, _) => Changed();
            made.Start();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            _displays = null;
            _ctx.Log.Line($"Windows' list of displays could not be watched ({e.GetType().Name}); the welcome stays where it opened");
        }
    }

    // ---- motion and leaving ----

    static readonly Track[] In =
    {
        new("opacity", 0, 1, WelcomeFlow.FadeInMaxMs, 0, LevitateTokens.Ease),
        new("translateY", 8, 0, WelcomeFlow.SlideMaxMs, 0, LevitateTokens.Ease),
        new("scale", 0.985, 1, WelcomeFlow.SlideMaxMs, 0, LevitateTokens.Ease),
    };
    static readonly Track[] Out =
    {
        new("opacity", 1, 0, WelcomeFlow.OutMs, 0, LevitateTokens.Ease),
        new("scale", 1, 0.985, WelcomeFlow.OutMs, 0, LevitateTokens.Ease),
    };

    void Play(bool inward, Action? done)
    {
        var tracks = inward ? In : Out;
        if (LevitateMotion.Reduced()) tracks = Mantle.Core.Look.Levitate.Motion.Reduce(tracks);   // one short fade, no travel
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0.5);
    }

    /// Skip, Esc or the last button: Core records first, then the card goes; a record that failed leaves the card with the reason.
    async void Answer(string how)
    {
        int open = _seq;
        var r = await _ctx.CallAsync("welcome.done", new JsonObject { ["how"] = how });
        if (open != _seq || _win == null) return;
        if (r.Ok) { Leave(taken: false); return; }
        var step = _flow.DoneAnswer(false, r.Error);
        Guarded("could not be drawn", () => { Draw(); Fit(); Say(_error); FocusOn(step.Focus); });
    }

    /// Alt+F4 or Close in the taskbar: the same as Skip, but there is nobody left to read a failure, so Core only logs it.
    void ClosedByHand() { if (!_closing) Leave(taken: false); }

    void Leave(bool taken)
    {
        _shown = false; _closing = true;
        int seq = ++_seq;
        KeyboardBack();
        _ = _ctx.CallAsync("welcome.closed", new JsonObject { ["taken"] = taken });
        void Gone() { if (seq == _seq) DropWindow(); }
        _goneTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, GoneByMs, Gone);
        try { Play(false, () => _ctx.Dispatcher.PostUi("the welcome's window goes", Gone)); }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { Gone(); }
    }

    void DropWindow()
    {
        CompositionTarget.Rendering -= Frame;
        _paintTimer?.Stop(); _paintTimer = null;
        _goneTimer?.Stop(); _goneTimer = null;
        _displayTimer?.Stop(); _displayTimer = null;
        try { _displays?.Stop(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _displays = null;
        KeyboardDone();
        _lev?.Release(); _lev = null;
        Window? w = _win;
        _win = null;                                                       // first: its Closed is then ours
        try { w?.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _hwnd = IntPtr.Zero; _shadowKey = _placeKey = ""; _closing = false; _shown = false;
        ViewGone();                                                        // WelcomeSurface.View.cs
    }

    /// surface.hide welcome: closed by hand.
    public void Hide(string why) { if (_win != null) ClosedByHand(); }

    /// A game began, or Mantle closes: nobody answered it.
    public void Destroy(string why)
    {
        _themeSub?.Dispose(); _cornersSub?.Dispose();
        if (_win != null && !_closing) _ = _ctx.CallAsync("welcome.closed", new JsonObject { ["taken"] = true });
        ++_seq;
        DropWindow();
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(_dark);
        _lev?.Theme(_dark);
    }
}
