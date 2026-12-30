using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.App.Surfaces.Switcher;
using Mantle.Core.Commands;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.TaskView;
using Mantle.Core.Lifecycle;
using Mantle.Core.Look;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.TaskView;

/// <summary>
/// Task View's window (Win+Tab): one see-through full-screen window over everything on the display Electron's rule picks.
/// It is made on the first open (or ahead, with Keep ready), then waits parked beside the desktop, still shown to
/// Windows, so an open is: draw while parked, take the keyboard, two frames, move onto the display, lift in. Live
/// pictures are asked for only after the page has landed and are given back FIRST on a close, so nothing is captured
/// while Task View is closed. What is on the page is <see cref="TaskViewPage"/>'s; this file is the window: making,
/// opening, closing, the keyboard, losing the front, and the asks to the feature.
/// </summary>
[Mantle.App.Shell.Surface("taskview", AtStart = true)]
internal sealed partial class TaskViewSurface : Mantle.App.Shell.ISurface
{
    /// Lets a UI test on a throwaway desktop take the keyboard for real; any other test run never does.
    public const string KeysEnv = "MANTLE_TEST_TASKVIEW_KEYS";
    const int LandCapMs = 600;

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub;
    bool _dark = true, _destroyed, _keys;

    Window? _win;
    IntPtr _hwnd;
    LevitatePanel? _lev;
    readonly TaskViewPage _page = new();

    TaskViewSession? _s;
    int _round;                                  // one more on every open and close: work of an older one has lost
    bool _up, _landed, _retook, _saidTyping;
    bool _switching;                             // a switch to a window is asked for and not answered yet
    string? _asked;                              // the window the last switch was for
    int _nobody;                                 // looks in a row that found no window in front at all
    IntPtr _prev;
    PhysRect _screen;
    double _scale = 1;
    DispatcherQueueTimer? _blur;

    internal DispatcherQueue Queue => _ctx.Dispatcher;
    internal void Say(string line) => _ctx.Log.Line(line);

