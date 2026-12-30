using Mantle.Core.Platform;
using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Popups;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Osd;
using Mantle.Core.Features.Project;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Project;

/// <summary>
/// The Win+P pop-up: PC screen only, Duplicate, Extend, Second screen only, and the "keep these display settings?" question
/// (Electron's ui/project/*). FUNCTION is Core's <see cref="ProjectFeature"/>; the rows, words and placement are
/// <see cref="ProjectCore"/>'s. This surface only draws project.state and sends back what was pressed.
/// <list type="bullet">
/// <item>No window until Win+P, and none after it closes: every open makes one (Electron's cold window, no warm copy).</item>
/// <item>A window that cannot be made or shown, or that dies, is told to the feature (project.failed), and Win+P is Windows' own.</item>
/// <item>The 15 s count and the way back are the helper's. Nothing here decides them: the line that runs out only shows them,
/// and a pop-up that closes or dies stops nothing.</item>
/// <item>It opens under the bar at the right edge of the bar's display; from a switch on, on the primary display, because the
/// display it was on may be the one that went off.</item>
/// </list>
/// The content is in .View.cs, the keyboard in .Keys.cs. In --test it follows TestQuiet: never activated by Mantle; quiet, it
/// is also alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("project", AtStart = true)]
internal sealed partial class ProjectSurface : Mantle.App.Shell.ISurface
{
    public const string Title = "Mantle Project";
    public const double Radius = 14;
    const int PaintedByMs = 120, DisplaysMs = 400, GoneByMs = 600;
    static readonly Thickness Room = new(44, 12, 44, 88);                  // the float shadow's room

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _stateSub;
    Window? _win;
    IntPtr _hwnd;
    Image _shadow = null!;
    LevitatePanel? _lev;
    Mantle.App.Shell.Hosting.EarlyClicks? _early;                          // this window's first moments
    bool _dark = true, _shown, _askedReady, _closing, _painted;
    int _id = -1, _seq, _frames;
    string _shadowKey = "", _placeKey = "";
    long _shownMs;
    double _cardH;
    JsonElement _state;
    DispatcherQueueTimerLike? _paintTimer, _goneTimer, _displayTimer;
    DisplayAreaWatcher? _displays;
    bool _displaysCounted;
    readonly System.Diagnostics.Stopwatch _openWatch = new();

