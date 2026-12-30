using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell.Material;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.Corners;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mantle.Core.Platform;

namespace Mantle.App;

/// The bar frame (bar.md "Bar shell"): where the bar sits, when it shows, how it moves, staying on top, the dock
/// app bar, display and DPI changes, and the live glass. Three modes:
///   hover (a live run, or MANTLE_TEST_HOVER=1): hidden at rest, revealed by the bottom 4 DIP (BAR-009, BAR-026);
///   dock (--dock): a permanent app bar reserved through the platform (BAR-106), never hidden;
///   up (every other --test or scratch run): shown and still, which the bench, parity and smoke stages expect.
public sealed partial class BarWindow
{
    const int RevealMs = 560, HideMs = 240, FadeOnlyMs = 120, DisplayQuietMs = 400;
    const double DownY = BarGeometry.BarH * 0.75, DownS = 0.94, FadeK = 0.4;   // bar.css down pose; opacity in the first 40 %
    // ui/shared/glass-light.css --m-spring (CSS linear(), 41 evenly spaced points)
    static readonly float[] Spring = { 0f, 0.0208f, 0.0739f, 0.1478f, 0.2337f, 0.3245f, 0.4153f, 0.5025f, 0.5838f, 0.6577f, 0.7235f,
        0.7808f, 0.8301f, 0.8716f, 0.906f, 0.9341f, 0.9566f, 0.9742f, 0.9876f, 0.9977f, 1.0049f, 1.0098f, 1.0128f, 1.0145f,
        1.0151f, 1.015f, 1.0143f, 1.0132f, 1.012f, 1.0106f, 1.0092f, 1.0079f, 1.0066f, 1.0055f, 1.0044f, 1.0035f, 1.0028f,
        1.0021f, 1.0015f, 1.0011f, 1f };

    BarGeometry _g;
    internal string FrameMode { get; private set; } = "up";
    volatile bool _revealed;
    bool _hiding, _gaveUp;
    long _leftAt = -1, _outAt = -1;
    int _tickPending, _animSeq, _reveals;
    volatile bool _stopPoll;
    Visual? _vis;
    LiveGlass? _live;
    int _glassW, _glassH;
    WriteableBitmap? _glassBmp;
    IBarShell? _shell;
    DispatcherQueueTimer? _burst;
    Mantle.Core.Features.TopBar.TopBarBurst? _placeBurst;
    FrameNative.SubclassProc? _sub;
    Win32.WinEventProc? _hookProc;
    IntPtr _hookShow, _hookFg, _hookTray;
    readonly List<long> _raiseTimes = new();
    bool _reducedMotion = Mantle.App.Shell.Levitate.LevitateMotion.Reduced();
    /// Read each time: Windows' "Animation effects" can be switched while the bar runs, and the bar and its pop-ups follow
    /// from their next move on (BAR-032). Electron's media query is as live.
    internal bool ReducedMotion
    {
        get {
            bool now = Mantle.App.Shell.Levitate.LevitateMotion.Reduced();
            if (now != _reducedMotion) { _reducedMotion = now; Host.Log.Line("bar frame: Windows animation effects were switched " + (now ? "off: fades only from now on" : "on: full motion from now on")); }
            return now;
        }
    }
    /// The shared spring (samples 0..1) the pop-ups' entrance rides too (BAR-387).
    internal static float[] SpringCurve => Spring;

    /// Pop-ups hold the bar up while one is open (WIN-019, BAR-102); the bar closes them when it hides (BAR-024).
    internal Func<bool>? HoldsBar;
    internal event Action<string>? Hiding;
    internal event Action? Revealed;
    internal bool IsUp => FrameMode != "hover" || (_revealed && !_hiding);
    internal IntPtr Hwnd => _hwnd;
    internal BarGeometry Geometry => _g;

    /// The host wires the platform in (the dock app bar). Without it a dock run reserves nothing and says so.
    internal void UseShell(IBarShell shell) { _shell = shell; if (FrameMode == "dock" && _started) _ = DockBar("the platform was wired to the bar"); }
    bool _started;

    static string PickMode()
    {
        if (Host.Args.Has("dock")) return "dock";
        if (Host.Args.Kind == RunKind.Live || Host.Env("MANTLE_TEST_HOVER") == "1") return "hover";
        return "up";
    }

    void TakeGeometry(BarGeometry g)
    {
        _g = g;
        _scale = g.Scale; _monitor = g.Monitor; _pillW = g.PillWdip; _pillPx = g.Pill;
        _winPx = new Windows.Graphics.RectInt32(g.Window.Left, g.Window.Top, g.Window.Right - g.Window.Left, g.Window.Bottom - g.Window.Top);
        BarMotion.Place(g, IsUp);
    }

