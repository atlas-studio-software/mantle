using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Tasks;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Snap;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Snap;

/// <summary>
/// The snap panel, in the floating look: ONE window with three faces, the Win+Z picker, Snap Assist and the "could not
/// snap" notice (ui/snap). FUNCTION is Core's <see cref="SnapFeature"/>: what is offered, where the panel goes, what a pick
/// does and who gets the keyboard afterwards. This surface draws what it is sent and says what was chosen.
/// <list type="bullet">
/// <item>The window is made at the start and then stays, shown but parked off every display (a hidden WinUI window draws
/// nothing), so a face is on screen, already drawn, in one move. No entrance motion: the live pictures are the
/// compositor's and would be there before a fading panel.</item>
/// <item>The picker and Snap Assist take the keyboard; the notice never does. While nothing is open the window cannot be
/// activated and holds no picture, no title, no timer.</item>
/// <item>Every road out (an exception in here, the window closed or destroyed by anyone, a rest, the exit) detaches the
/// window from <see cref="SnapOverlay"/> and sends snap.down: Win+Z then goes back to Windows, and the arrows still snap.</item>
/// </list>
/// PRIVACY: no log line carries a window title. In --test it follows TestQuiet: quiet, it is alpha 0, click-through and
/// never takes the keyboard.
/// </summary>
[Mantle.App.Shell.Surface("snap", AtStart = true)]
internal sealed partial class SnapSurface : Mantle.App.Shell.ISurface
{
    const string WindowTitle = "Mantle snap";
    const int MaxRemakes = 3;
    static readonly TimeSpan RemakeAfter = TimeSpan.FromSeconds(5);
    /// A frame that has not come by then is not waited for (snap.js REVEAL_LATE_MS); a wrong size is asked again this often.
    const int LateMs = 150, NudgeMs = 90, MaxNudges = 3, LetGoMs = 250;
    const int SwHide = 0;

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub;
    Window? _win;
    IntPtr _hwnd;
    LevitatePanel? _lev;
    Thumbs _thumbs = null!;
    DispatcherQueueTimer? _remake, _late, _nudge, _letGo, _over;
    bool _dark = true, _destroyed, _activated;
    int _remakes;
    string _shadowKey = "";

    // the face that is up
    string _mode = "";                                                     // "" (parked), "picker", "assist", "notice"
    int _seq;                                                              // Core's number; 0 for the notice and for nothing
    int _face;                                                             // counts every face, for what comes back late
    bool _revealed, _hasKeys, _picking, _ending, _hooked;
    Win32.WinEventProc? _onFront;                                          // kept alive: Windows calls it
    IntPtr _frontHook;                                                     // up only while a face has the keyboard's turn
    readonly SnapFront _front = new((uint)Environment.ProcessId);          // which window in front is a click-away
    bool _saidPassing;
    int _frames, _nudges;
    SnapSpot? _spot;
    (int X, int Y) _cursorAt;
    bool _pointerMoved;
    System.Diagnostics.Stopwatch _openWatch = new();

