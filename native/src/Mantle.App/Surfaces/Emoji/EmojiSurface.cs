using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Emoji;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.Emoji;

/// <summary>
/// The emoji panel (Win+. and Win+;), Electron's ui/emoji/*. FUNCTION is Core's <see cref="EmojiFeature"/> (where to type, the
/// key watch, what is remembered) and <see cref="EmojiModel"/>'s (search, keys, layout, placement); this draws it.
/// <list type="bullet">
/// <item>The app that is typed in keeps the keyboard: the window is NOACTIVATE, its keys come as emoji.key from the helper's
/// watch. Only when the helper says that watch is not to be had (emoji.keyboard) does the panel take the keyboard itself.</item>
/// <item>No window until the first open; hidden it stays 2 minutes, then goes. The feature is told its handle each time.</item>
/// <item>A pick that was not typed is said: on the foot while the panel is up, else as a small note by itself.</item>
/// <item>No log line carries a pick or a search: counts, milliseconds and outcomes only.</item>
/// </list>
/// The content is in .View.cs, the grid in .Grid.cs. In a quiet test it is alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("emoji", AtStart = true)]
internal sealed partial class EmojiSurface : Mantle.App.Shell.ISurface
{
    public const string Title = "Mantle emoji";
    public const double Radius = 14;
    const int GoneByMs = 220, IdleMs = 120_000, NoteMs = 4600, ReasonMs = 5000, NoticeMs = 8000, SayMs = 3500;
    const int SwHide = 0;
    /// --test only: "1" lets a visible test panel take the keyboard, as it does when the helper cannot watch it.
    public const string KeysEnv = "MANTLE_TEST_EMOJI_KEYS";
    bool TestKeys => _ctx.Test && !Mantle.App.Host.Quiet && Environment.GetEnvironmentVariable(KeysEnv) == "1";
    static readonly Thickness Room = new(44, 12, 44, 88);                  // the float shadow's room

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    readonly List<IDisposable> _subs = new();
    Window? _win;
    IntPtr _hwnd;
    Image _shadow = null!;
    LevitatePanel? _lev;
    bool _dark = true, _shown, _activated, _askedReady, _kbSelf, _closeAfter, _noteOnly, _dropping, _touched;
    int _seq;
    bool _above;
    string _shadowKey = "";
    long _typedIn;                                                         // the window the pick goes to
    EmojiAnchor? _anchor;                                                  // physical pixels
    DispatcherQueueTimerLike? _goneTimer, _idleTimer, _noteTimer, _sayTimer;
    readonly System.Diagnostics.Stopwatch _openWatch = new();

