using Mantle.Core.Platform;
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Popups;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Clipboard;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Clipboard;

/// <summary>
/// The clipboard panel (Win+V): the history, paste, pin, delete and Clear all, as ONE island in the floating look
/// (apps-r3/mantle-bar/panels/clipboard.js + clipboard.css: a list panel, 360 x 460). FUNCTION is Core's
/// <see cref="ClipboardFeature"/> (lib/features/clipboard.js); the words, filter, previews, keys and placement are Core's
/// <see cref="ClipModel"/> (a port of ui/clipboard/model.js). This surface only draws.
/// <list type="bullet">
/// <item>Listens from start (AtStart): clipboard.state is replayed, and while it says panel:false the surface calls
/// clipboard.ready, so the feature turns healthy and Win+V becomes Mantle's (no panel = Windows' own history).</item>
/// <item>Opens on clipboard.show {list, arm, error?}; redraws in place on clipboard.changed {list}; only logs
/// clipboard.warm {list} (no window, see below); closes on clipboard.hide {why}. Esc calls clipboard.close, and the feature sends the hide.
/// A second Win+V is the feature's toggle (it sends the hide).</item>
/// <item>The window is made at the FIRST OPEN, then parked hidden (as the notes pad's). The start-up warm-up makes no window:
/// a window made then cost the process ~0.4-0.7 % of a core for 10 s and more at rest (GlassTests' GLASS-IDLE, runs
/// 579c04 and f7c7fd); Core's warm-up still reads arm and the list ahead, so the first open has them. A window that cannot be made says so through
/// clipboard.ready {ok:false, why}, so Win+V goes back to Windows.</item>
/// <item>Placed by <see cref="ClipModel.Place"/> under the caret (arm.caret), else at the pointer, inside that monitor's
/// work area; the window round the island is the float shadow's room.</item>
/// </list>
/// The rows and keys are in ClipboardSurface.List.cs, what they do in .Acts.cs, the banner, notices and keyboard in .Notice.cs.
/// PRIVACY: no log line carries copied text; the rows' text goes only into the window (and its UIA names).
/// In --test it follows TestQuiet: never activated by Mantle; quiet, it is also alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("clipboard", AtStart = true)]
internal sealed partial class ClipboardSurface : Mantle.App.Shell.ISurface
{
    public const string Title = "Mantle clipboard";
    public const double Radius = 14;                                    // a pop-over (LOOK.md: pop-overs 14)
    static readonly Thickness Room = new(44, 12, 44, 88);               // the float shadow's room (the notes pad's, Settings')

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _stateSub, _showSub, _changedSub, _warmSub, _hideSub, _noticeSub;
    Window? _win;
    IntPtr _hwnd;
    Image _shadow = null!;
    LevitatePanel? _lev;
    bool _dark = true, _shown, _activated, _readyAsked, _broken;
    int _seq;
    string _shadowKey = "";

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
        _stateSub = ctx.On<JsonElement>(ClipboardFeature.StateEvent, OnState);
        _showSub = ctx.On<JsonElement>(ClipboardFeature.ShowEvent, OnShow);
        _changedSub = ctx.On<JsonElement>(ClipboardFeature.ChangedEvent, p => { if (_win != null) SetList(p, keepSel: true); });
        _warmSub = ctx.On<JsonElement>(ClipboardFeature.WarmEvent, OnWarm);
        _hideSub = ctx.On<JsonElement>(ClipboardFeature.HideEvent, p => HideNow(Str(p, "why") ?? "the feature closed it"));
        _noticeSub = ctx.On<JsonElement>(ClipboardFeature.NoticeEvent, OnNotice);
        string? keys = ctx.Test && !Mantle.App.Host.Quiet ? Environment.GetEnvironmentVariable(KeysEnv) : null;
        _takeKeys = !ctx.Test || keys is "1" or "refused";
        _refuseKeys = keys == "refused";
        _holdRest = ctx.Test && Environment.GetEnvironmentVariable(HoldEnv) == "1";
        ctx.Log.Line("listening for Win+V; no window until the first open");
    }

    static string? Str(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// clipboard.state {panel, ok, why?}: a feature that does not know this panel yet (a new install after a rest or a restart)
    /// is told it is up. One call at a time; a broken window says so instead.
    async void OnState(JsonElement st)
    {
        if (st.ValueKind != JsonValueKind.Object || _readyAsked) return;
        bool panel = st.TryGetProperty("panel", out var p) && p.ValueKind == JsonValueKind.True;
        if (panel) return;
        _readyAsked = true;
        var args = _broken ? new JsonObject { ["ok"] = false, ["why"] = _brokenWhy } : new JsonObject { ["ok"] = true };
        var r = await _ctx.CallAsync("clipboard.ready", args);
        _readyAsked = false;
        _ctx.Log.Line(r.Ok ? "told the clipboard feature the panel is " + (_broken ? "broken" : "up") : "clipboard.ready did not go through: " + r.Error);
    }

    string _brokenWhy = "";

    /// A window that could not be made: unhealthy, so Win+V is Windows' own until the next start.
    async void Broke(string why)
    {
        _broken = true;
        _brokenWhy = why;
        _ctx.Log.Line(why);
        var r = await _ctx.CallAsync("clipboard.ready", new JsonObject { ["ok"] = false, ["why"] = why });
        if (!r.Ok) _ctx.Log.Line("clipboard.ready {ok:false} did not go through: " + r.Error);
    }

    bool EnsureWindow()
    {
        if (_win != null) return true;
        if (_broken) return false;
        try { Make(); return true; }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            DropWindow();
            Broke($"the clipboard panel's window could not be made ({PlatformWords.Why(e)})");
            return false;
        }
    }

    /// clipboard.warm {list}: the start-up warm-up. Noted only: no window is made for it (it would cost CPU at rest); the
    /// first clipboard.show brings the list and makes the window.
    void OnWarm(JsonElement p) =>
        _ctx.Log.Line(_win == null ? "warm-up: noted; the window is made at the first open" : "warm-up: noted; the window is already made");

    // ---- the window, made at the first open ----

    void Make()
    {
        Build();                                                           // ClipboardSurface.List.cs
        _win = new Window { Title = ClipboardSurface.Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;                         // not in Alt+Tab
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;   // not on the bar's list
        // TestQuiet: a quiet --test panel is never activated, alpha 0 and click-through. A visible --test panel is never
        // activated by Mantle either (it is shown inactive), but a real click on it may give it the keyboard.
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _win.Activated += (_, e) =>
        {
            // a click elsewhere closes it (through the feature, which sends the hide); a --test panel is left to the test
            // unless the test asked for the keyboard. The window really in front decides (FrontWatch), not Deactivated
            if (!_shown) return;
            if (e.WindowActivationState != WindowActivationState.Deactivated) { KeyboardArrived(); _front?.Look(); }
            else if (_takeKeys) _front?.Deactivated();
        };
        ApplyTheme();
        _ctx.Log.Line("made the panel's window (" + (!_ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: never activated, alpha 0, click-through" : "test, visible: shown inactive") + ")");
    }

    // ---- open, place, close ----

    System.Diagnostics.Stopwatch _openWatch = new();
    Mantle.App.Shell.Diagnostics.OpenWatch? _timing;                         // PKG-047: how long an open takes, one log line
    string? _openLine;                                                     // this open's log line until its verdict is in
    bool _opening;                                                         // OnShow is drawing: only what the panel can show
    string _phases = "";                                                   // where this open's time went, for that line
    double _phaseAt;
    int _gcs;

    void Phase(string what)
    {
        double at = _openWatch.Elapsed.TotalMilliseconds;
        _phases += FormattableString.Invariant($"{(_phases.Length == 0 ? "" : ", ")}{what} {at - _phaseAt:0.0}");
        _phaseAt = at;
    }

    /// clipboard.show {list, arm, error?}: draw the list, place the island where arm says, show it, take the keyboard.
    void OnShow(JsonElement p)
    {
        long asked = System.Diagnostics.Stopwatch.GetTimestamp();
        _openWatch = System.Diagnostics.Stopwatch.StartNew();
        _phases = ""; _phaseAt = 0; _gcs = GC.CollectionCount(0);
        bool cold = _win == null;
        if (!EnsureWindow()) return;
        _timing ??= new(_ctx.Dispatcher, _ctx.Log.Line, () => _hwnd, _ctx.Test);
        if (!_shown) _timing.Start(asked, !cold, Str(p, "from") ?? "clipboard.show");
        NoticeOff();
        _forNotice = _pasting = false;
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var at);
        _pointer = (at.X, at.Y);
        ClearFilter();
        Phase(cold ? "window" : "before");
        _opening = true;
        try { SetList(p, keepSel: false); } finally { _opening = false; }
        Phase("rows");
        try
        {
            Place(p.ValueKind == JsonValueKind.Object && p.TryGetProperty("arm", out var a) ? a : default);
            Phase("place");
            if (_takeKeys) { KeyboardBefore(); WatchFront(); }
            if (!_takeKeys || _refuseKeys) _win!.AppWindow.Show(false);    // TestQuiet: never activated by Mantle
            else if (!_activated) _win!.Activate();
            else { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Win32.SetForegroundWindow(_hwnd); }
            Phase("show");
            _activated = true;
            WindowKinds.StripFrame(_hwnd);
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE);   // on top every time: Windows can let one sink
            bool again = _shown;
            _shown = true;
            _front?.Asked();
            _timing.Rows();                                                // drawn before the window shows (SetList above)
            _timing.Shown();
            int open = ++_seq;
            _scroll.ChangeView(null, 0, null, true);
            Phase("top");
            if (!again) Play(true, null);
            RestSoon();                                                    // ClipboardSurface.List.cs
            Phase("motion");
            _openLine = $"shown ({Str(p, "from") ?? "clipboard.show"}): {_visible.Count} rows; {(cold ? "cold" : "warm")}, up in {_openWatch.ElapsedMilliseconds} ms ({_phases}; {GC.CollectionCount(0) - _gcs} GC)";
            if (_takeKeys) { FocusFilter(); KeyboardCheck(open); }
            else Opened("not asked for the keyboard (test)");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            _shown = false;
            _timing.Failed();
            DropWindow();
            Broke($"the clipboard panel's window did not open ({PlatformWords.Why(e)})");
        }
    }

    /// One line per open, once it is known whether the panel has the keyboard.
    void Opened(string verdict)
    {
        if (_openLine is not { } line) return;
        _openLine = null;
        _ctx.Log.Line(line + "; " + verdict + " at " + _openWatch.ElapsedMilliseconds + " ms");
    }

    static bool Num(JsonElement o, string k, out double v)
    {
        v = 0;
        return o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out v);
    }

    /// <summary><see cref="ClipModel.Place"/>: under the caret when the arm found one ({x, y, h}, screen pixels), else at the
    /// pointer, inside that monitor's work area. The window is the island plus the shadow's room.</summary>
    void Place(JsonElement arm)
    {
        double ax, ay, ah = 0;
        if (arm.ValueKind == JsonValueKind.Object && arm.TryGetProperty("caret", out var c) && Num(c, "x", out ax) && Num(c, "y", out ay))
        {
            if (Num(c, "h", out double hh)) ah = hh;
        }
        else
        {
            Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var pt);
            ax = pt.X; ay = pt.Y;
        }
        var at = new Win32.POINT { X = (int)Math.Round(ax), Y = (int)Math.Round(ay) };
        uint dpi = 96;
        if (Win32.GetDpiForMonitor(Win32.MonitorFromPoint(at, 2 /* MONITOR_DEFAULTTONEAREST */), 0, out uint dx, out _) == 0 && dx > 0) dpi = dx;
        double s = dpi / 96.0;
        var area = DisplayArea.GetFromPoint(new global::Windows.Graphics.PointInt32(at.X, at.Y), DisplayAreaFallback.Nearest);
        if (area == null || area.WorkArea.Width <= 0) { _ctx.Log.Line("the display under the pointer reports no size; the panel opens where it was"); return; }
        var work = new DipRect(area.WorkArea.X / s, area.WorkArea.Y / s, area.WorkArea.Width / s, area.WorkArea.Height / s);
        var r = ClipModel.Place(ax / s, ay / s, ah / s, work).Panel;
        int x = (int)Math.Round((r.X - Room.Left) * s), y = (int)Math.Round((r.Y - Room.Top) * s);
        int w = (int)Math.Round((r.Width + Room.Left + Room.Right) * s), h = (int)Math.Round((r.Height + Room.Top + Room.Bottom) * s);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Shadow(w, h, s);
        var o = area.OuterBounds;
        _lev?.Place(o.Width / s, o.Height / s, r.X - o.X / s, r.Y - o.Y / s, r.Width, r.Height, _dark);
    }

    /// The float shadow round the island (LevitateShadow.Float), one bitmap per window size and scale, made off the UI thread.
    void Shadow(int wp, int hp, double s)
    {
        if (wp <= 0 || hp <= 0) return;
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        var boxes = new[] { new CssShadow.Box(Room.Left, Room.Top, ClipModel.PanelW, ClipModel.PanelH, Radius) };
        var dq = DispatcherQueue.GetForCurrentThread();
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[Math.Max(1, wp) * Math.Max(1, hp) * 4];
            CssShadow.Into(px, wp, hp, s, boxes, LevitateShadow.Float);
            dq?.PostUi("the clipboard shadow", () =>
            {
                if (key != _shadowKey || _win == null) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    /// The pop-over motion (LOOK.md §10: in 160 opacity / 260 translate+scale, out 120/160); reduced motion: fades only.
    void Play(bool inward, Action? done)
    {
        var tracks = inward ? Mantle.Core.Look.Levitate.Motion.PopIn : Mantle.Core.Look.Levitate.Motion.PopOut;
        if (LevitateMotion.Reduced()) tracks = Mantle.Core.Look.Levitate.Motion.Reduce(tracks);
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0);
    }

    /// surface.show clipboard: the same road as Win+V (the feature's toggle), so the feature knows the panel is open.
    public void Show(string why)
    {
        if (_shown) return;
        _ctx.Log.Line("surface.show (" + why + "): Win+V opens the clipboard panel; nothing was shown");
    }

    /// surface.hide clipboard: through the feature (clipboard.close), which sends the hide.
    public void Hide(string why) => _ = _ctx.CallAsync("clipboard.close");

    FrontWatch? _front;   // only when the panel takes the keyboard, while it is up

    void WatchFront() => (_front ??= new FrontWatch("the panel", _ctx.Log.Line,
        () => { if (_shown) _ = _ctx.CallAsync("clipboard.close"); })).Open(_hwnd);

    /// clipboard.hide: the island pops out, then the window hides (parked for the next open).
    void HideNow(string why)
    {
        if (!_shown) return;
        _shown = false;
        _front?.Close();                                                   // before the keyboard goes back
        int seq = ++_seq;
        RestOff();                                                         // ClipboardSurface.List.cs
        Opened("closed before the keyboard check");
        _timing?.Gone();
        KeyboardBack(why);                                                 // ClipboardSurface.Notice.cs
        NoticeOff();
        _forNotice = false;
        _ctx.Log.Line("hidden (" + why + ")");
        if (why == "paste") { _win?.AppWindow.Hide(); _lev?.Down(); return; }   // at once: the window it came from has to come back
        Play(false, () =>
        {
            if (seq != _seq || _shown) return;                             // opened again meanwhile
            _win?.AppWindow.Hide();
            _lev?.Down();
        });
    }

    void DropWindow()
    {
        KeyboardDone(); NoticeOff(); RestOff();
        _front?.Close();
        _lev?.Release(); _lev = null;
        try { _win?.Close(); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _win = null; _hwnd = IntPtr.Zero; _activated = false; _shadowKey = "";
    }

    public void Destroy(string why)
    {
        _shown = false;
        _themeSub?.Dispose(); _stateSub?.Dispose(); _showSub?.Dispose(); _changedSub?.Dispose(); _warmSub?.Dispose(); _hideSub?.Dispose(); _noticeSub?.Dispose();
        DropWindow();
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        ListTheme();                                                       // ClipboardSurface.List.cs
    }
}