    /// True while a face is up (the window itself stays, parked, in between).
    public bool Shown => _mode.Length > 0;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _thumbs = new Thumbs("snap assist", l => ctx.Log.Line(l.Replace("bar previews:", "snap pictures:", StringComparison.Ordinal)));
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            if (_win != null) Try("the theme change", ApplyTheme);
        });
        Up();
    }

    /// Opening is the keyboard's (Core sends a face); there is nothing to open by hand.
    public void Show(string why) => _ctx.Log.Line($"asked to open ({why}): the snap panel opens only for Win+Z, a snap or a notice");

    public void Hide(string why)
    {
        if (_mode.Length > 0) Dismiss(why);
    }

    public void Destroy(string why)
    {
        _destroyed = true;
        _remake?.Stop();
        _themeSub?.Dispose();
        Down(why);
        DropWindow();
    }

    /* ---- up and down --------------------------------------------------------------------------- */

    void Up()
    {
        if (_destroyed || _win != null) return;
        try { Make(); }
        catch (Exception e)
        {
            Broke($"the snap window could not be made ({PlatformWords.Why(e)})");
            return;
        }
        SnapOverlay.Instance.Attach(_hwnd, Take);
        Go("snap.ready", Ready);
    }

    async Task Ready()
    {
        var r = await _ctx.CallAsync("snap.ready");
        _ctx.Log.Line(r.Ok ? "the window is up; the snap feature was told" : "snap.ready did not go through: " + r.Error);
    }

    /// The window is no more: Core first (no dispatcher needed: Detach is a field, the command goes to the host loop).
    void Down(string why)
    {
        var h = _hwnd;
        if (h == IntPtr.Zero) return;
        _hwnd = IntPtr.Zero;
        SnapOverlay.Instance.Detach(h);
        _ = Tell(why);
    }

    async Task Tell(string why)
    {
        try
        {
            var r = await _ctx.CallAsync("snap.down", new JsonObject { ["reason"] = why }).ConfigureAwait(false);
            if (!r.Ok) _ctx.Log.Line("snap.down did not go through (Core finds no window anyway): " + r.Error);
        }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException)
        {
            _ctx.Log.Line("snap.down was not sent (Core finds no window anyway): " + PlatformWords.Kind(e));
        }
    }

    /// Something in here failed: Win+Z goes back to Windows now, and the window is made again a few times.
    void Broke(string why)
    {
        _ctx.Log.Line(why);
        Down(why);
        DropWindow();
        if (_destroyed) return;
        if (_remakes >= MaxRemakes) { _ctx.Log.Line($"not made again after {MaxRemakes} tries; Win+Z stays Windows' own until Mantle starts again"); return; }
        _remakes++;
        if (_remake == null)
        {
            _remake = _ctx.Dispatcher.CreateTimer();
            _remake.Interval = RemakeAfter;
            _remake.IsRepeating = false;
            _remake.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                Up();
            };
        }
        _remake.Start();
        _ctx.Log.Line($"the snap window is made again in {RemakeAfter.TotalSeconds:0} s (try {_remakes} of {MaxRemakes})");
    }

    void Try(string what, Action work)
    {
        try { work(); }
        catch (Exception e) { Broke($"{what} failed in the snap window ({PlatformWords.Why(e)})"); }
    }

    /// A step that waits for something: what it throws is this window's failure too, never the app's unhandled exception.
    async void Go(string what, Func<Task> work)
    {
        var win = _win;
        try { await work(); }
        catch (Exception e)
        {
            string why = $"{what} failed in the snap window ({PlatformWords.Why(e)})";
            if (win != null && ReferenceEquals(win, _win)) Broke(why); else _ctx.Log.Line(why);
        }
    }

    /// One shot after <paramref name="ms"/>; asked again, it starts over.
    void After(ref DispatcherQueueTimer? timer, int ms, string what, Action work)
    {
        if (timer == null)
        {
            timer = _ctx.Dispatcher.CreateTimer();
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                if (_win != null) Try(what, work);
            };
        }
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.Start();
    }

    /// From the host thread: only posts. A message that cannot be posted means the UI is leaving, and Core is told by Destroy.
    void Take(string name, object payload) =>
        _ctx.Dispatcher.PostUi("the snap " + name, () => { if (_win != null) Try("the " + name, () => Got(payload)); });

    void Got(object payload)
    {
        switch (payload)
        {
            case SnapOverlay.ShowMsg m: Open(m); break;
            case SnapOverlay.NoticeMsg m: Say(m); break;
            case SnapOverlay.HideMsg m when _seq > 0 && m.Seq == _seq: Close("Core closed it"); break;
            case SnapOverlay.ClearMsg m when _mode.Length > 0: Close(m.Why); break;
        }
    }

    /* ---- a face comes and goes ------------------------------------------------------------------- */

    void Open(SnapOverlay.ShowMsg m)
    {
        if (_mode.Length > 0) Clean("replaced");
        Begin(m.Show.Mode == "assist" ? "assist" : "picker", m.Show.Seq, m.Spot);
        if (_mode == "assist") FillAssist(m.Show.Payload); else FillPicker(m.Show.Payload);
        Stand();
    }

    /// The notice takes the place of a panel that is still open: Core is told that one is over.
    void Say(SnapOverlay.NoticeMsg m)
    {
        int open = _seq;
        if (_mode.Length > 0) Clean("a notice took its place");
        if (open > 0) Go("closing for a notice", async () => { await _ctx.CallAsync("snap.dismiss", new JsonObject { ["seq"] = open, ["why"] = "notice" }); });
        var rect = SnapFaces.NoticeRect(m.Work);
        double need = FillNotice(m.Notice, rect.Width - 2 * SnapSpot.Margin) + 2 * SnapSpot.Margin;
        if (SnapSpot.For(m.Desk, SnapFaces.NoticeGrow(rect, need), SnapSpot.Margin) is not { } spot) { _ctx.Log.Line("a notice was not shown: no display"); return; }
        Begin("notice", 0, spot);
        _noticeMs = SnapFaces.NoticeMs(m.Notice.Title, m.Notice.Text);
        Stand();
    }

    void Begin(string mode, int seq, SnapSpot spot)
    {
        _openWatch = System.Diagnostics.Stopwatch.StartNew();
        _letGo?.Stop();
        (_mode, _seq, _spot) = (mode, seq, spot);
        _face++;
        _revealed = _hasKeys = _picking = _ending = _pointerMoved = _saidPassing = false;
        _nudges = 0;
        _picker.Visibility = mode == "picker" ? Visibility.Visible : Visibility.Collapsed;
        _assist.Visibility = mode == "assist" ? Visibility.Visible : Visibility.Collapsed;
        _notice.Visibility = mode == "notice" ? Visibility.Visible : Visibility.Collapsed;
        _panel.Width = spot.W; _panel.Height = spot.H;
        _panel.Margin = new Thickness(spot.Side, spot.Top, 0, 0);
        _lev!.Place(spot.MonW, spot.MonH, spot.X, spot.Y, spot.W, spot.H, _dark);
        if (mode == "notice") CanActivate(false);
        // it waits beside its display, at its size there, so Windows has given it that display's scale before it is seen
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, spot.ParkX, spot.ParkY, spot.Window.Width, spot.Window.Height, Win32.SWP_NOACTIVATE);
    }

    /// Reveals once a frame with the face in it has gone out: the window has its size, the tree is laid out, one frame has
    /// started with it and the next one has come round.
    void Stand()
    {
        if (!Fits() && _nudges < MaxNudges) { After(ref _nudge, NudgeMs, "the size", Nudge); return; }   // a size change comes back here too
        _nudge?.Stop();
        _root.UpdateLayout();
        _frames = 0;
        After(ref _late, LateMs, "the reveal", () => Reveal("no frame came; shown anyway"));
        if (_hooked) return;
        _hooked = true;
        CompositionTarget.Rendering += OnFrame;
    }

    double Scale => _root.XamlRoot?.RasterizationScale ?? 1;

    bool Fits() => _spot is { } s && Math.Abs(_root.ActualWidth * s.Scale - s.Window.Width) <= 2 && Math.Abs(_root.ActualHeight * s.Scale - s.Window.Height) <= 2
        && Math.Abs(Scale - s.Scale) < 0.01;

    /// The window did not become the size it was given (WinUI resizes a window by itself when it crosses to a display with
    /// another scale): given again, a few times, then shown as it is, which is better than not at all.
    void Nudge()
    {
        if (_mode.Length == 0 || _revealed || _spot is not { } s) return;
        if (!Fits())
        {
            _nudges++;
            _ctx.Log.Line(FormattableString.Invariant($"the window is {_root.ActualWidth:0.#}x{_root.ActualHeight:0.#} at {Scale:0.##}, not {s.Window.Width}x{s.Window.Height} px at {s.Scale:0.##}; asked again ({_nudges} of {MaxNudges})"));
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, s.ParkX, s.ParkY, s.Window.Width, s.Window.Height, Win32.SWP_NOACTIVATE);
        }
        Stand();
    }

    void OnFrame(object? sender, object e)
    {
        if (++_frames < 2) return;
        Try("the reveal", () => Reveal(null));
    }

    void StopWaiting()
    {
        _late?.Stop();
        _nudge?.Stop();
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void Reveal(string? late)
    {
        StopWaiting();
        if (_mode.Length == 0 || _revealed || _spot is not { } s) return;
        if (late != null) _ctx.Log.Line(late);
        if (_mode == "assist") Pictures();                                 // before the move: they come on screen with their tiles
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var at);
        _cursorAt = (at.X, at.Y);
        _revealed = true;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, s.Window.Left, s.Window.Top, s.Window.Width, s.Window.Height, Win32.SWP_NOACTIVATE);
        Shadow(s);
        if (_mode == "notice")
        {
            Announce();
            After(ref _over, _noticeMs, "the notice's end", () => { if (_mode == "notice") Close("its time was up"); });
        }
        else if (!Mantle.App.Host.Quiet) Keyboard();
        string top = "on top";
        if (!Mantle.App.Host.Quiet && SnapOverlay.Covered(_hwnd))
        {
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE);
            top = SnapOverlay.Covered(_hwnd) ? "another window is over it" : "on top at the second try";
        }
        _ctx.Log.Line($"{_mode} {_seq} shown in {_openWatch.ElapsedMilliseconds} ms, {top}{(_mode == "notice" ? "" : _hasKeys ? ", with the keyboard" : ", without the keyboard")}");
        if (_mode != "notice" && !Mantle.App.Host.Quiet) Go("the keyboard check", KeysCheck);
    }

    void CanActivate(bool yes)
    {
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        long to = yes ? ex & ~Win32.WS_EX_NOACTIVATE : ex | Win32.WS_EX_NOACTIVATE;
        if (to != ex) Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(to));
    }

    void Keyboard()
    {
        CanActivate(true);
        WatchFront();                                                      // before the asking: whoever comes to the front meanwhile is heard
        _front.Open(_hwnd.ToInt64(), Win32.GetForegroundWindow().ToInt64());
        if (!_activated) { _activated = true; _win!.Activate(); }
        if (Win32.GetForegroundWindow() != _hwnd) Focus.Raise(_hwnd);
        _hasKeys = _front.Asked(Win32.GetForegroundWindow().ToInt64());
        FocusChosen();
    }

    /// SNAP-072, 086: another window came to the front, so the panel goes. WinUI's own Deactivated says the same, but a
    /// front taken 0.1 s after the panel got it was never reported by it (run 20261229-203206), and the panel stayed up.
    void WatchFront()
    {
        if (_frontHook != IntPtr.Zero) return;
        _onFront ??= (_, _, _, _, _, _, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _win == null) return;
            Try("losing the front", FrontChanged);
        };
        _frontHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onFront, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
    }

    /// Both roads (Windows' event and WinUI's) end here, and neither is believed: the window really in front now decides
    /// (Core's SnapFront). When Windows refuses the panel's first ask for the keyboard, WinUI says Deactivated while the
    /// window from before still has the front; taken for a click elsewhere, that closed the panel as it opened.
    void FrontChanged()
    {
        if (!_revealed || _mode is not ("picker" or "assist")) return;
        IntPtr front = Win32.GetForegroundWindow();
        if (_front.Holds(front.ToInt64())) { _hasKeys = true; return; }
        uint pid = 0;
        if (front != IntPtr.Zero) Win32.GetWindowThreadProcessId(front, out pid);
        if (_front.ClickedAway(front.ToInt64(), pid)) { if (!_picking) Dismiss("away"); return; }
        if (_saidPassing || front == IntPtr.Zero) return;
        _saidPassing = true;
        _ctx.Log.Line($"{_mode} {_seq}: " + (pid == (uint)Environment.ProcessId ? "another of Mantle's windows has the front" : "the window from before still has the front") + "; it stays");
    }

    void UnwatchFront()
    {
        if (_frontHook != IntPtr.Zero) Win32.UnhookWinEvent(_frontHook);
        _frontHook = IntPtr.Zero;
    }

    /// SNAP-077: Core asks Windows for the keyboard once more if it is elsewhere, and says so when Windows kept it.
    async Task KeysCheck()
    {
        int face = _face;
        var r = await _ctx.CallAsync("snap.shown", new JsonObject { ["seq"] = _seq, ["hwnd"] = _hwnd.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (face != _face || _win == null || _mode is not ("picker" or "assist")) return;
        if (!r.Ok) { _ctx.Log.Line("snap.shown did not go through: " + r.Error); return; }
        if (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } text)
            Foot(SnapPages.NoKeysFoot(text), warn: true);
        else if (_front.Holds(Win32.GetForegroundWindow().ToInt64())) { _hasKeys = true; FocusChosen(); }
    }

    /// The user closed it: Core decides what that means (Esc gives the keyboard back to the window it was for).
    void Dismiss(string why)
    {
        if (_mode.Length == 0 || _ending) return;
        if (_seq == 0) { Close(why); return; }
        _ending = true;
        int face = _face, seq = _seq;
        Go("closing", async () =>
        {
            var r = await _ctx.CallAsync("snap.dismiss", new JsonObject { ["seq"] = seq, ["why"] = why });
            if (!r.Ok) _ctx.Log.Line("snap.dismiss did not go through: " + r.Error);
            if (face == _face && _win != null && _mode.Length > 0) Close(why);   // Core's own close comes first; this is for when it does not
        });
    }

    /// What a face leaves behind goes: pictures first (SNAP-087), then titles, timers and the frame wait.
    void Clean(string why)
    {
        _thumbs.Clear(why);
        StopWaiting();
        UnwatchFront();
        _front.Closed();
        _over?.Stop();
        _ended?.Stop();
        _drawn.Clear();
        EmptyFaces();
        _ctx.Log.Line($"{_mode} {_seq} closed: {why}");
        _mode = "";
        _seq = 0;
        _face++;
        _revealed = _hasKeys = _picking = _ending = false;
    }

    void Close(string why)
    {
        if (_mode.Length == 0) return;
        Clean(why);
        if (_spot is { } s) Win32.SetWindowPos(_hwnd, IntPtr.Zero, s.ParkX, s.ParkY, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        CanActivate(false);
        // Core gives the keyboard to the window it belongs to. If nobody took it, it must not stay in a window nobody sees:
        // hidden for a moment, Windows gives it to the next one.
        After(ref _letGo, LetGoMs, "letting the keyboard go", () =>
        {
            if (_mode.Length > 0 || Win32.GetForegroundWindow() != _hwnd) return;
            Win32.ShowWindow(_hwnd, SwHide);
            Win32.ShowWindow(_hwnd, Win32.SW_SHOWNOACTIVATE);
        });
    }

    /* ---- the window ---------------------------------------------------------------------------- */

    void Make()
    {
        Build();                                                           // SnapSurface.Faces.cs
        var win = new Window { Title = WindowTitle, Content = _root };
        _win = win;
        _activated = false;
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        win.AppWindow.SetPresenter(p);
        win.AppWindow.IsShownInSwitchers = false;
        win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        NeverFront.Keep(win, _hwnd, "the snap overlay", _ctx.Log.Line);
        void Gone(string why)
        {
            if (!ReferenceEquals(win, _win)) return;                       // our own DropWindow, or already said
            _win = null;
            Broke(why);
        }
        win.Closed += (_, _) => Gone("the snap window was closed");
        win.AppWindow.Destroying += (_, _) => Gone("the snap window was destroyed");
        win.Activated += (_, _) =>
        {
            if (!ReferenceEquals(win, _win)) return;
            FrontChanged();                                                // SNAP-072, 086: clicked elsewhere, or not
        };
        ApplyTheme();
        var far = Mantle.App.Surfaces.Snap.SnapOverlay.Desk().Park(new SnapDisplay(default, default, 1), 520, 400);
        win.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(far.X, far.Y, 520, 400));   // off every display before it is shown
        win.AppWindow.Show(false);
        WindowKinds.StripFrame(_hwnd);
        _ctx.Log.Line("made the snap window, parked off-screen (" + (!_ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: alpha 0, click-through" : "test, visible") + ")");
    }

    void DropWindow()
    {
        if (_mode.Length > 0) Clean("its window goes");
        StopWaiting();
        _letGo?.Stop();
        _over?.Stop();
        _ended?.Stop();
        _drawn.Clear();
        _lev?.Release();
        _lev = null;
        var w = _win;
        _win = null;
        _hwnd = IntPtr.Zero;
        _shadowKey = "";
        if (w == null) return;
        try { w.Close(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _ctx.Log.Line("the snap window was already gone: " + PlatformWords.Kind(e));
        }
    }

    /// The floating shadow round the panel, drawn off the UI thread once per size and scale.
    void Shadow(SnapSpot at)
    {
        double s = at.Scale;
        int wp = at.Window.Width, hp = at.Window.Height;
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}:{at.W}x{at.H}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        _shadow.Source = null;                                             // the last face's shadow has another size
        var dq = _ctx.Dispatcher;
        _ = Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, new[] { new CssShadow.Box(at.Side, at.Top, at.W, at.H, PanelRadius) }, LevitateShadow.FloatHi);
            dq.PostUi("the snap panel's shadow", () =>
            {
                if (key != _shadowKey || _win == null) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }
}