    /// XAML sizes from the geometry; after the first time also the shadow (it is drawn for one pill width).
    /// The pill's hairlines the way Chromium draws them at any scale: the 1 px CSS border (`.bar::after`) is
    /// floor(scale) device px, at least 1, and the lip (`--lg-lip-up: inset 0 1px 0`) is a shadow, so exactly
    /// 1 DIP, anti-aliased, starting right inside that border. WinUI's layout rounding drew both 2 px at 150 %
    /// (parity run 42371182726: the top edge a row thicker and the lip a row lower, light-150 0.9616, dark-150 0.955).
    void SnapHairlines(double s)
    {
        double border = Math.Max(1, Math.Floor(s)) / s;   // DIP
        Edge.BorderThickness = new Thickness(border);
        Lip.UseLayoutRounding = false;
        Lip.Margin = new Thickness(border);
    }

    void ApplyGeometry(BarGeometry g, string why)
    {
        bool widthChanged = Math.Abs(g.PillWdip - _pillW) > 0.01;
        TakeGeometry(g);
        Root.Width = _pillW + 2 * BarGeometry.SideNow;
        Root.Height = BarGeometry.ShadowTop + BarGeometry.BarHNow + BarGeometry.LiftNow;
        Pill.Width = _pillW;
        Pill.Margin = new Thickness(BarGeometry.SideNow, BarGeometry.ShadowTop, 0, 0);
        SnapHairlines(g.Scale);
        if (_vis != null) _vis.CenterPoint = new Vector3((float)(Root.Width / 2), (float)(BarGeometry.ShadowTop + BarGeometry.BarHNow), 0);
        if (BarGeometry.Islands) LayoutIslands("the geometry changed (" + why + ")");   // lane r13-bar-islands (BarWindow.Islands.cs)
        else if (widthChanged && !_dark && _started) AddShadow();
        if (_started) Host.Log.Line($"bar placed ({why}): {g.Describe()}");
    }

    void Move(uint extra = 0) =>
        Win32.SetWindowPos(_hwnd, FrameNative.HWND_TOPMOST, _winPx.X, _winPx.Y, _winPx.Width, _winPx.Height, FrameNative.SWP_NOACTIVATE | extra);

    /// After the first show (ShowBar): the mode starts here.
    void StartFrame()
    {
        _started = true;
        _sub = SubProc;
        FrameNative.SetWindowSubclass(_hwnd, _sub, new UIntPtr(0x4D46), IntPtr.Zero);
        // the islands look (lane r13-bar-islands) frosts each island from the shared still (LevitatePanel): no live capture
        if (!BarGeometry.Islands) _live = new LiveGlass(_hwnd, DispatcherQueue, PrepareShot, ShowShot, Host.Log.Line);
        else Host.Log.Line("bar glass: the islands look: each island is frosted from the shared still, no live capture of the screen behind the bar");
        Closed += (_, _) => StopFrame();
        StartPopups();
        Host.Log.Line($"bar frame: {FrameMode} mode ({ModeWhy()}); {_g.Describe()}; {(_reducedMotion ? "Windows animation effects are off: fades only" : "full motion")}");
        if (FrameMode == "hover") {
            _vis!.Opacity = 0;   // BAR-016: nothing paints before the first reveal
            CompositionTarget.Rendering += HideAfterFirstFrame;
            StartPoll();
            Host.Log.Line("bar keep zone: " + BarIntent.Describe(_g.Place()));
            SayWatch(true, WatchHover);   // each reveal's ArmWatch then says the real hook result
        } else {
            _revealed = true;
            if (FrameMode == "dock") { _ = DockBar("start"); _live?.Reveal(_dark); }
            // the bar is up for good here, so it is watched for good: Windows' taskbar is an always-on-top window too, and it
            // comes up over the bar when it is given the front or Explorer raises it (BarCover)
            if (Host.Quiet) SayWatch(true, WatchQuiet);
            else { ArmWatch(); CheckOnTop("start"); }
        }
    }

    static string ModeWhy() => Host.Args.Has("dock") ? "--dock: a permanent app bar"
        : Host.Args.Kind == RunKind.Live ? "a live run: hidden at rest, revealed at the bottom edge"
        : Host.Env("MANTLE_TEST_HOVER") == "1" ? "MANTLE_TEST_HOVER=1 asks a test run for the live hover behaviour"
        : "a test or scratch run keeps the bar up and still (MANTLE_TEST_HOVER=1 for the hover behaviour)";

    void HideAfterFirstFrame(object? s, object e)
    {
        CompositionTarget.Rendering -= HideAfterFirstFrame;
        if (_revealed) return;
        Win32.ShowWindow(_hwnd, FrameNative.SW_HIDE);
        ClearPicture();
        Host.Log.Line("bar hidden: at rest until the cursor reaches the bottom edge");
        Tick();
        IdleProbe.Arm(DispatcherQueue);   // test runs only (MANTLE_TEST_IDLE_PROBE): what wakes the app at rest
    }