    public bool Shown => _shown;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _subs.Add(ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        }));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.StateEvent, st => { if (!Yes(st, "panel")) TellReady(); }));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.ShowEvent, p => Guarded("did not open", () => Open(p))));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.MovedEvent, Moved));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.HideEvent, p =>
        {
            if (_noteOnly) return;
            string? tell = _untold;
            _untold = null;
            Leave(Str(p, "why") ?? "closed");
            if (tell != null) Note(tell);                                  // said on a foot that is now gone
        }));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.KeyEvent, p =>
        {
            if (_shown && !_noteOnly) Guarded("could not be drawn", () => OnKey(new EmojiKey(Str(p, "key"), Yes(p, "shift"), Str(p, "text"))));
        }));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.NoticeEvent, p => Note(Str(p, "text") ?? "")));
        _subs.Add(ctx.On<JsonElement>(EmojiFeature.KeyboardEvent, p => Guarded("could not take the keyboard", TakeKeyboard)));
        TellReady();
        ctx.Log.Line("listening for Win+. and Win+;; no window until then");
    }

    static string? Str(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Yes(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static double? Num(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static JsonElement Get(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : default;
    static List<string> Strings(JsonElement a)
    {
        var l = new List<string>();
        if (a.ValueKind == JsonValueKind.Array) foreach (var s in a.EnumerateArray()) if (s.ValueKind == JsonValueKind.String) l.Add(s.GetString()!);
        return l;
    }

    // ---- told to the feature ----

    async void TellReady()
    {
        if (_askedReady) return;
        _askedReady = true;
        var r = await _ctx.CallAsync("emoji.ready", _hwnd != IntPtr.Zero && _shown ? new JsonObject { ["panel"] = _hwnd.ToInt64().ToString() } : new JsonObject());
        _askedReady = false;
        _ctx.Log.Line(r.Ok ? "told the emoji feature the panel is ready" : "emoji.ready did not go through: " + r.Error);
    }

    /// Its window's handle (a click on it is not a click outside), or none.
    async void TellWindow(string handle)
    {
        var r = await _ctx.CallAsync("emoji.ready", new JsonObject { ["panel"] = handle });
        if (!r.Ok) _ctx.Log.Line("the window's handle did not go through: " + r.Error);
    }

    async void Broke(string why)
    {
        DropWindow(why, tell: false);
        _ctx.Log.Line("the panel " + why);
        var r = await _ctx.CallAsync("emoji.ready", new JsonObject { ["ok"] = false, ["why"] = "the emoji picker " + why });
        if (!r.Ok) _ctx.Log.Line("emoji.ready (failed) did not go through: " + r.Error);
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

    void Close(string why) => _ = _ctx.CallAsync("emoji.close", new JsonObject { ["why"] = why });

    // ---- open ----

    void Open(JsonElement p)
    {
        _openWatch.Restart();
        ++_seq;
        StopTimers();
        bool warm = _win != null;
        if (!warm) Make();
        KeyboardOff();
        NoteMode(false);
        _touched = false;
        var arm = Get(p, "arm");
        _typedIn = long.TryParse(Str(arm, "hwnd"), out long h) ? h : 0;
        _closeAfter = Yes(p, "closeAfter");
        _anchor = AnchorOf(arm);
        Fill(p);                                                           // EmojiSurface.Grid.cs
        if (Str(p, "notice") is { Length: > 0 } notice) Say(notice, NoticeMs); else Unsay();
        Reveal("shown");
        TellWindow(_hwnd.ToInt64().ToString());                            // the key watch starts now
        if (TestKeys) TakeKeyboard();
        if (_ctx.Test) _ctx.Log.Line($"open: {(warm ? "warm" : "cold")}, {_openWatch.ElapsedMilliseconds} ms, {_flat.Count} in the list");
    }

    /// The caret (its foot and its height), else the pointer the press came with, else where the pointer is.
    static EmojiAnchor? AnchorOf(JsonElement arm)
    {
        foreach (string k in new[] { "caret", "cursor" })
            if (Get(arm, k) is var c && Num(c, "x") is { } x && Num(c, "y") is { } y) return new EmojiAnchor(x, y, k == "caret" ? Num(c, "h") ?? 0 : 0);
        return Pointer();
    }

    static EmojiAnchor? Pointer() => FrameNative.GetCursorPos(out var pt) ? new EmojiAnchor(pt.X, pt.Y) : null;

    /// The caret found late: it moves once (the feature sends it only while nothing was touched).
    void Moved(JsonElement p)
    {
        if (!_shown || _noteOnly || _touched || _win == null || Num(Get(p, "caret"), "x") is null) return;
        _anchor = AnchorOf(p);
        Guarded("could not be placed", () => Place(EmojiModel.PanelH));
        _ctx.Log.Line("moved to the caret");
    }

    void Make()
    {
        Build();                                                           // EmojiSurface.View.cs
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
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        Window made = _win;
        _win.AppWindow.Closing += (_, e) => { e.Cancel = true; Close("esc"); };
        _win.Closed += (_, _) => { if (made == _win && !_dropping) { _win = null; Broke("closed by itself"); } };
        ApplyTheme();
    }

    /// On screen without the keyboard: the app that is typed in stays in front.
    void Reveal(string why)
    {
        Place(_noteOnly ? NoteHeight() : EmojiModel.PanelH);
        IntPtr over = Win32.GetForegroundWindow();
        if (!_activated)
        {
            // WinUI starts drawing at the first Activate; a no-focus window gives the foreground straight back (OsdSurface)
            _activated = true;
            _win!.Activate();
            if (over != IntPtr.Zero && Win32.GetForegroundWindow() == _hwnd) Win32.SetForegroundWindow(over);
        }
        else Win32.ShowWindow(_hwnd, Win32.SW_SHOWNOACTIVATE);
        WindowKinds.StripFrame(_hwnd);
        _shown = true;
        Play(true, null);
        Blink(!_noteOnly);
        if (!Mantle.App.Host.Quiet)
            WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "emoji", over, (ok, because) => { if (!ok) _ctx.Log.Line("NOT on top: " + because); });
        _ctx.Log.Line(why);
    }

    void Place(double height)
    {
        var at = _anchor ?? Pointer() ?? new EmojiAnchor(0, 0);
        var mon = Win32.MonitorFromPoint(new Win32.POINT { X = (int)at.X, Y = (int)at.Y }, 2);
        double s = Win32.GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
        var area = DisplayArea.GetFromPoint(new global::Windows.Graphics.PointInt32((int)at.X, (int)at.Y), DisplayAreaFallback.Nearest);
        if (area == null || area.WorkArea.Width <= 0) { _ctx.Log.Line("the display reports no size; the panel stays where it is"); return; }
        var wa = area.WorkArea;
        const double m = EmojiModel.Margin;
        var r = EmojiModel.Place(new EmojiAnchor(at.X / s, at.Y / s, at.H / s), new EmojiRect(wa.X / s, wa.Y / s, wa.Width / s, wa.Height / s),
            EmojiModel.PanelW + 2 * m, height + 2 * m);
        double px = r.X + m, py = r.Y + m;                                 // the panel itself, in DIP
        _above = !_noteOnly && py < at.Y / s;                             // over the caret it grows from its foot
        if (_panel.Height != height) _panel.Height = height;
        int x = (int)Math.Round((px - Room.Left) * s), y = (int)Math.Round((py - Room.Top) * s);
        int w = (int)Math.Round((EmojiModel.PanelW + Room.Left + Room.Right) * s), h = (int)Math.Round((height + Room.Top + Room.Bottom) * s);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        FrameNative.GetWindowRect(_hwnd, out var now);
        if (now.Right - now.Left != w || now.Bottom - now.Top != h)        // it crossed to a display with another scale, which resized it
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Shadow(w, h, s, height);
        var o = area.OuterBounds;
        _lev?.Place(o.Width / s, o.Height / s, px - o.X / s, py - o.Y / s, EmojiModel.PanelW, height, _dark);
    }

    void Shadow(int wp, int hp, double s, double cardH)
    {
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (wp <= 0 || hp <= 0 || key == _shadowKey) return;
        _shadowKey = key;
        var boxes = new[] { new CssShadow.Box(Room.Left, Room.Top, EmojiModel.PanelW, cardH, Radius) };
        Window? made = _win;
        var dq = _ctx.Dispatcher;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[wp * hp * 4];
            CssShadow.Into(px, wp, hp, s, boxes, LevitateShadow.Float);
            dq.PostUi("the emoji panel's shadow", () =>
            {
                if (key != _shadowKey || _win == null || made != _win) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    void Play(bool inward, Action? done)
    {
        var tracks = inward ? Mantle.Core.Look.Levitate.Motion.PopIn : Mantle.Core.Look.Levitate.Motion.PopOut;
        LevitateMotion.Play(_panel, tracks, done, 0.5, _above ? 1 : 0);                 // reduced motion is its own rule
    }

    // ---- the keyboard, only when the helper cannot watch it ----

    void TakeKeyboard()
    {
        if (!_shown || _win == null || _noteOnly) return;
        _kbSelf = true;
        Hint();
        if (_ctx.Test && !TestKeys) return;                                             // a test window never takes it by itself
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() & ~Win32.WS_EX_NOACTIVATE;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        string got = Focus.Raise(_hwnd);
        _panelGrid.IsTabStop = true;
        if (_panelGrid.IsLoaded) { Keys(got); return; }
        // the first open: a window whose content is not loaded yet has the foreground but no element takes the focus, so the keys went nowhere
        int seq = _seq;
        void Loaded(object s, RoutedEventArgs e)
        {
            _panelGrid.Loaded -= Loaded;
            if (_kbSelf && _shown && _win != null && seq == _seq) Guarded("could not take the keyboard", () => Keys(got));
        }
        _panelGrid.Loaded += Loaded;
    }

    /// The panel takes the keys it now has. "Has the keyboard" is only said when both the window and the element have it.
    void Keys(string got)
    {
        bool took = _panelGrid.Focus(FocusState.Programmatic);
        bool has = Win32.GetForegroundWindow() == _hwnd;
        _ctx.Log.Line(has && took ? "the panel has the keyboard itself" : "the panel did not get the keyboard: " + (has ? "nothing in it took the focus" : got));
        if (!has || !took) Say("Windows did not give this the keyboard. Click an emoji to type it.", NoticeMs);
    }

    void KeyboardOff()
    {
        if (!_kbSelf) return;
        _kbSelf = false;
        if (_hwnd == IntPtr.Zero) return;
        if (_panelGrid != null) _panelGrid.IsTabStop = false;
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_NOACTIVATE;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        var back = new IntPtr(_typedIn);
        if (!_ctx.Test && back != IntPtr.Zero && Win32.GetForegroundWindow() == _hwnd && Win32.IsWindow(back) && !Win32.SetForegroundWindow(back))
            _ctx.Log.Line("Windows refused to hand the keyboard back to the window that had it");
    }

    // ---- close ----

    void Leave(string why)
    {
        if (!_shown || _win == null) return;
        _shown = false;
        int seq = ++_seq;
        StopTimers();
        KeyboardOff();
        void Gone()
        {
            if (seq != _seq || _hwnd == IntPtr.Zero) return;
            Win32.ShowWindow(_hwnd, SwHide);
            _lev?.Down();
            Blink(false);
            Hidden();                                                      // EmojiSurface.Grid.cs
            _idleTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, IdleMs, () => DropWindow("2 min unused"));
        }
        _goneTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, GoneByMs, Gone);
        Guarded("could not close", () => Play(false, null));
        _ctx.Log.Line("closed (" + why + ")");
    }

    void StopTimers()
    {
        _goneTimer?.Stop(); _goneTimer = null;
        _idleTimer?.Stop(); _idleTimer = null;
        _noteTimer?.Stop(); _noteTimer = null;
        _sayTimer?.Stop(); _sayTimer = null;
    }

    void DropWindow(string why, bool tell = true)
    {
        StopTimers();
        ++_seq;
        if (_win == null && _hwnd == IntPtr.Zero) return;
        KeyboardOff();
        _lev?.Release(); _lev = null;
        Window? w = _win;
        _dropping = true;
        _win = null;                                                       // first: its Closed is then ours
        try { w?.Close(); } catch (Exception e) when (e is InvalidOperationException or COMException) { }
        _dropping = false;
        _hwnd = IntPtr.Zero; _shadowKey = ""; _shown = _activated = _noteOnly = false;
        ViewGone();                                                        // EmojiSurface.View.cs
        _ctx.Log.Line("its window is gone (" + why + ")");
        if (tell) TellWindow("");
    }

    /// surface.show emoji: the panel opens only for a press (the feature must know which window is typed in).
    public void Show(string why) => _ctx.Log.Line("opens only with Win+. or Win+; (" + why + ")");
    public void Hide(string why) => Close(why);

    public void Destroy(string why)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        DropWindow(why, tell: false);
    }

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(_dark);
        _lev?.Theme(_dark);
    }
}
