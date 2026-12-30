using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Player;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TypedHand = Windows.Foundation.TypedEventHandler<Microsoft.UI.Input.InputNonClientPointerSource, Microsoft.UI.Input.NonClientPointerEventArgs>;
using Windows.Graphics;

namespace Mantle.App.Surfaces.Player;

/// <summary>
/// Mantle Player's window: the frame and its life here, what is drawn in the parts beside this file. It is made when something
/// opens the player and nothing of it is left once it closes. Every word and every choice is the model's; this draws them.
/// </summary>
internal sealed partial class PlayerWindow : IPlayerWindow
{
    static bool Quiet => Mantle.App.Host.Quiet;

    readonly ISurfaceContext _ctx;
    readonly Action<PlayerWindow, string> _gone;
    readonly PlayerEngine _engine;
    readonly PlayerModel _m;
    readonly WindowTimers _timers;
    PlayerSession? _session;
    TaskUi _ui, _tui;                                                        // _tui: the transport's inks, which go white over a picture
    LevitatePanel? _lev;
    Window? _win;
    OverlappedPresenter? _frame;
    IntPtr _hwnd;
    bool _dark, _fixing, _minimized, _ownMax, _started, _front = true;
    WindowEdges? _edges;
    double _scale = 1;
    RectInt32? _beforeMax, _beforeMini;
    PlayerPart _owed;
    TaskCompletionSource? _closed;

    public bool Closing => _closed != null;

    public PlayerWindow(ISurfaceContext ctx, bool dark, IPlayerBackend back, Action<PlayerWindow, string> gone)
    {
        _ctx = ctx; _dark = dark; _gone = gone;
        _timers = new(() => _ctx.Dispatcher, () => Closing);
        _ui = new TaskUi(dark, Log); _tui = new TaskUi(dark, Log); _sui = new TaskUi(dark, Log);
        _engine = new PlayerEngine(ctx.Dispatcher, Log, ctx.Test);
        var clock = new Mantle.Core.Features.HostClock(null, SynchronizationContext.Current ?? new DispatcherQueueSynchronizationContext(ctx.Dispatcher));
        _m = new PlayerModel(back, _engine, this, clock);
        _engine.Model = _m;
        _engine.Shown = Picture;
        _m.Changed += Render;
    }

    void Log(string s) => _ctx.Log.Line(s);

    // ---- life ----

    public async void Open(string via, PlayerRect? saved)
    {
        string step = "drawing it";
        try
        {
            Build();
            step = "making the window";
            Make();
            step = "placing it";
            Place(saved);
            Layout();
            Render((PlayerPart)~0);
            step = "showing it";
            WindowFrame.Unseen(_hwnd);                                      // nothing of it before it can be seen whole
            if (Quiet) _win!.AppWindow.Show(false); else _win!.Activate();
            WindowFrame.Arrive(_hwnd, _panel);
            step = "starting";
            await _m.StartAsync();
            if (Closing) return;
            _started = true;
            if (_early is { } l) { _early = null; foreach (var x in l) _m.Load(x); }
            Render((PlayerPart)~0);
            _play?.Focus(FocusState.Programmatic);
        }
        catch (Exception e)
        {
            Log($"it did not open, at {step}: {e.GetType().Name} 0x{e.HResult:X8}");
            await CloseAsync("it did not open");
        }
    }

    List<PlayerLoad>? _early;
    public void Load(PlayerLoad l)
    {
        if (_started) { _m.Load(l); Front(); } else (_early ??= new()).Add(l);
    }
    public void LibraryChanged() { if (!Closing) _m.LibraryChanged(); }
    public void Do(string op) { if (!Closing) _m.WindowOp(op); }