    void StopFrame()
    {
        BarMotion.Gone();
        _stopPoll = true;
        WakePoll();
        DisarmWatch();
        _top?.Rest();   // still asked for as it closes: no hook stays behind (BarWindow.TopBand.cs)
        _live?.Hide();
        if (FrameMode == "dock" && _shell != null) {
            try { if (!_shell.RemoveAsync(_hwnd).Wait(4000)) Host.Log.Line("dock: removing the app bar took over 4 s (Explorer drops it when the window goes)"); }
            catch (AggregateException e) { Host.Log.Line("dock: removing the app bar failed: " + PlatformWords.Kind(e)); }
        }
    }

    // ------------------------------------------------------------------ the hover poll (BAR-027)
    /// A plain background thread: one GetCursorPos per 80 ms hidden, 60 ms shown. The UI thread is woken only when the
    /// edge may bring the bar up or the bar is up, so a hidden bar costs one cursor read per beat and nothing else.
    /// Hidden and with a still pointer away from the edge it waits for the pointer's next move instead (HoverRest,
    /// PointerPark), with a look every 500 ms behind it.
    /// A game changes none of this: the edge answers as fast over one as anywhere (BAR-094). Whether it may bring the bar up
    /// is asked here, not on the UI thread, so a refusal wakes nothing.
    void StartPoll()
    {
        var gate = new RevealGate(() => Games?.Invoke() ?? Mantle.Core.Features.GameNow.None, BarFront.Read, Host.Log.Line, FrameNative.PointerHidden);
        new Thread(() => {
            var rest = new HoverRest();
            Func<bool> called = () => _stopPoll || Volatile.Read(ref _pollCalled) == 1;
            while (!_stopPoll) {
                Volatile.Write(ref _pollCalled, 0);   // before the reads: a call after them counts
                if (!_revealed && rest.MayPark(Environment.TickCount64)) {
                    if (rest.Woke(_park.Wait(called, HoverRest.SafetyMs), Environment.TickCount64) is { } said) Host.Log.Line(said);
                }
                else Thread.Sleep(_revealed ? BarIntent.PollShownMs : BarIntent.PollHiddenMs);
                if (_stopPoll) break;
                if (!FrameNative.GetCursorPos(out var pt)) continue;
                bool inBand = BarIntent.InBand(_g.Place(), pt.X, pt.Y, CornerClaims.Live);
                if (rest.Look(pt.X, pt.Y, _revealed || inBand, Environment.TickCount64) is { } missed) Host.Log.Line(missed);
                if (!_revealed && !inBand) continue;
                if (Volatile.Read(ref _tickPending) == 1) continue;   // one tick queued at a time
                string? reveal = null;
                if (!_revealed) {
                    var v = gate.Ask(Environment.TickCount64);   // it logs each new reason itself
                    if (v.Blocked) continue;
                    reveal = "the cursor reached the bottom edge" + (v.Reason == null ? "" : $" ({v.Reason})");
                }
                Volatile.Write(ref _tickPending, 1);
                Mantle.Core.Lifecycle.IdleTally.Hit("ui post (hover poll)");
                _uiQueue.PostUi("bar frame work", () => { Volatile.Write(ref _tickPending, 0); HoverTick(pt, reveal); });
            }
            _park.Up();
        }) { IsBackground = true, Name = "bar hover poll" }.Start();
    }

    int _pollCalled;
    readonly PointerPark _park = new();

    /// The poll looks again now, however it waits. Any thread.
    void WakePoll() { Volatile.Write(ref _pollCalled, 1); _park.Call(); }

    /// What game mode knows now (GameWatch.Now). Read on the poll thread.
    internal volatile Func<Mantle.Core.Features.GameNow>? Games;

    /// <param name="reveal">why the edge may bring the hidden bar up, or null</param>
    void HoverTick(Win32.POINT pt, string? reveal)
    {
        long now = Environment.TickCount64;
        if (!_revealed) {
            if (reveal != null) Reveal(reveal);
            return;
        }
        string zone = BarIntent.Zone(_g.Place(), pt.X, pt.Y, CornerClaims.Live);
        if (HoldsBar?.Invoke() == true) zone = "in";
        if (zone == "in" && _hiding) { Reveal("the cursor came back before the bar finished sliding away"); return; }   // BAR-099
        if (_hiding) return;
        string? hide = BarIntent.ShownStep(zone, now, ref _leftAt, ref _outAt);
        if (hide != null) BeginHide(hide); else CheckOnTop("poll");
    }