    public bool Shown => _shown;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        KeysMode();                                                        // ProjectSurface.Keys.cs
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
        _stateSub = ctx.On<JsonElement>(ProjectFeature.StateEvent, OnState);
        WatchDisplays();
        ctx.Log.Line("listening for Win+P; no window until then");
    }

    static string? Str(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Yes(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static int? Int(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : null;

    void OnState(JsonElement st)
    {
        if (st.ValueKind != JsonValueKind.Object) return;
        if (!Yes(st, "ready")) TellReady();
        _state = st;
        if (!Yes(st, "open")) { if (_win != null && !_closing) Leave(); return; }
        int id = Int(st, "id") ?? 0;
        if (_win != null && !_closing && id == _id) { Guarded("could not be drawn", () => { Draw(); Fit(); }); return; }
        Open(id);
    }

    async void TellReady()
    {
        if (_askedReady) return;
        _askedReady = true;
        var r = await _ctx.CallAsync("project.ready", new JsonObject { ["ok"] = true });
        _askedReady = false;
        _ctx.Log.Line(r.Ok ? "told the Project feature the pop-up is ready" : "project.ready did not go through: " + r.Error);
    }

    /// The window broke: gone, and the feature hands Win+P to Windows. A change on trial is the helper's, so it is left alone.
    async void Broke(string why)
    {
        _shown = false;
        DropWindow();
        _ctx.Log.Line("the pop-up " + why);
        var r = await _ctx.CallAsync("project.failed", new JsonObject { ["why"] = why });
        if (!r.Ok) _ctx.Log.Line("project.failed did not go through: " + r.Error);
    }

    bool Guarded(string what, Action run)
    {
        try { run(); return true; }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            Broke($"{what} ({PlatformWords.Why(e)})");
            return false;
        }
    }

    FrontWatch? _front;   // only when the pop-up takes the keyboard, while it is up

    // ---- open: a new window each time ----

    void Open(int id)
    {
        DropWindow();                                                      // the one still leaving
        _openWatch.Restart();
        _id = id; _painted = false; _frames = 0;
        int open = ++_seq;
        if (!Guarded("could not make its window", Make)) return;
        Guarded("did not open", () =>
        {
            Draw();
            Measure();
            Place();
            KeyboardBefore();                                              // ProjectSurface.Keys.cs
            if (_takeKeys) (_front ??= new FrontWatch("the pop-up", _ctx.Log.Line, () => { if (_shown) Close("blur"); })).Open(_hwnd);   // the feature keeps a question or a switch open
            if (!_takeKeys || _refuseKeys) _win!.AppWindow.Show(false);    // TestQuiet: never activated by Mantle
            else _win!.Activate();
            WindowKinds.StripFrame(_hwnd);
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE);
            // a click made before the window takes the pointer itself still counts (Shell/Host/EarlyClicks)
            _early = Mantle.App.Shell.Hosting.EarlyClicks.Watch(_hwnd, _root, "project", Mantle.App.Host.Log.Line, also: Pressable);
            _shown = true;
            _front?.Asked();
            _shownMs = _openWatch.ElapsedMilliseconds;
            Play(true, null);
            CompositionTarget.Rendering += Frame;
            _paintTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, PaintedByMs, () => Painted(open));   // a hidden test window draws no frames
            FocusNow();
            _focusAtOpen = _root.XamlRoot is { } xr ? FocusManager.GetFocusedElement(xr) : null;   // ProjectSurface.Keys.cs
        });
    }

    /// Two frames after the show the first one is on screen.
    void Frame(object? sender, object e) { if (++_frames >= 2) Painted(_seq); }

    void Painted(int open)
    {
        CompositionTarget.Rendering -= Frame;
        _paintTimer?.Stop(); _paintTimer = null;
        if (_painted || !_shown || open != _seq) return;
        _painted = true;
        long at = _openWatch.ElapsedMilliseconds;
        if (_win != null) Guarded("could not be drawn", Fit);              // the real fonts are measured by now
        KeyboardCheck(open, has => _ = _ctx.CallAsync("project.painted",
            new JsonObject { ["shownMs"] = _shownMs, ["paintedMs"] = at, ["keyboard"] = has }));
    }

    void Make()
    {
        if (_ctx.Test && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ProjectFeature.TestFailEnv))) throw new InvalidOperationException("a made-up failure");
        Build();                                                           // ProjectSurface.View.cs
        _win = new Window { Title = Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        Window made = _win;
        _win.Activated += (_, e) =>
        {
            if (!_shown || made != _win) return;
            if (e.WindowActivationState != WindowActivationState.Deactivated) { KeyboardArrived(); _front?.Look(); }
            else if (_takeKeys) _front?.Deactivated();                     // the window really in front decides
        };
        _win.AppWindow.Closing += (_, e) => { e.Cancel = true; Close("esc"); };   // Alt+F4: as Esc, so a question is put back
        _win.Closed += (_, _) => { if (made == _win && !_closing) { _win = null; Broke("closed by itself"); } };
        ApplyTheme();
    }

    async void Close(string why)
    {
        var r = await _ctx.CallAsync("project.close", new JsonObject { ["why"] = why });
        if (!r.Ok) Trouble(r.Error);                                       // ProjectSurface.View.cs
    }

    // ---- where ----

    /// The card's height for what it shows now, inside the display.
    void Measure()
    {
        _panel.Height = double.NaN;
        _body.Measure(new global::Windows.Foundation.Size(ProjectCore.CardW, double.PositiveInfinity));
        _cardH = Math.Ceiling(_body.DesiredSize.Height);
        if (_cardH < 1) _cardH = ProjectCore.WindowH - 2 * ProjectCore.Pad;
    }

    void Fit() { Measure(); Place(); }

    void Place()
    {
        bool primary = Yes(_state, "primary");
        OsdRect? pill = primary ? null : Mantle.App.Surfaces.Bar.Frame.BarFollow.Bar;
        DisplayArea? area = pill is { } b
            ? DisplayArea.GetFromPoint(new global::Windows.Graphics.PointInt32((int)(b.X + b.Width / 2), (int)(b.Y + b.Height / 2)), DisplayAreaFallback.Primary)
            : DisplayArea.Primary;
        if (area == null || area.WorkArea.Width <= 0) { _panel.Height = _cardH; _ctx.Log.Line("the display reports no size; the pop-up stays where it is"); return; }
        var wa = area.WorkArea;
        var mid = new Win32.POINT { X = wa.X + wa.Width / 2, Y = wa.Y + wa.Height / 2 };
        double s = Win32.GetDpiForMonitor(Win32.MonitorFromPoint(mid, 2), 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
        var work = new ProjectRect(wa.X / s, wa.Y / s, wa.Width / s, wa.Height / s);
        _cardH = Math.Min(_cardH, Math.Max(80, work.H - 2 * ProjectCore.Gap));
        var r = ProjectCore.Place(work, pill is { } q ? (q.Y + q.Height) / s : null, _cardH);
        if (_panel.Height != r.H) _panel.Height = r.H;
        int x = (int)Math.Round((r.X - Room.Left) * s), y = (int)Math.Round((r.Y - Room.Top) * s);
        int w = (int)Math.Round((r.W + Room.Left + Room.Right) * s), h = (int)Math.Round((r.H + Room.Top + Room.Bottom) * s);
        string key = FormattableString.Invariant($"{x},{y},{w},{h}@{s}");
        if (key == _placeKey) return;
        _placeKey = key;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetWindowRect(_hwnd, out var now);
        if (now.Right - now.Left != w || now.Bottom - now.Top != h)        // it crossed to a display with another scale, which resized it
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Shadow(w, h, s, r.H);
        var o = area.OuterBounds;
        _lev?.Place(o.Width / s, o.Height / s, r.X - o.X / s, r.Y - o.Y / s, r.W, r.H, _dark);
    }

    void Shadow(int wp, int hp, double s, double cardH)
    {
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (wp <= 0 || hp <= 0 || key == _shadowKey) return;
        _shadowKey = key;
        var boxes = new[] { new CssShadow.Box(Room.Left, Room.Top, ProjectCore.CardW, cardH, Radius) };
        var dq = DispatcherQueue.GetForCurrentThread();
        Window? made = _win;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, boxes, LevitateShadow.Float);
            dq?.PostUi("the Project pop-up's shadow", () =>
            {
                if (key != _shadowKey || _win == null || made != _win) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    /// A display was plugged in, unplugged or changed (a switch does it too): the feature reads again, and the pop-up is put
    /// where it belongs now. Windows' own list of displays, no window of ours.
    void WatchDisplays()
    {
        try
        {
            _displays = DisplayArea.CreateWatcher();
            _displays.EnumerationCompleted += (_, _) => _displaysCounted = true;
            _displays.Added += (_, _) => _ctx.Dispatcher.PostUi("displays changed", DisplaysChanged);
            _displays.Removed += (_, _) => _ctx.Dispatcher.PostUi("displays changed", DisplaysChanged);
            _displays.Updated += (_, _) => _ctx.Dispatcher.PostUi("displays changed", DisplaysChanged);
            _displays.Start();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            _displays = null;
            _ctx.Log.Line($"Windows' list of displays could not be watched ({e.GetType().Name}); every open still reads them");
        }
    }

    void DisplaysChanged()
    {
        if (!_displaysCounted) return;
        _displayTimer?.Stop();
        _displayTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, DisplaysMs, () =>
        {
            _displayTimer = null;
            _ = _ctx.CallAsync("project.displays");
            if (_win == null || _closing) return;
            _placeKey = "";
            Guarded("could not be placed", Fit);
        });
    }

    // ---- close ----

    void Play(bool inward, Action? done)
    {
        var tracks = inward ? Mantle.Core.Look.Levitate.Motion.PopIn : Mantle.Core.Look.Levitate.Motion.PopOut;
        if (LevitateMotion.Reduced()) tracks = Mantle.Core.Look.Levitate.Motion.Reduce(tracks);
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0);
    }

    /// The feature closed it: it pops out, then the window is gone.
    void Leave()
    {
        _shown = false; _closing = true;
        int seq = ++_seq;
        _front?.Close();                                                   // before the keyboard goes back
        KeyboardBack();                                                    // ProjectSurface.Keys.cs
        void Gone() { if (seq == _seq) DropWindow(); }
        _goneTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, GoneByMs, Gone);
        if (!Guarded("could not close", () => Play(false, () => _ctx.Dispatcher.PostUi("the Project pop-up's window goes", Gone)))) return;
        _ctx.Log.Line("closed; its window goes");
    }

    void DropWindow()
    {
        CompositionTarget.Rendering -= Frame;
        _paintTimer?.Stop(); _paintTimer = null;
        _goneTimer?.Stop(); _goneTimer = null;
        _front?.Close();
        KeyboardDone();
        _early?.Stop(); _early = null;
        Window? w = _win;
        _win = null;                                                       // first: its Closed is then ours
        _focusAtOpen = null;
        WindowFrame.Close(w);
        _lev?.Release(); _lev = null;
        _hwnd = IntPtr.Zero; _shadowKey = _placeKey = ""; _closing = false; _shown = false;
        ViewGone();                                                        // ProjectSurface.View.cs
    }

    /// surface.show project: the same road as Win+P, so the feature knows it is open.
    public void Show(string why) => _ = _ctx.CallAsync("project.open", new JsonObject { ["via"] = why });
    public void Hide(string why) => Close("esc");

    public void Destroy(string why)
    {
        _themeSub?.Dispose(); _stateSub?.Dispose();
        _displayTimer?.Stop(); _displayTimer = null;
        try { _displays?.Stop(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _displays = null;
        DropWindow();
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(_dark);
        _lev?.Theme(_dark);
    }
}