    /* ---- ISurface -------------------------------------------------------------------------------- */

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _keys = ctx.Test && !Mantle.App.Host.Quiet && Environment.GetEnvironmentVariable(KeysEnv) == "1";
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            if (_win != null) Try("the theme change", ApplyTheme);
        });
        TaskViewOverlay.Instance.Seat(this);
    }

    /// Opening is the feature's (it reads the window list first).
    public void Show(string why) => Say($"asked to open ({why}): Task View opens through its own command");
    public void Hide(string why) { if (_s != null) Do(_page.Dismiss(why)); }
    public bool Shown => _s != null;

    public void Destroy(string why)
    {
        _destroyed = true;
        TaskViewOverlay.Instance.Unseat(this);
        _themeSub?.Dispose();
        DropNow(why);
    }

    /* ---- making and dropping the window ----------------------------------------------------------- */

    bool Takes => !_ctx.Test || _keys;            // may this run take the keyboard at all

    internal async Task<string?> MakeNow(string via)
    {
        if (_destroyed) return "Task View is resting";
        if (_win != null) { TaskViewOverlay.Instance.Made(true); return null; }
        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        Make();
        await Painted(TaskViewGuards.RevealLateMs);
        if (_win == null) return "its window closed while it was being made";
        TaskViewOverlay.Instance.Made(true);
        Say(FormattableString.Invariant($"window made in {System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds:0} ms ({via}), parked"));
        return null;
    }

    void Make()
    {
        BuildPage();
        var win = new Window { Title = TaskViewGuards.WindowTitle, Content = _holder };
        _win = win;
        try
        {
            var p = OverlappedPresenter.Create();
            p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
            p.SetBorderAndTitleBar(false, false);
            win.AppWindow.SetPresenter(p);
            win.AppWindow.IsShownInSwitchers = false;
            win.SystemBackdrop = new TransparentBackdrop();
            _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(win);
            int none = Win32.DWMWA_COLOR_NONE;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
            int round = Win32.DWMWCP_DONOTROUND;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            WindowKinds.Frameless(_hwnd);
            WindowKinds.HearDisplay(_hwnd, _ctx.Dispatcher, "Task View", why => { if (ReferenceEquals(win, _win)) Try("a display change", () => DisplayChanged(why)); });
            WindowKinds.StripFrame(_hwnd);
            long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
            if (!Takes) ex |= WindowKinds.WS_EX_NOACTIVATE;
            Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
            Win32.SetLayeredWindowAttributes(_hwnd, 0, (byte)(Mantle.App.Host.Quiet ? 0 : 255), Win32.LWA_ALPHA);
            TransparentBackdrop.MakeSeeThrough(_hwnd);
            win.Closed += (_, _) => Gone(win, "its window was closed");
            win.AppWindow.Destroying += (_, _) => Gone(win, "its window was destroyed");
            win.Activated += (_, e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated) Try("losing the front", Deactivated);
            };
            _screen = SwitcherOverlay.Instance.PrimaryMon;
            _scale = ScaleOf(_screen);
            Size();
            Park();
            win.AppWindow.Show(false);
            WindowKinds.StripFrame(_hwnd);
            Park();
            if (_holder.XamlRoot is { } xr) xr.Changed += (_, _) => { if (ReferenceEquals(win, _win) && _up) Try("a display change", Refit); };
        }
        catch
        {
            DropWindow();
            throw;
        }
    }

    void Gone(Window which, string why)
    {
        if (!ReferenceEquals(which, _win)) return;
        _win = null;
        Broke(why);
    }

    /// Something threw or the window died: it is dropped, and an open Task View is ended so the keyboard is not lost in it.
    void Broke(string why)
    {
        Say($"the window is gone ({why}); it is made again at the next Win+Tab");
        var s = _s;
        DropNow(why);
        if (s == null || _destroyed) return;
        Go("ending it", async () => await _ctx.CallAsync("taskview.dismiss", new JsonObject { ["seq"] = s.Seq, ["why"] = "its window closed" }));
    }

    internal void DropNow(string why)
    {
        _round++;
        _s = null; _up = _landed = false;
        TaskViewOverlay.Instance.Made(false);
        StopTimers();
        ClearPictures(why);
        _page.Close();
        DropWindow();
    }

    void DropWindow()
    {
        _lev?.Release(); _lev = null;
        ForgetPage();
        var w = _win;
        _win = null; _hwnd = IntPtr.Zero;
        TaskViewOverlay.Instance.Made(false);
        try { w?.Close(); }
        catch (Exception e) when (e is InvalidOperationException or COMException) { Say($"closing the window failed ({e.GetType().Name})"); }
    }

    /* ---- where it is -------------------------------------------------------------------------------- */

    static double ScaleOf(PhysRect r)
    {
        var m = Win32.MonitorFromPoint(new Win32.POINT { X = (int)(r.X + r.W / 2), Y = (int)(r.Y + r.H / 2) }, 2 /* nearest */);
        return m != IntPtr.Zero && Win32.GetDpiForMonitor(m, 0, out uint dx, out _) == 0 && dx > 0 ? dx / 96.0 : 1;
    }

    PhysRect ScreenFor(TaskViewList list)
    {
        var all = SwitcherOverlay.Instance.Displays;
        if (all.Count == 0) return SwitcherOverlay.Instance.PrimaryMon;
        FrameNative.GetCursorPos(out var pt);
        return all[Math.Clamp(TaskViewRules.DisplayFor(list.Monitor, pt.X, pt.Y, all), 0, all.Count - 1)];
    }

    double W => _screen.W / _scale;
    double H => _screen.H / _scale;

    void Put(PhysRect r) => _win?.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32((int)r.X, (int)r.Y, (int)r.W, (int)r.H));
    void Park() { _up = false; Put(TaskViewGuards.ParkRect(_screen, SwitcherOverlay.Instance.Displays)); }

    /// Onto its display, over every other window, without taking the keyboard by that.
    void Raise()
    {
        Put(_screen);
        WindowKinds.SetWindowPosE(_hwnd, Win32.HWND_TOPMOST, (int)_screen.X, (int)_screen.Y, (int)_screen.W, (int)_screen.H, Win32.SWP_NOACTIVATE);
        _up = true;
    }

    /// Its display changed while its window was up, or while it was kept off the screen for the next Win+Tab.
    void DisplayChanged(string why)
    {
        uint had = Win32.GetDpiForWindow(_hwnd);
        Say($"{why}: {had} dpi, {(_up ? "open" : "not open")}");
        bool right = WindowScale.Follow(_hwnd, Say);
        if (!_up)
        {
            if (!right && _s == null) DropWindow();   // the next Win+Tab makes a new one, at the display's scale
            return;
        }
        Refit();
        if (Win32.GetDpiForWindow(_hwnd) != had || why.EndsWith("settled", StringComparison.Ordinal)) SyncPictures(true);
    }

    /// The display it is on changed its size or scale, or went away: laid out again where it now belongs.
    void Refit()
    {
        if (_s == null || !_up) return;
        var all = SwitcherOverlay.Instance.Displays;
        bool there = false;
        foreach (var d in all) there |= d == _screen;
        var to = there ? _screen : ScreenFor(_s.List);
        double scale = ScaleOf(to);
        bool off = !FrameNative.GetWindowRect(_hwnd, out var r) || r.Left != to.X || r.Top != to.Y || r.Right - r.Left != to.W || r.Bottom - r.Top != to.H;
        if (to == _screen && Math.Abs(scale - _scale) < 0.001 && !off) return;
        Move(to, scale);
    }

    void Move(PhysRect to, double scale)
    {
        _screen = to; _scale = scale;
        ClearPictures("the page moved");
        Size();
        _page.Resize(W, H);
        Draw();
        if (!_up) return;
        Raise();
        SyncPictures(true);
    }

    /* ---- opening ------------------------------------------------------------------------------------- */

    internal async Task<string?> Open(TaskViewSession s, IReadOnlyDictionary<string, string> names, double before, long at)
    {
        if (_destroyed) return "Task View is resting";
        double Ms() => before + System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
        int round = ++_round;                    // a close still folding has lost
        StopTimers();
        ClearPictures("a new open");
        HideToast();
        if (_win != null && !WindowScale.Follow(_hwnd, Say)) DropWindow();
        if (_win == null) Make();
        TaskViewOverlay.Instance.Made(true);
        _s = s;
        _landed = _retook = _saidTyping = _switching = false;
        _asked = null; _nobody = 0;
        if (_up) Park();
        _screen = ScreenFor(s.List);
        _scale = ScaleOf(_screen);
        Park();
        Size();
        _page.Open(s.Seq, s.List, s.ListReason, W, H);
        _page.Apps(names);
        Hidden(true);
        Draw();
        _lev?.Place(W, H, 0, 0, W, H, _dark);

        var front = Win32.GetForegroundWindow();
        if (front != _hwnd) _prev = front;
        ClickThrough(Mantle.App.Host.Quiet);
        string? kb = TakeKeyboard();             // while still off screen, so the first letter typed is already ours
        if (kb == null) s.KeyboardMs = Ms();
        bool painted = await Painted(Math.Max(120, (int)(TaskViewGuards.RevealLateMs - Ms())));
        if (round != _round) return null;        // closed (or opened again) meanwhile: whoever did that has the window now
        if (_win == null) return "its window closed while it was opening";
        s.PaintedMs = Ms();
        if (!painted) Say("the page was not drawn in time; it is shown as it is");

        Raise();
        HearFront();
        if (kb != null) kb = TakeKeyboard();
        if (kb == null) s.KeyboardMs ??= Ms();
        else
        {
            s.KeyboardWhy = kb;
            if (Takes) Typing(TaskViewRules.TypingLost);
        }
        s.ShownMs = Ms();
        Hidden(false);
        if (_hinge != null) _hinge.Open(W, () => Land(round));
        else
        {
            LevitateMotion.Play(_back, new[] { new Track("opacity", 0, 1, 240, 0, LevitateTokens.EaseLift) });
            LevitateMotion.LiftIn(_content, () => Land(round));
        }
        After(LandCapMs, () => Land(round));
        StartCaret();
        return null;
    }

    /// The page stands still now: pictures are drawn by Windows on top of it and could not ride along.
    void Land(int round)
    {
        if (round != _round || _landed || _s == null || _win == null) return;
        _landed = true;
        Try("the pictures", () => { Refit(); SyncPictures(true); });
    }

    /// Null: the keyboard is ours. Else why not. In a test run it is never asked for.
    string? TakeKeyboard()
    {
        if (!Takes) return "a test run never takes the keyboard";
        if (Win32.GetForegroundWindow() != _hwnd)
        {
            string got = Focus.Raise(_hwnd);
            if (!got.StartsWith("focused", StringComparison.Ordinal)) return got;
            // Windows can say yes and leave the other window in front (a window that has just opened). No front window at all is
            // the change on its way.
            var now = Win32.GetForegroundWindow();
            if (now != _hwnd && now != IntPtr.Zero) return "Windows said yes and kept the other window in front";
        }
        _holder.Focus(FocusState.Programmatic);
        return null;
    }

    void ClickThrough(bool on)
    {
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        long want = on ? ex | Win32.WS_EX_TRANSPARENT : ex & ~Win32.WS_EX_TRANSPARENT;
        if (want != ex) Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(want));
    }

    /// Out of sight for its first frame (both parts), or back to full.
    void Hidden(bool on)
    {
        foreach (var el in new UIElement[] { _back, _content })
        {
            var v = ElementCompositionPreview.GetElementVisual(el);
            v.StopAnimation("Opacity");
            v.Opacity = on ? 0 : 1;
        }
    }

    /// Two frames of the page as it is now are drawn (true), or the time ran out (false).
    Task<bool> Painted(int capMs)
    {
        _holder.UpdateLayout();
        var done = new TaskCompletionSource<bool>();
        int n = 0;
        void Frame(object? sender, object e)
        {
            if (++n < 2) return;
            CompositionTarget.Rendering -= Frame;
            done.TrySetResult(true);
        }
        CompositionTarget.Rendering += Frame;
        After(capMs, () =>
        {
            CompositionTarget.Rendering -= Frame;
            done.TrySetResult(false);
        });
        return done.Task;
    }

    /* ---- closing --------------------------------------------------------------------------------------- */

    internal void End(long seq, string why, bool giveBack)
    {
        if (_s?.Seq != seq) return;
        _s = null;
        int round = ++_round;
        StopTimers();
        ClearPictures(why);                      // first: Windows draws them over the page and they would not fold with it
        _page.CancelDrag();
        DrawChip();
        HideToast();
        if (_win == null) return;
        if (giveBack && Takes && Win32.GetForegroundWindow() == _hwnd && _prev != IntPtr.Zero && Win32.IsWindow(_prev))
        {
            string got = Focus.Raise(_prev);
            if (!got.StartsWith("focused", StringComparison.Ordinal)) Say($"the keyboard could not go back to the window that had it ({got})");
        }
        ClickThrough(true);
        if (!_up) { Folded(round); return; }
        if (_hinge != null) _hinge.Close(W, () => Folded(round));
        else
        {
            LevitateMotion.Play(_back, new[] { new Track("opacity", 1, 0, LevitateTokens.DurMs, 0, LevitateTokens.Ease) });
            LevitateMotion.SinkOut(_content, () => Folded(round));
        }
        After(TaskViewGuards.FoldCapMs, () => Folded(round));
    }

    void Folded(int round)
    {
        if (round != _round || _win == null) return;
        _round++;                                // once: the motion's end and its cap both come here
        Try("parking", () =>
        {
            Park();
            _hinge?.Rest();
            _landed = false;
            _page.Close();
            Draw();
            _lev?.Down();
            _icons.Trim();
            if (Takes && Win32.GetForegroundWindow() == _hwnd) RaiseTop();
            _prev = IntPtr.Zero;
        });
    }

    /// Task View still holds the keyboard after it has gone (a desktop switch): the top window of this desktop gets it.
    void RaiseTop()
    {
        uint me = (uint)Environment.ProcessId;
        var h = _hwnd;
        for (int i = 0; i < 2000 && (h = Win32.GetWindow(h, 2 /* the next one down */)) != IntPtr.Zero; i++)
        {
            if (!Win32.IsWindowVisible(h) || WindowKinds.IsCloaked(h) || Win32.IsIconic(h)) continue;
            long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
            if ((ex & (Win32.WS_EX_TOOLWINDOW | WindowKinds.WS_EX_NOACTIVATE)) != 0) continue;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) continue;
            Focus.Raise(h);
            return;
        }
    }

    /* ---- losing the front -------------------------------------------------------------------------------- */

    IntPtr _frontHook;
    Win32.WinEventProc? _onFront;   // kept: Windows holds only the pointer

    /// WinUI's Deactivated alone misses a loss now and then, and one look can come while the front is ours for a moment. So
    /// Windows' own word for every change of the front asks for a look too, from the open to the close.
    void HearFront()
    {
        if (!Takes || _frontHook != IntPtr.Zero) return;
        _onFront ??= (_, _, hwnd, _, _, _, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (hwnd != _hwnd) Try("losing the front", Deactivated);
        };
        _frontHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onFront, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
        if (_frontHook == IntPtr.Zero) Say("Windows does not tell which window comes to the front; a loss of the keyboard can be missed");
    }

    void StopHearing()
    {
        if (_frontHook != IntPtr.Zero) Win32.UnhookWinEvent(_frontHook);
        _frontHook = IntPtr.Zero;
    }

    void Deactivated()
    {
        if (_s == null || !_up || !Takes) return;
        int round = _round;
        _blur?.Stop();
        _blur = After(TaskViewGuards.BlurGraceMs, () => { if (round == _round && _s != null) Try("losing the front", Blurred); });
    }

    void Blurred()
    {
        var f = Win32.GetForegroundWindow();
        // No window at all is in front after a switch: Windows has given the front away and the window that gets it has not
        // taken it yet. Taking the keyboard back now would undo that switch, so it is looked at again, for about a second.
        if (f == IntPtr.Zero && _asked != null && _nobody < 10) { _nobody++; Deactivated(); return; }
        _nobody = 0;
        TaskViewFront? front = null;
        if (f != IntPtr.Zero)
        {
            Win32.GetWindowThreadProcessId(f, out uint pid);
            PhysRect? at = FrameNative.GetWindowRect(f, out var r) ? new PhysRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;
            front = new(f.ToInt64(), pid == (uint)Environment.ProcessId, at);
        }
        switch (TaskViewRules.Blur(f == _hwnd, front, _hwnd.ToInt64(), _screen, _retook, _switching, asked: _asked is { } a && TaskViewOverlay.InFront(a)))
        {
            case TaskViewBlur.EndSwitched: Do(_page.Dismiss(TaskViewRules.EndSwitchedWhy)); break;
            case TaskViewBlur.EndMantle: Do(_page.Dismiss(TaskViewRules.EndMantleWhy)); break;
            case TaskViewBlur.EndOtherScreen: Do(_page.Dismiss(TaskViewRules.EndOtherScreenWhy)); break;
            case TaskViewBlur.TakeBack:
                _retook = true;
                if (TakeKeyboard() is { } why) { Say($"the keyboard could not be taken back ({why})"); Typing(TaskViewRules.TypingTaken); }
                else { Say($"another window took the keyboard; it was taken back ({(f == IntPtr.Zero ? "no window was in front" : "another program's window was in front")})"); Deactivated(); }   // looked at once more: without the front, no other loss is ever told
                break;
            case TaskViewBlur.StayWithout:
                Say("another window took the keyboard again; the page stays without it");
                Typing(TaskViewRules.TypingTaken);
                break;
        }
    }

    void Typing(string words)
    {
        if (_saidTyping) return;
        _saidTyping = true;
        Toast(words, info: false);
    }

    /* ---- what the feature sends ---------------------------------------------------------------------------- */

    internal void Update(TaskViewUpdate u, IReadOnlyDictionary<string, string> names)
    {
        if (_s?.Seq != u.Seq || _win == null) return;
        _page.Update(u.List);
        _page.Apps(names);
        if (u.List.Monitor is not null)
        {
            var to = ScreenFor(u.List);
            if (to != _screen) { Move(to, ScaleOf(to)); return; }
        }
        Draw();
        SyncPictures(true);
    }

    internal void Notice(TaskViewNotice n) { if (_s?.Seq == n.Seq && _win != null) Toast(n.Text, n.Info); }

    /* ---- what the page asks ----------------------------------------------------------------------------------- */

    /// One ask (and what follows from its answer) to the feature. A failure is said on the page.
    void Do(TaskViewAsk? first)
    {
        if (first is null || _s is not { } s) return;
        Go("asking for " + first.Verb, async () =>
        {
            for (var ask = first; ask is not null;)
            {
                bool switches = ask.Verb == "activate";
                if (switches) { SwitcherOverlay.AllowForeground(-1); _switching = true; _asked = ask.Hwnd; _nobody = 0; }   // the right to come forward is this window's to give
                CommandResult r;
                try { r = await _ctx.CallAsync("taskview." + ask.Verb, ask.Args(s.Seq)); }
                finally { if (switches && _s?.Seq == s.Seq) _switching = false; }           // a newer open has its own
                if (_s?.Seq != s.Seq || _win == null) return;
                if (switches && !r.Ok) Deactivated();   // a front lost during the switch was ignored, and Windows won't tell it again
                var (fresh, created, ended) = ask.Verb == "desk" && r.Ok ? ReadDesk(r.Result) : default;
                if (ended) return;
                var next = _page.Answered(ask, r.Ok, fresh, created);
                if (!r.Ok) Toast(TaskViewPage.CouldNot + " " + r.Error, info: false);
                Draw();
                SyncPictures(fresh is not null);
                ask = next;
            }
        });
    }

    static (TaskViewList? Fresh, string? Created, bool Ended) ReadDesk(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } e) return default;
        if (e.TryGetProperty("ended", out var x) && x.ValueKind == JsonValueKind.True) return (null, null, true);
        if (e.TryGetProperty("stale", out var o) && o.ValueKind == JsonValueKind.True) return default;
        string? made = e.TryGetProperty("created", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        return (TaskViewList.Parse(e), made, false);
    }

    /* ---- small things ------------------------------------------------------------------------------------------- */

    readonly HashSet<DispatcherQueueTimer> _timers = new();

    /// Once, after ms, on the UI thread; every one still waiting is stopped when Task View closes.
    DispatcherQueueTimer After(int ms, Action work)
    {
        var t = Queue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms));
        t.IsRepeating = false;
        t.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            _timers.Remove(t);
            work();
        };
        _timers.Add(t);
        t.Start();
        return t;
    }

    void StopTimers()
    {
        foreach (var t in _timers) t.Stop();
        _timers.Clear();
        _blur = null;
        StopHearing();
        StopPageTimers();
    }

    internal void Try(string what, Action work)
    {
        try { work(); }
        catch (Exception e) { Broke($"{what} failed ({PlatformWords.Why(e)})"); }
    }

    async void Go(string what, Func<Task> work)
    {
        var win = _win;
        try { await work(); }
        catch (Exception e)
        {
            if (ReferenceEquals(win, _win) && win != null) Broke($"{what} failed ({PlatformWords.Why(e)})");
            else Say($"{what} failed ({PlatformWords.Kind(e)})");
        }
    }
}