    // ------------------------------------------------------------------ reveal and hide
    /// Also the way a pop-up brings a hidden bar back (BAR-406).
    internal void Reveal(string why)
    {
        if (FrameMode != "hover") return;
        bool wasHiding = _hiding, wasUp = _revealed && !_hiding;
        if (wasUp) return;
        _hiding = false; _leftAt = _outAt = -1;
        var g = BarGeometry.Compute();   // every reveal re-reads the geometry: a change while hidden is never missed
        if (!g.SameAs(_g)) ApplyGeometry(g, "reveal: the display changed while the bar was hidden");
        if (!wasHiding) PictureBeforeShow();   // BAR-030: one picture while the window is still hidden
        _revealed = true; _reveals++;
        WakePoll();   // a pop-up can bring the bar up while the poll waits: its hide rules need the poll
        Move(FrameNative.SWP_SHOWWINDOW);
        BarMotion.Go(true, RevealMs);   // before the pill moves: the banners lead it up
        Animate(true, fromHidden: !wasHiding);
        Host.Log.Line($"bar revealed ({why}){(wasHiding ? " mid-hide" : "")}: reveal {_reveals}, {(ReducedMotion ? "fades only" : "full motion")}");
        RaiseBar("reveal");
        ArmWatch();
        _live?.Reveal(_dark);
        Tick();   // BAR-025, BAR-417: seconds while up, repainted at once
        Revealed?.Invoke();
    }

    void BeginHide(string why)
    {
        if (!_revealed || _hiding) return;
        _hiding = true;
        Hiding?.Invoke(why);   // BAR-024: any open pop-up closes
        _live?.Hide();         // BAR-105: capture stops with the hide
        Host.Log.Line("bar hiding: " + why);
        Animate(false);
        BarMotion.Go(false, HideMs);   // after: they trail it down
        Tick();
    }

    void HideDone()
    {
        Win32.ShowWindow(_hwnd, FrameNative.SW_HIDE);
        _revealed = false; _hiding = false;
        DisarmWatch();
        ClearPicture();   // BAR-038: only after the exit has finished
        bool stuck = Win32.IsWindowVisible(_hwnd);
        Host.Log.Line("bar hidden: " + (stuck ? "STILL VISIBLE after SW_HIDE" : "window hidden, nothing renders"));
        // lane r13-bar-islands, BAR-189 (main.js parkBar -> bar.js chipData ~203; prototype apps-r3/mantle-bar ?bar=stuck): a
        // bar window that would not hide is ONE problem, "Bar may not hide", the More pip (ink-2, not warn) and the More
        // menu's first line. Nothing in native wrote ShellState.Bar.Ok, so the bar raises it itself; a hide that works clears it.
        if (stuck ? _chips.Fail("bar", Chips.StuckLabel, Chips.StuckReason) : _chips.Clear("bar")) RenderPip(force: true);
    }