    void Make()
    {
        _win = new Window { Title = PlayerModel.Name, Content = _root };
        var p = _frame = OverlappedPresenter.Create();
        p.IsResizable = true; p.IsMaximizable = true; p.IsMinimizable = true;
        p.SetBorderAndTitleBar(true, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = !_ctx.Test;
        _win.SystemBackdrop = new TransparentBackdrop();
        var ties = new WindowTies(_win, "player");
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE;
        Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        Corners(true);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if (_ctx.Test) ex |= Win32.WS_EX_TOOLWINDOW;
        if (Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        WindowFrame.Make(_hwnd, Quiet, Log);
        WindowFrame.Theme(_hwnd, _dark, Log);
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        _edges = WindowEdges.Give(_hwnd, PlayerWindowRules.MinWidth, PlayerWindowRules.MinHeight, () => _ownMax || _m.Full || _beforeMini != null, Log);
        WindowIdentity.Set(_win.AppWindow, _hwnd, "mantle-player.ico", "Mantle.Player", Log);
        PlayerShell.Handle(_hwnd);
        _session = new PlayerSession(_hwnd, _ctx.Dispatcher, _m, Log);
        ties.Activated((_, a) =>
        {
            bool off = a.WindowActivationState == WindowActivationState.Deactivated;
            if (Closing) return;
            Vis(_idle, off);
            _front = !off; Pointer();
            if (off) _m.CloseMenu();                                         // a menu goes when another window comes, like Windows' own
        });
        ties.Changed(OnChanged);
        ties.Closing((_, a) => { if (_win == null) return; a.Cancel = true; CloseSoon("closed"); });   // asked twice, it still fades to its end
        _win.Closed += (_, _) => { _win = null; if (!Closing) CloseSoon("Windows closed it"); };
        _root.SizeChanged += (_, _) => { Layout(); LevPlace(); };
        var nc = InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id);
        TypedHand over = (_, _) => { if (!Closing && _m.Mini) _m.Stirred(); };
        nc.PointerMoved += over;
        ties.Also(() => nc.PointerMoved -= over);
    }

    void Corners(bool round)
    {
        int how = round ? Win32.DWMWCP_ROUND : 1;                            // 1 = never: a full screen has no corners
        Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref how, 4);
    }

