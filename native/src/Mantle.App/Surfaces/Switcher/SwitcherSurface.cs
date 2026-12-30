using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Switcher;

/// <summary>
/// Mantle's Alt+Tab window, in the floating look (apps-r3/mantle-bar/panels/switcher.js + switcher.css). FUNCTION is Core's
/// <see cref="SwitcherFeature"/>: which windows, which one is chosen, when it comes on screen and where; the key itself is
/// the sidecar's. This surface only draws what it is sent and says when it is really drawn.
/// <list type="bullet">
/// <item>The window is made at the start and then stays, shown but parked off every screen: a WinUI window draws nothing
/// while it is hidden, and Alt+Tab has 100 ms. It is never activated (the hook owns the keys; focus stays where it was).</item>
/// <item>switcher.painted is sent only when a frame with the tiles in it has gone to the compositor (<see cref="PaintSoon"/>).
/// Core takes Alt+Tab from Windows only after a drawing check has come back this way.</item>
/// <item>EVERY road out (an exception in here, the window closed or destroyed by anyone, a rest, the exit) detaches the
/// window from <see cref="SwitcherOverlay"/> and sends switcher.down, without waiting for the dispatcher: a dead window must
/// never keep Alt+Tab away from Windows.</item>
/// </list>
/// PRIVACY: no log line carries a window title. In --test it follows TestQuiet: quiet, it is alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("switcher", AtStart = true)]
internal sealed partial class SwitcherSurface : Mantle.App.Shell.ISurface
{
    static readonly TimeSpan RemakeAfter = TimeSpan.FromSeconds(5);

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub;
    Window? _win;
    IntPtr _hwnd;
    LevitatePanel? _lev;
    DispatcherQueueTimer? _remake;
    bool _dark = true, _destroyed;
    readonly SwitcherRemakes _remakes = new();
    string _shadowKey = "";

    /// True while an Alt+Tab is drawn (the window itself stays, parked, in between).
    public bool Shown => _seq > 0;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            if (_win != null) Try("the theme change", ApplyTheme);
        });
        Up();
    }

    /// Opening is the keyboard's (Core sends switcher.session); there is nothing to open by hand.
    public void Show(string why) => _ctx.Log.Line($"asked to open ({why}): the switcher opens only for Alt+Tab");

    /// Closing is Core's too: it ends the session and parks the window. Asked from outside, the window lets go of the screen.
    public void Hide(string why)
    {
        if (_seq > 0) _ctx.Log.Line($"asked to close ({why}): the open Alt+Tab ends itself");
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
            Broke($"the switcher's window could not be made ({PlatformWords.Why(e)})");
            return;
        }
        SwitcherOverlay.Instance.Attach(_hwnd, Take);
        Go("switcher.ready", Ready);
    }

    async Task Ready()
    {
        var r = await _ctx.CallAsync("switcher.ready");
        _ctx.Log.Line(r.Ok ? "the window is up; the switcher feature was told" : "switcher.ready did not go through: " + r.Error);
    }

    /// The window is no more: Core first (no dispatcher needed: Detach is a field, the command goes to the host loop).
    void Down(string why)
    {
        var h = _hwnd;
        if (h == IntPtr.Zero) return;
        _hwnd = IntPtr.Zero;
        SwitcherOverlay.Instance.Detach(h);
        _ = Tell(why);
    }

    async Task Tell(string why)
    {
        try
        {
            var r = await _ctx.CallAsync("switcher.down", new JsonObject { ["reason"] = why }).ConfigureAwait(false);
            if (!r.Ok) _ctx.Log.Line("switcher.down did not go through (Core finds no window anyway): " + r.Error);
        }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException)
        {
            _ctx.Log.Line("switcher.down was not sent (Core finds no window anyway): " + PlatformWords.Kind(e));
        }
    }

    /// Something in here failed: Alt+Tab goes back to Windows now, and the window is made again a few times.
    void Broke(string why)
    {
        _ctx.Log.Line(why);
        Down(why);
        DropWindow();
        if (_destroyed) return;
        if (!_remakes.Lost(Environment.TickCount64)) { _ctx.Log.Line($"not made again after {SwitcherRemakes.Max} tries; Alt+Tab stays Windows' own until Mantle starts again"); return; }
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
        _ctx.Log.Line($"the switcher's window is made again in {RemakeAfter.TotalSeconds:0} s (try {_remakes.Tries} of {SwitcherRemakes.Max})");
    }

    void Try(string what, Action work)
    {
        try { work(); }
        catch (Exception e) { Broke($"{what} failed in the switcher's window ({PlatformWords.Why(e)})"); }
    }

    /// A step that waits for something: what it throws is this window's failure too, never the app's unhandled exception.
    async void Go(string what, Func<Task> work)
    {
        var win = _win;
        try { await work(); }
        catch (Exception e)
        {
            string why = $"{what} failed in the switcher's window ({PlatformWords.Why(e)})";
            if (win != null && ReferenceEquals(win, _win)) Broke(why); else _ctx.Log.Line(why);
        }
    }

    /// From the host thread: only posts. A message that cannot be posted means the UI is leaving, and Core is told by Destroy.
    void Take(string name, object payload) =>
        _ctx.Dispatcher.PostUi("the switcher's " + name, () => { if (_win != null) Try(name, () => Got(name, payload)); });

    /* ---- the window ---------------------------------------------------------------------------- */

    void Make()
    {
        Build();                                                           // SwitcherSurface.Tiles.cs
        var win = new Window { Title = SwitcherSessions.WindowTitle, Content = _root };
        _win = win;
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
        NeverFront.Keep(win, _hwnd, "the switcher", _ctx.Log.Line);
        void Gone(string why)
        {
            if (!ReferenceEquals(win, _win)) return;                       // our own DropWindow, or already said
            _win = null;
            Broke(why);
        }
        win.Closed += (_, _) => Gone("the switcher's window was closed");
        win.AppWindow.Destroying += (_, _) => Gone("the switcher's window was destroyed");
        ApplyTheme();
        // off every screen before it is shown; Core gives it its real parking place with the first size
        var far = Far();
        win.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(far.X, far.Y, 500, 300));
        win.AppWindow.Show(false);
        WindowKinds.StripFrame(_hwnd);
        _ctx.Log.Line("made the switcher's window, parked off-screen (" + (!_ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: alpha 0, click-through" : "test, visible") + ")");
    }

    static (int X, int Y) Far()
    {
        int x = 0, y = 0;
        foreach (var d in SwitcherOverlay.Instance.Displays) { x = Math.Min(x, d.X); y = Math.Min(y, d.Y); }
        return (x - 700, y - 500);
    }

    void DropWindow()
    {
        _seq = _noteId = 0;
        StopPaint();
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
            _ctx.Log.Line("the switcher's window was already gone: " + PlatformWords.Kind(e));
        }
    }

    /// The floating shadow round the panel, drawn off the UI thread once per size and scale.
    void Shadow(double panelW, double panelH)
    {
        double s = _root.XamlRoot?.RasterizationScale ?? 1;
        int wp = (int)Math.Ceiling((panelW + 2 * PanelX) * s), hp = (int)Math.Ceiling((panelH + PanelY + 88) * s);
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        var dq = _ctx.Dispatcher;
        _ = Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, new[] { new CssShadow.Box(PanelX, PanelY, panelW, panelH, PanelRadius) }, LevitateShadow.FloatHi);
            dq.PostUi("the switcher's shadow", () =>
            {
                if (key != _shadowKey || _win == null) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }
}