    /// The compositor moves the island (BAR-017, BAR-020, BAR-029): the window sits at its rest place and never
    /// moves; Translation 36 -> 0 DIP and Scale .94 -> 1 on the spring over 560 ms, opacity over the first 40 %.
    /// Out: back to the down pose over 240 ms, accelerating. Every key frame starts from StartingValue, so a
    /// reversal turns round from wherever the island is (BAR-021). Reduced motion: a 120 ms fade only (BAR-032).
    /// From hidden the rise starts at the down pose, whatever the last hide left: a fade-only one leaves the island at rest.
    void Animate(bool up, bool fromHidden = false)
    {
        var v = _vis!; var c = v.Compositor;
        int seq = ++_animSeq;
        PoseGoes(up, fromHidden);   // the window's shape and its shadow (BarWindow.Shape.cs)
        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        var op = c.CreateScalarKeyFrameAnimation();
        if (ReducedMotion) {
            v.Properties.InsertVector3("Translation", Vector3.Zero); v.Scale = Vector3.One;
            op.Duration = TimeSpan.FromMilliseconds(FadeOnlyMs);
            op.InsertExpressionKeyFrame(0f, "this.StartingValue");
            op.InsertKeyFrame(1f, up ? 1f : 0f, c.CreateLinearEasingFunction());
            v.StartAnimation("Opacity", op);
        } else {
            if (up && fromHidden) Lower();
            var lin = c.CreateLinearEasingFunction();
            var tr = c.CreateVector3KeyFrameAnimation();
            var sc = c.CreateVector3KeyFrameAnimation();
            if (up) {
                tr.Duration = sc.Duration = TimeSpan.FromMilliseconds(RevealMs);
                op.Duration = TimeSpan.FromMilliseconds(RevealMs * FadeK);
                for (int i = 0; i < Spring.Length; i++) {
                    float t = i / (float)(Spring.Length - 1);
                    string k = Spring[i].ToString("0.#####", CultureInfo.InvariantCulture);
                    tr.InsertExpressionKeyFrame(t, $"this.StartingValue + (Vector3(0, 0, 0) - this.StartingValue) * {k}", lin);
                    sc.InsertExpressionKeyFrame(t, $"this.StartingValue + (Vector3(1, 1, 1) - this.StartingValue) * {k}", lin);
                }
                op.InsertExpressionKeyFrame(0f, "this.StartingValue");
                op.InsertKeyFrame(1f, 1f, c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f)));
            } else {
                var accel = c.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0f), new Vector2(0.8f, 0.15f));
                tr.Duration = sc.Duration = op.Duration = TimeSpan.FromMilliseconds(HideMs);
                tr.InsertExpressionKeyFrame(0f, "this.StartingValue");
                tr.InsertKeyFrame(1f, new Vector3(0, (float)DownY, 0), accel);
                sc.InsertExpressionKeyFrame(0f, "this.StartingValue");
                sc.InsertKeyFrame(1f, new Vector3((float)DownS, (float)DownS, 1), accel);
                op.InsertExpressionKeyFrame(0f, "this.StartingValue");
                op.InsertKeyFrame(1f, 0f, c.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(1f, 1f)));
            }
            v.StartAnimation("Translation", tr);
            v.StartAnimation("Scale", sc);
            v.StartAnimation("Opacity", op);
        }
        batch.End();
        batch.Completed += (_, _) => DispatcherQueue.PostUi("bar frame work", () => { if (seq == _animSeq) PoseArrived(); if (seq == _animSeq && !up && _hiding) HideDone(); });
    }

    /// The down pose, set before the first frame (hover mode only).
    void PoseDown()
    {
        if (BarGeometry.Islands) SetUpShape();   // BarWindow.Shape.cs
        // up and dock never move, so Root's composition visual is not touched there at all
        if (FrameMode != "hover") return;
        _vis = ElementCompositionPreview.GetElementVisual(Root);
        ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
        _vis.CenterPoint = new Vector3((float)(Root.Width / 2), (float)(BarGeometry.ShadowTop + BarGeometry.BarHNow), 0);
        if (!ReducedMotion) Lower();
        _vis.Opacity = 0;
    }

    void Lower() { _vis!.Properties.InsertVector3("Translation", new Vector3(0, (float)DownY, 0)); _vis.Scale = new Vector3((float)DownS, (float)DownS, 1); }

    /// BAR-417: one chained timer, on each second (+20 ms) while the bar is up, on the minute (+250 ms) while down.
    /// The islands clock has no seconds, so it keeps to the minute while up too: one wake a minute, not sixty.
    TimeSpan ClockInterval(DateTime now) => IsUp && !BarGeometry.Islands
        ? TimeSpan.FromMilliseconds(1000 - now.Millisecond + 20)
        : TimeSpan.FromMilliseconds((60 - now.Second) * 1000 - now.Millisecond + 250);

    // ------------------------------------------------------------------ the glass while up
    void PictureBeforeShow()
    {
        if (BarGeometry.Islands) return;   // the islands are frosted from the shared still (BarWindow.Islands.cs)
        var work = PrepareShot();
        byte[]? px = null; string err = "";
        try { px = work(); if (px == null) err = "the screen behind the bar could not be read"; }
        catch (Exception e) { err = "the picture failed: " + PlatformWords.Why(e); }
        ShowShot(px, err);
    }

    Func<byte[]?> PrepareShot()
    {
        var pill = _pillPx; var mon = _monitor; double sigma = Host.Data.EffectiveGlass.For(_dark).BlurPx * _scale;
        double maxSigma = Math.Max(Host.Data.EffectiveGlass.Dark.BlurPx, Host.Data.EffectiveGlass.Light.BlurPx) * _scale;
        double sat = Saturation(_dark);
        int strip = Backdrop.StripFor(_dark);
        _glassW = pill.Right - pill.Left; _glassH = pill.Bottom - pill.Top;
        if (Host.Args.NoBackdrop) return () => null;
        return () => {
            var shot = Backdrop.Grab(pill, mon, maxSigma);
            return shot == null ? null : Backdrop.Blurred(shot, pill, sigma, sat, strip);
        };
    }

    void ShowShot(byte[]? px, string err)
    {
        if (px == null) {
            Glass.Background = null;
            Tint.Background = (Brush)ThemeToken("LgPaneFillFallback");
            _backdropState = Host.Args.NoBackdrop ? "off (--no-backdrop)" : err;
            if (!Host.Args.NoBackdrop) {
                _chips.Fail("glass", "Glass not blurred", "Mantle did not get a picture of the screen behind the bar, so it cannot blur what is behind it and is showing a thicker tint instead: " + err, "warn");
                RenderPip();
            }
            return;
        }
        _glassBmp = Backdrop.ToBitmap(px, _glassW, _glassH, _glassBmp);
        GlassImage.ImageSource = _glassBmp;
        Glass.Background = GlassImage;
        Tint.Background = (Brush)ThemeToken("LgPaneFill");
        _backdropState = "captured";
        if (_chips.Clear("glass")) RenderPip(force: true);
    }

    /// BAR-035: no picture after a hide, the thicker fallback fill until the next reveal's picture.
    void ClearPicture()
    {
        GlassImage.ImageSource = null;
        Glass.Background = null;
        Tint.Background = (Brush)ThemeToken("LgPaneFillFallback");
    }

    // ------------------------------------------------------------------ the dock app bar (BAR-106..108)
    async Task DockBar(string why)
    {
        var g = BarGeometry.Compute();
        int size = (int)Math.Round(BarGeometry.BarHNow * g.Scale);
        var slot = new Win32.RECT { Left = g.Monitor.Left, Right = g.Monitor.Right, Top = g.Monitor.Bottom - size, Bottom = g.Monitor.Bottom };
        string how;
        if (_shell == null) how = "nothing reserved: the platform is not wired to the bar in this build, so maximised windows may sit under it";
        else {
            var (got, h) = await _shell.ReserveAsync(_hwnd, "bottom", size);
            how = h;
            if (got is Win32.RECT r) slot = r;
        }
        ApplyGeometry(g.InSlot(slot), "dock, " + why);
        Move(FrameNative.SWP_SHOWWINDOW);
        Host.Log.Line($"dock ({why}): {how}; work area {FrameNative.Rect(FrameNative.WorkArea())}");
        if (why == "start" && _shell != null) {
            // BAR-108: Explorer can stack a new app bar over a stale slot from a previous run; ask again once settled
            foreach (int ms in new[] { 300, 1500, 6000 }) {
                var t = DispatcherQueue.CreateTimer(); t.Interval = TimeSpan.FromMilliseconds(ms); t.IsRepeating = false;
                t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); _ = DockBar($"{ms} ms after start"); };
                t.Start();
            }
        }
    }

    // ------------------------------------------------------------------ display, DPI, wallpaper (BAR-088)
    IntPtr SubProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, IntPtr data)
    {
        HeardShellBack(msg);   // Explorer came back: TaskbarCreated (Tasks/BarWindow.ShellBack.cs, lane native-r7-strip-3)
        switch (msg) {
            case 0x02E0: {   // WM_DPICHANGED: WinUI's own handler first (its rasterization scale), then our geometry
                IntPtr res = FrameNative.DefSubclassProc(h, msg, wp, lp);
                long dpi = wp.ToInt64() & 0xFFFF;
                DispatcherQueue.PostUi("bar frame work", () => DisplayChanged($"WM_DPICHANGED {dpi}"));
                return res;
            }
            case 0x007E: {   // WM_DISPLAYCHANGE: resolution, a monitor added or removed, the primary switched
                long v = lp.ToInt64();
                DispatcherQueue.PostUi("bar frame work", () => DisplayChanged($"WM_DISPLAYCHANGE {v & 0xFFFF}x{(v >> 16) & 0xFFFF}"));
                break;
            }
            case 0x0218: {   // WM_POWERBROADCAST: the PC goes to sleep, or woke (Frame/BarWindow.Start.cs)
                long what = wp.ToInt64();
                DispatcherQueue.PostUi("bar frame work", () => PowerSaid(what));
                break;
            }
            case 0x001A:     // WM_SETTINGCHANGE SPI_SETDESKWALLPAPER: the dark still is cut again
                if (wp.ToInt64() == 0x0014) DispatcherQueue.PostUi("bar frame work", () => _live?.WallpaperChanged());
                if (wp.ToInt64() == 0x0014) Mantle.App.Shell.Glass.DesktopPublish.WallpaperChanged();   // lane r10-look: the desktop record follows
                break;
        }
        IntPtr done = FrameNative.DefSubclassProc(h, msg, wp, lp);
        ShapeHeard(msg);   // BarWindow.Shape.cs
        return done;
    }

    /// main.js displayBurst: the first change re-places at once, the rest of a burst become one "N changes: ..." re-place after
    /// 400 ms quiet (BAR-153).
    void DisplayChanged(string why)
    {
        _placeBurst ??= new Mantle.Core.Features.TopBar.TopBarBurst(Replace, (ms, settle) => { Timer(ref _burst, ms, settle); return new BurstOff(this); }, DisplayQuietMs);
        _placeBurst.Fire(why);
    }

    sealed partial class BurstOff(BarWindow bar) : IDisposable { public void Dispose() => bar._burst?.Stop(); }

    void Replace(string why)
    {
        if (FrameMode == "dock") { _ = DockBar(why); return; }
        var g = BarGeometry.Compute();
        if (g.SameAs(_g)) { Host.Log.Line($"bar placed ({why}): unchanged"); return; }
        ApplyGeometry(g, why);
        if (FrameMode == "up" || IsUp) { Move(); if (IsUp && FrameMode == "hover") PictureBeforeShowLater(); }
        ReanchorPopup(why);
        // hidden: the window is moved on the next reveal, which re-reads the geometry anyway
    }

    /// An open pop-up follows its button when the bar or a part of it moved (BAR-233): after the layout pass, so the
    /// button's place is the new one.
    void ReanchorPopup(string why)
    {
        if (Popups == null) return;
        DispatcherQueue.PostUi("bar pop-up re-anchor", DispatcherQueuePriority.Low, () => Popups?.Reanchor(why));
    }

    void PictureBeforeShowLater() { if (_live?.Running == true) return; PictureBeforeShow(); }

    // ------------------------------------------------------------------ staying on top (BAR-031)
    IntPtr Over()
    {
        IntPtr w = FrameNative.WindowFromPoint(PointOnBar());
        return w == IntPtr.Zero ? w : Win32.GetAncestor(w, 2 /* GA_ROOT */);
    }

    /// An ordinary window, which can lie over an always-on-top bar only when Windows' order is wrong. The bar's own pop-ups belong
    /// over it, whatever they are.
    bool Ordinary(IntPtr over) => over != IntPtr.Zero && !Mantle.App.Shell.Windowing.WindowKinds.IsTopmost(over) && Win32.GetWindow(over, 4 /* GW_OWNER */) != _hwnd;

    /// Is the window over the bar worth a raise? (Core's BarCover)
    bool WorthRaise(IntPtr over) => BarCover.Raise(FrameMode, Win32.ClassName(over), BarFront.Read,
        Mantle.App.Shell.Windowing.WindowKinds.IsTopmost(_hwnd), coverOnTop: !Ordinary(over));

    /// main.js raiseBar: HWND_TOPMOST only puts us IN the topmost band; prove we are first at the pill's centre. Windows can also
    /// have the bar marked always on top and leave it under ordinary windows. When asking twice does not end that, the mark is taken
    /// off and set again; the log says when that was needed.
    void RaiseBar(string why)
    {
        const uint f = FrameNative.SWP_NOMOVE | FrameNative.SWP_NOSIZE | FrameNative.SWP_NOACTIVATE;
        Mantle.App.Shell.Windowing.WindowKinds.KeepOnTop(_hwnd, "the bar");
        IntPtr over = Over();
        if (over != _hwnd) { Win32.SetWindowPos(_hwnd, FrameNative.HWND_TOPMOST, 0, 0, 0, 0, f); over = Over(); }
        bool again = over != _hwnd && !Host.Quiet && Ordinary(over) && Mantle.App.Shell.Windowing.WindowKinds.IsTopmost(_hwnd) && WorthRaise(over);
        if (again) {
            Win32.SetWindowPos(_hwnd, FrameNative.HWND_NOTOPMOST, 0, 0, 0, 0, f);
            Win32.SetWindowPos(_hwnd, FrameNative.HWND_TOPMOST, 0, 0, 0, 0, f);
            over = Over();
        }
        _raiseTimes.Add(Environment.TickCount64);
        string how = again ? ", after its always-on-top mark was taken off and set again" : "";
        if (over != _hwnd) Host.Log.Line($"bar raise ({why}): still covered by a {Win32.ClassName(over)} window{how}");
        else if (FrameMode != "hover" && (++_upRaises <= 5 || _upRaises % 100 == 0)) Host.Log.Line($"bar raise ({why}): the bar is on top again (time {_upRaises}){how}");
        if (again && !Mantle.App.Shell.Windowing.WindowKinds.IsTopmost(_hwnd)) EnterTopBand("after a raise");   // Windows took the mark and did not give it back: asked for again
    }
    int _upRaises;

    /// While up: something new over the pill is answered with a raise, at most 20 in 5 s so two always-on-top
    /// apps cannot fight forever (said once). What is worth a raise is Core's BarCover; a raise never takes the front.
    void CheckOnTop(string why)
    {
        if (!IsUp || (Host.Quiet && FrameMode != "hover")) return;   // a quiet window is click-through: Windows never names it at a point
        IntPtr over = Over();
        if (over == _hwnd || over == IntPtr.Zero) return;
        if (!WorthRaise(over)) return;
        long now = Environment.TickCount64;
        _raiseTimes.RemoveAll(t => now - t > 5000);
        if (_raiseTimes.Count >= 20) {
            if (!_gaveUp) {
                _gaveUp = true;
                Host.Log.Line($"bar raise: gave up after 20 raises in 5 s; a {Win32.ClassName(over)} window keeps covering the bar");
                SayWatch(false, $"the bar gave up after 20 raises in 5 s: a {Win32.ClassName(over)} window keeps covering it");
            }
            return;
        }
        if (_gaveUp && _hookTray != IntPtr.Zero) SayWatch(true, WatchOk);   // a raise works again after a give-up
        _gaveUp = false;
        RaiseBar($"{why}: covered by a {Win32.ClassName(over)} window");
    }

    /// Armed only while up (hidden = no hooks; up for good in the up and dock modes): a window shown or brought to the
    /// front, and the Windows taskbar's own thread, trigger a CheckOnTop.
    void ArmWatch()
    {
        if (_hookShow != IntPtr.Zero) return;
        _hookProc ??= OnWinEvent;
        const uint OutOfContextSkipOwn = 0x0 | 0x2;
        _hookShow = Win32.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, _hookProc, 0, 0, OutOfContextSkipOwn);   // EVENT_OBJECT_SHOW
        _hookFg = Win32.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _hookProc, 0, 0, OutOfContextSkipOwn);     // EVENT_SYSTEM_FOREGROUND
        IntPtr tray = FrameNative.FindWindowW("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) {
            uint tid = Win32.GetWindowThreadProcessId(tray, out uint tpid);
            _hookTray = Win32.SetWinEventHook(0x8002, 0x800B, IntPtr.Zero, _hookProc, tpid, tid, OutOfContextSkipOwn);
        }
        // the "taskbar watch" piece (main.js armTrayWatch). Only from here, the start and a give-up, never from DisarmWatch,
        // which runs on every hover hide (a report there would make the strip flicker)
        if (tray == IntPtr.Zero) SayWatch(false, "the Windows taskbar window (Shell_TrayWnd) was not found, so the bar cannot follow it");
        else if (_hookTray == IntPtr.Zero) SayWatch(false, "Windows refused the hook on the taskbar's own thread (SetWinEventHook returned 0)");
        else if (_hookShow == IntPtr.Zero || _hookFg == IntPtr.Zero)
            SayWatch(false, $"Windows refused the {(_hookShow == IntPtr.Zero ? "window-shown" : "foreground")} hook (SetWinEventHook returned 0)");
        else SayWatch(true, WatchOk);
    }

    const string WatchOk = "the bar is kept above the Windows taskbar";
    const string WatchHover = "the bar is hidden at rest; it watches the Windows taskbar each time it shows";
    const string WatchQuiet = "this run shows nothing on the screen, so there is no bar to keep above the Windows taskbar";
    Action<string, bool, string>? _stateReport;
    (bool Ok, string Why)? _watchSaid;

    /// The App's road to the "taskbar watch" ShellState piece (posted to the host thread there); the answer so far is said
    /// at once, so an arm before the App wired it is not lost.
    public Action<string, bool, string>? StateReport
    {
        get => _stateReport;
        set { _stateReport = value; if (_watchSaid is { } w) value?.Invoke(Mantle.Core.State.StatePieces.TaskbarWatch, w.Ok, w.Why); }
    }

    /// Only a changed answer is reported.
    void SayWatch(bool ok, string why)
    {
        if (_watchSaid is { } w && w.Ok == ok && w.Why == why) return;
        _watchSaid = (ok, why);
        _stateReport?.Invoke(Mantle.Core.State.StatePieces.TaskbarWatch, ok, why);
    }

    void DisarmWatch()
    {
        foreach (var h in new[] { _hookShow, _hookFg, _hookTray }) if (h != IntPtr.Zero) Win32.UnhookWinEvent(h);
        _hookShow = _hookFg = _hookTray = IntPtr.Zero;
    }

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || !IsUp) return;
        bool trayHook = hook == _hookTray;
        // the taskbar raising itself is told as a new order of the desktop's windows (EVENT_OBJECT_REORDER from its thread,
        // about the desktop's client area, so not idObject 0); every other event counts only about a window itself. Raised by
        // another program it is told from that one's thread and not heard here: the clock's next beat finds it (Tick)
        if (idObject != 0 && !(trayHook && ev == 0x8004)) return;
        if (!trayHook && Win32.GetAncestor(hwnd, 2) != hwnd) return;
        string src = trayHook ? "the Windows taskbar showed, moved or came up" : ev == 3 ? "a window came to the front" : "a window was shown";
        DispatcherQueue.PostUi("bar frame work", DispatcherQueuePriority.Low, () => CheckOnTop("watch: " + src));
    }
}