    void Place(PlayerRect? saved)
    {
        if (saved is { } s && DisplayArea.GetFromRect(new RectInt32((int)s.X, (int)s.Y, (int)s.W, (int)s.H), DisplayAreaFallback.None) == null) saved = null;
        DisplayArea a;
        if (saved is { } on) a = DisplayArea.GetFromRect(new RectInt32((int)on.X, (int)on.Y, (int)on.W, (int)on.H), DisplayAreaFallback.Nearest);
        else { Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var pt); a = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest) ?? DisplayArea.Primary; }
        MoveTo(Px(PlayerWindowRules.Place(saved is { } r ? Dip(r.X, r.Y, r.W, r.H) : null, Work(a))));
    }

    PlayerRect Dip(double x, double y, double w, double h) => new(x / _scale, y / _scale, w / _scale, h / _scale);
    PlayerRect Work(DisplayArea a) => Dip(a.WorkArea.X, a.WorkArea.Y, a.WorkArea.Width, a.WorkArea.Height);
    RectInt32 Px(PlayerRect r) => new((int)Math.Round(r.X * _scale), (int)Math.Round(r.Y * _scale), (int)Math.Round(r.W * _scale), (int)Math.Round(r.H * _scale));
    RectInt32 Now() { var a = _win!.AppWindow; return new(a.Position.X, a.Position.Y, a.Size.Width, a.Size.Height); }
    void MoveTo(RectInt32 r)
    {
        _fixing = true;
        try { _win!.AppWindow.MoveAndResize(r); _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0; }
        finally { _fixing = false; }
        LevPlace();
    }

    DispatcherQueueTimer? _saveT;
    void OnChanged(AppWindow a, AppWindowChangedEventArgs e)
    {
        if (_fixing || Closing || _win == null) return;
        if (e.DidPresenterChange || e.DidSizeChange || e.DidPositionChange)
        {
            bool min = Win32.IsIconic(_hwnd);    // full screen has another presenter, so Windows is asked
            if (min != _minimized) { _minimized = min; Seen(); }
            if (min) return;
            if (_frame!.State == OverlappedPresenterState.Maximized) { _frame.Restore(); ToggleMaximize(); return; }
        }
        if (!e.DidSizeChange && !e.DidPositionChange) return;
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        if (!_m.Full && !_m.Mini)
        {
            if (_ownMax && _beforeMax is { } b && (a.Size.Width != _maxed.Width || a.Size.Height != _maxed.Height)) { _ownMax = false; _beforeMax = null; _m.SetMaximized(false); }
            if (!_ownMax) Again(ref _saveT, PlayerWindowRules.SaveAfter.TotalMilliseconds, SavePlace);
        }
        LevPlace();
    }

    void SavePlace()
    {
        if (_win == null || _m.Full || _m.Mini || _ownMax || _minimized) return;
        var r = Now();
        _ = _ctx.CallAsync("player.place", new JsonObject { ["x"] = r.X, ["y"] = r.Y, ["w"] = r.Width, ["h"] = r.Height });
    }

    /// Hidden or seen again: hidden, nothing is drawn, and what changed meanwhile is drawn once it is back.
    void Seen()
    {
        _engine.Hidden = _minimized;
        SubtitleClock();
        if (_minimized) return;
        var owed = _owed; _owed = 0;
        _engine.TellPlace();
        Render(owed);
    }

    public void Front()
    {
        if (_win == null || Closing) return;
        if (Win32.IsIconic(_hwnd)) Win32.ShowWindow(_hwnd, Quiet ? Win32.SW_SHOWNOACTIVATE : Win32.SW_RESTORE);
        if (Quiet) return;
        Win32.ShowWindow(_hwnd, Win32.SW_SHOW);
        Win32.SetForegroundWindow(_hwnd);
    }

    public void CloseSoon(string why) => _ = CloseAsync(why);

    /// The sound stops at once and the window fades out; the thread is let go of when the window is off the screen, the place, the
    /// queue and the settings are written and no file is held.
    public Task CloseAsync(string why)
    {
        if (_closed != null) return _closed.Task;
        _closed = new TaskCompletionSource();
        End(why);
        return _closed.Task;
    }

    /// Mantle itself is leaving: the window goes without its fade, or in the middle of it, since a fade that ends after the exit
    /// began never says so (WindowFade, UiExitGate).
    public void CloseNow(string why)
    {
        _leaving = true;
        _faded?.TrySetResult();
        CloseSoon(why);
    }
    bool _leaving;
    TaskCompletionSource? _faded;

    async void End(string why)
    {
        try
        {
            _engine.Pause();
            _root.Pointer(true);
            _timers.Clear();
            _root.IsHitTestVisible = false;                                  // what is fading takes no click
            var faded = Task.CompletedTask;
            if (_win != null && !_minimized && !_m.Full && !_leaving && !Mantle.Core.Lifecycle.UiExitGate.App.Closed)
            {
                var off = _faded = new(TaskCreationOptions.RunContinuationsAsynchronously);
                WindowFrame.Leave(_hwnd, () => { if (_win != null) WindowFrame.Hide(_hwnd); off.TrySetResult(); });
                faded = off.Task;
            }
            else if (_win != null) WindowFrame.Hide(_hwnd);
            // the model lets go of the file, and a video's picture goes with it: that one waits until nobody sees it
            bool film = _el is { Visibility: Visibility.Visible };
            if (film) await Limit(faded, "its fade");
            await Limit(_m.CloseAsync(), "its places");
            if (!film) await Limit(faded, "its fade");
            _session?.Close();
            await Limit(_engine.CloseAsync(), "its file");
        }
        catch (Exception e) { Log($"closing: {e.GetType().Name} 0x{e.HResult:X8}"); }
        finally
        {
            PlayerShell.Handle(IntPtr.Zero);
            LetGo();
            Log($"closed: {why}");
            if (_early is { } l) { _early = null; foreach (var x in l) Unread?.Invoke(x); }
            _gone(this, why);
            _closed!.TrySetResult();
        }
    }
    /// What it had been given and never started: the next window's.
    public Action<PlayerLoad>? Unread;

    async Task Limit(Task work, string what)
    {
        if (await Task.WhenAny(work, Task.Delay(3000)) != work) { Log($"closing: {what} took too long"); return; }
        await work;
    }

    void LetGo()
    {
        if (_win != null) WindowFrame.Hide(_hwnd);                           // off the screen before anything is let go of
        CloseCards();
        _el?.SetMediaPlayer(null);
        _lev?.Release();
        _lev = null;
        var w = _win;
        _win = null;
        if (!WindowFrame.Close(w)) Log("the window was gone already");
    }

    public void Theme(bool dark)
    {
        if (_dark == dark) return;
        _dark = dark;
        _ui.Theme(dark);
        if (_win == null) return;
        WindowFrame.Theme(_hwnd, dark, Log);
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(dark);
        foreach (var f in _cards) f.Lev.Theme(dark);
        Inks();
    }

    void LevPlace()
    {
        if (_win == null || _lev == null || _minimized || _m.Full || _root.ActualWidth <= 0) return;
        PlaceLev(_lev, _root);
        foreach (var c in _cards) PlaceLev(c.Lev, c.Box);
    }
    void PlaceLev(LevitatePanel lev, FrameworkElement e)
    {
        if (_win == null || e.ActualWidth <= 0) return;
        var a = _win.AppWindow;
        var o = (DisplayArea.GetFromWindowId(a.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).OuterBounds;
        double s = _root.XamlRoot?.RasterizationScale ?? _scale;
        var at = ReferenceEquals(e, _root) ? default : e.TransformToVisual(_root).TransformPoint(default);
        lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s + at.X, (a.Position.Y - o.Y) / s + at.Y, e.ActualWidth, e.ActualHeight, _dark);
    }

    // ---- what the model asks of the window ----

    public string? SetFull(bool on)
    {
        if (_win == null) return "The window is closing";
        try
        {
            if (!Quiet) { if (on) _win.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen); else _win.AppWindow.SetPresenter(_frame); }
            Corners(!on);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { Log($"full screen: {e.GetType().Name} 0x{e.HResult:X8}"); return "Windows did not change the window to full screen"; }
        PlayerFeature.Current?.WindowFull(on);
        return null;
    }

    public string? SetMini(bool on, bool video)
    {
        if (_win == null) return "The window is closing";
        try
        {
            if (on)
            {
                _beforeMini ??= Now();
                var a = DisplayArea.GetFromWindowId(_win.AppWindow.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary;
                _frame!.IsResizable = false; _frame.IsMaximizable = false;
                if (!Quiet) _frame.IsAlwaysOnTop = true;
                MoveTo(Px(PlayerWindowRules.Mini(video, Work(a))));
            }
            else
            {
                _frame!.IsAlwaysOnTop = false;
                _frame.IsResizable = true; _frame.IsMaximizable = true;
                if (_beforeMini is { } b) MoveTo(b);
                _beforeMini = null;
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { Log($"mini: {e.GetType().Name} 0x{e.HResult:X8}"); return "Windows did not change the window's size"; }
        return null;
    }

    public string? Minimize()
    {
        if (_win == null) return "The window is closing";
        if (!Quiet) _frame!.Minimize();
        return null;
    }

    RectInt32 _maxed;
    public string? ToggleMaximize()
    {
        if (_win == null) return "The window is closing";
        if (_ownMax)
        {
            _ownMax = false;
            if (_beforeMax is { } b) MoveTo(b);
            _beforeMax = null;
        }
        else
        {
            _beforeMax = Now();
            var w = (DisplayArea.GetFromWindowId(_win.AppWindow.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
            int g = (int)Math.Round(12 * _scale);
            _maxed = new(w.X + g, w.Y + g, w.Width - 2 * g, w.Height - 2 * g);
            _ownMax = true;
            MoveTo(_maxed);
        }
        _m.SetMaximized(_ownMax);
        return null;
    }

    public void Close() => CloseSoon("the player's own close");

    bool _picking;
    public async void PickFiles()
    {
        if (_picking || Closing) return;                                     // one box at a time
        _picking = true;
        try
        {
            var (files, why) = await PlayerFileBox.PickAsync(_hwnd, _ctx.Test);
            if (Closing) return;
            if (why != null) Say(why);
            else if (files.Count > 0) await _m.OpenAsync(files, false);
        }
        finally { _picking = false; }
    }

    // ---- small helpers ----

    DispatcherQueueTimer Once(double ms, Action act) => _timers.Once(ms, act);
    void Again(ref DispatcherQueueTimer? t, double ms, Action act) { t ??= Once(ms, act); t.Stop(); t.Interval = TimeSpan.FromMilliseconds(ms); t.Start(); }

    /// No pointer over a film that fills the screen while the mouse rests, and only while this window is the one in use.
    void Pointer()
    {
        bool rests = _front && _m.Full && _m.ControlsHidden, other = rests && UnderAnother();
        Diag();
        if (!_root.Pointer(!rests || other) || rests && !other) return;
        // The page has its usual pointer again. Over the film WinUI draws it. Over a window that came up under the resting mouse nobody
        // may ask for that window's pointer, so ours, which draws nothing, stays there, whatever ended the rest. The mouse put where it
        // already is has Windows ask. Once each time the hidden pointer comes back, never per look.
        if (!other && !UnderAnother()) return;
        if (Bar.Frame.FrameNative.GetCursorPos(out var at)) SetCursorPos(at.X, at.Y);
        string why = other ? "it came up where the mouse rests" : !_front ? "the film lost the front" : !_m.Full ? "the film left full screen" : "the controls came back";
        Log($"another window is over the film under the mouse ({why}): the pointer is back");
    }

    string _diag = ""; int _diagN;
    void Diag()
    {
        bool got = Bar.Frame.FrameNative.GetCursorPos(out var at);
        IntPtr w = got ? Bar.Frame.FrameNative.WindowFromPoint(at) : IntPtr.Zero, top = w == IntPtr.Zero ? w : Win32.GetAncestor(w, 2);
        string now = $"front {_front} full {_m.Full} hidden {_m.ControlsHidden} at {got} {at.X},{at.Y} top {(top == _hwnd ? "film" : top.ToString("X"))}";
        _diagN++;
        if (now == _diag) return;
        _diag = now; Log($"PTR-DIAG look {_diagN}: {now}");
    }

    /// Is the window under the mouse another one than this? Asked as the film's place moves on (about four times a second), and once when the hidden pointer comes back.
    bool UnderAnother()
    {
        if (!Bar.Frame.FrameNative.GetCursorPos(out var at)) return false;
        IntPtr w = Bar.Frame.FrameNative.WindowFromPoint(at);
        return w != IntPtr.Zero && Win32.GetAncestor(w, 2 /* GA_ROOT */) != _hwnd;
    }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
}

/// <summary>
/// The window's page, which says whether the pointer is drawn over it. The pointer over a WinUI page is the page's own to set:
/// Windows' ShowCursor changes nothing there. It holds over this page only, never over another window.
/// </summary>
internal sealed partial class PlayerPage : Grid
{
    bool _off;

    /// True: it changed.
    public bool Pointer(bool shown)
    {
        if (_off == !shown) return false;
        _off = !shown;
        // A pointer let go of after it was set draws nothing; no pointer of its own (null) is the usual one again.
        var none = shown ? null : InputSystemCursor.Create(InputSystemCursorShape.Arrow);
        ProtectedCursor = none;
        none?.Dispose();
        return true;
    }
}
