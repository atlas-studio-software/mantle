using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.App.Surfaces.Desktop;
using Mantle.Core.Commands;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Screenshot;

// The frozen capture overlay (Win+Shift+S, PrintScreen): one window per monitor showing that monitor's frozen picture, on which
// the person picks an area, a window or a screen. Core's ScreenshotFeature owns the capture; this surface draws it, says when it
// is painted, proves it is in front, and hands a finished pick back. It never touches a file but to read a frame, and it never
// logs more than sizes, times and window classes (SHOT-414).
//
// At rest there is nothing: no timer, no hook, no picture. How the windows wait is Park below (measured).
[Mantle.App.Shell.Surface("screenshot", AtStart = true)]
internal sealed partial class ShotOverlaySurface : Mantle.App.Shell.ISurface, IShotOverlayHost
{
    /// How the windows wait between two captures. Hidden: made at start, hidden with SW_HIDE. Cloaked: made at start, shown but
    /// cloaked. Fresh: made for each capture, closed after it. Measured on a cloud runner (one 1920x1080 screen, five captures
    /// each, chord to proven in front): hidden 62-104 ms, cloaked 70-307 ms, fresh 58-100 ms; at rest the whole app used 0.3 %
    /// of a core with hidden or cloaked windows and 0.8-0.9 % with fresh ones, and 145 / 153 / 152 MB. So: hidden.
    enum Parking { Hidden, Cloaked, Fresh }

    const int VerifyMs = 800, VerifyShellMs = 1000, VerifyBusyMs = 3000, AgainMs = 300, StepMs = 15, DrawnMs = 250, StuckMs = 500, AskMs = 50, SayMs = 60;

    readonly List<IDisposable> _subs = [];
    readonly List<ShotOverlayWindow> _wins = [];
    ISurfaceContext _ctx = null!;
    Parking _park = Parking.Hidden;
    ShellWatch? _watch;
    DispatcherQueueTimer? _rebuild;
    readonly ShotRefit _refit = new();
    bool _dark = true, _noPicture, _noText, _gone, _asked, _telling, _tellAgain;
    bool _takesKeys = true;                                      // a --test run never takes the keyboard, but in the one test about it
    Task<Native.Focus.Asked>? _front;                            // the one question to Windows for the front that is still open
    string? _broken;

    // ---- one capture ----
    ShotFrame? _f;
    string _mode = Shot.Rect;
    string? _warning;
    ShotRecordState _record = new(false, false, null);
    OcrForPage? _ocr;
    bool _verified, _hadKeys, _retaken, _cancelled, _picked;
    int _turn;
    long _shownAt;

    public bool Shown => _wins.Exists(w => w.Up);

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        if (ctx.Test) _park = Environment.GetEnvironmentVariable("MANTLE_SHOT_TEST_PARK") switch { "fresh" => Parking.Fresh, "cloaked" => Parking.Cloaked, _ => _park };
        _takesKeys = !ctx.Test || !Host.Quiet && Environment.GetEnvironmentVariable("MANTLE_SHOT_TEST_KEYS") == "1";
        _noPicture = ctx.Test && Environment.GetEnvironmentVariable("MANTLE_SHOT_TEST_NOPICTURE") == "1";
        _noText = ctx.Test && Environment.GetEnvironmentVariable("MANTLE_SHOT_TEST_NOTEXT") == "1";
        _subs.Add(ctx.On<ThemePayload>("theme", t => {
            if (_dark == (t.View.Theme == "dark")) return;
            _dark = !_dark;
            foreach (var w in _wins) w.Theme(_dark);
        }));
        _subs.Add(ctx.On<ShotRecordState>(Shot.RecordEvent, Recorder));
        _subs.Add(ctx.On<OcrForPage>(Shot.OcrEvent, Ocr));
        _subs.Add(ctx.On<ShotFrame>(Shot.FrameEvent, Frame));
        _subs.Add(ctx.On<ShotReveal>(Shot.RevealEvent, r => { if (Current(r.Seq)) _ = RevealAsync(_f!, r.Why); }));
        _subs.Add(ctx.On<ShotEnd>(Shot.EndEvent, e => {
            if (Current(e.Seq)) Down(e.Why, e.GiveBack);
            if (e.Why == Shot.Recording) _ = SayGoneAsync(e.Seq);
        }));
        ShotCardWindow.Changed += CardChanged;
        if (_park == Parking.Fresh) Listen();
        else ctx.Dispatcher.PostUi("the capture overlay's windows", DispatcherQueuePriority.Low, () => {
            // After everything a person can see at start: nobody presses the chord in the first second.
            if (_gone) return;
            Reconcile(ShotScreens.Places(ShotNative.Monitors()));
            Watch();
            Listen();
        });
    }

    void Listen() => _subs.Add(_ctx.On<ShotNeedSurface>(Shot.StateEvent, s => { if (!s.Surface) { _asked = true; _ = TellAsync(); } }));

    bool Current(int seq) => _f?.Seq == seq;
    bool Is(ShotFrame f) => !_gone && ReferenceEquals(_f, f);

    // ---- the windows ----

    /// One window per rect, _wins[i] for rects[i]; a window keeps the screen it is on (ShotScreens.Fit). False: Windows would
    /// not give them, and _broken says why.
    bool Reconcile(IReadOnlyList<PxRect> rects)
    {
        bool changed = false;
        try
        {
            // one that something outside closed is made again, not written off until the next start
            foreach (var w in _wins.Where(w => !w.There).ToList()) { _wins.Remove(w); w.Close(); changed = true; }
            var fit = ShotScreens.Fit(_wins.Select(w => w.Rect).ToList(), rects);
            var have = _wins.ToList();
            foreach (int i in fit.Close) { _wins.Remove(have[i]); have[i].Close(); changed = true; }
            var next = fit.Window.Select(i => i < 0 ? null : have[i]).ToList();
            for (int s = 0; s < next.Count; s++)
            {
                if (next[s] != null) continue;
                int number = 1;
                while (_wins.Exists(w => w.Number == number)) number++;
                var w = next[s] = new ShotOverlayWindow(this, number, _dark, _ctx.Log.Line);
                _wins.Add(w);                                    // at once: CloseAll finds it if the next one fails
                changed = true;
                if (_f != null || _park == Parking.Fresh) continue;
                w.ShowCloaked(rects[s]);                         // laid out and composed once now, so the first capture is as fast as the next
                if (_park == Parking.Hidden) w.Park(false);
            }
            _wins.Clear();
            _wins.AddRange(next!);
            _broken = null;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            _broken = $"the capture overlay could not make its window ({PlatformWords.Why(e)})";
            _ctx.Log.Line(_broken);
            CloseAll();
            changed = true;
        }
        if (changed && _asked && _park != Parking.Fresh) _ = TellAsync();
        return _broken == null;
    }

    void CloseAll() { foreach (var w in _wins) w.Close(); _wins.Clear(); }

    /// The feature leaves these windows out of the ones a person can pick.
    async Task TellAsync()
    {
        if (_telling) { _tellAgain = true; return; }
        _telling = true;
        do
        {
            _tellAgain = false;
            var windows = new JsonArray();
            foreach (var w in _wins) windows.Add((JsonNode?)w.Hwnd.ToInt64().ToString());
            foreach (var h in new[] { ShotCardWindow.Hwnd, ShotCardWindow.Shadow })
                if (h != IntPtr.Zero) windows.Add((JsonNode?)h.ToInt64().ToString());
            var args = new JsonObject { ["ok"] = _broken == null, ["windows"] = windows };
            if (_broken != null) args["why"] = _broken;
            await CallAsync(Shot.SurfaceCmd, args);
        } while (_tellAgain && !_gone);
        _telling = false;
    }

    void CardChanged() => _ctx.Dispatcher.PostUi("the screenshot card's window changed", () => { if (!_gone && _asked) _ = TellAsync(); });

    void Watch()
    {
        var q = _ctx.Dispatcher;
        _watch = new ShellWatch(why => q.TryEnqueue(() => DisplayChanged(why)), _ => { }, _ctx.Log.Line);
        if (_watch.Start() is { } err) _ctx.Log.Line($"display changes go unheard ({err}): the overlay's windows are fitted at the next capture instead");
    }

    /// A screen came, went or changed size. Never under an open capture: its frame is of the old screens (ShotRefit).
    void DisplayChanged(string why)
    {
        if (_gone) return;
        if (_rebuild == null)
        {
            _rebuild = _ctx.Dispatcher.CreateTimer();
            _rebuild.Interval = TimeSpan.FromMilliseconds(ShotRefit.QuietMs);
            _rebuild.IsRepeating = false;
            _rebuild.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; if (!_gone && _refit.Due(captureOpen: _f != null)) Refit(); };
        }
        _refit.Changed();
        _rebuild.Stop(); _rebuild.Start();
        _ctx.Log.Line($"the screens changed ({why})" + (_f == null ? "" : ": the open capture keeps its own, the windows follow after it"));
    }

    void Refit()
    {
        if (_park == Parking.Fresh) return;                      // made for each capture: there is nothing to fit
        var now = ShotScreens.Places(ShotNative.Monitors());
        if (!Reconcile(now)) return;
        for (int i = 0; i < now.Count; i++)
        {
            if (_wins[i].Rect == now[i]) continue;
            _wins[i].ShowCloaked(now[i]);
            _wins[i].Park(_park == Parking.Cloaked);
        }
        _ctx.Log.Line($"the capture overlay is ready for {now.Count} screen(s): {string.Join(", ", now.Select(r => $"{r.W}x{r.H}"))}");
    }

    // ---- a capture ----

    void Frame(ShotFrame f)
    {
        long t0 = Stopwatch.GetTimestamp();
        if (_f != null) Down("a newer capture started", 0);
        // The pictures first: they are read off this thread, all at once, while the windows are placed.
        var reads = f.Monitors.Select(m => m is { Problem: null, Path: { } p } ? ShotPicture.ReadAsync(_noPicture ? p + ".gone" : p, m.Offset, m.Rect.W, m.Rect.H) : null).ToArray();
        if (_noText) f = f with { Ocr = NoText };
        _f = f; _mode = f.Mode; _warning = null; _record = f.Record; _ocr = f.Ocr;
        _verified = _hadKeys = _retaken = _cancelled = _picked = false;
        if (_mode == Shot.Text && !f.Ocr.Available) { _mode = Shot.Rect; _warning = ShotHudWords.NoText(f.Ocr.Why); }

        try
        {
            if (!Reconcile(f.Monitors.Select(m => m.Rect).ToArray())) throw new SaidException(_broken);
            var hud = Hud();
            var at = ShotNative.Cursor() ?? (f.CursorX, f.CursorY);
            for (int i = 0; i < f.Monitors.Count; i++) _wins[i].Begin(f, f.Monitors[i], hud, at);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            foreach (var r in reads) if (r != null) _ = DropAsync(r);
            _broken ??= $"the capture overlay could not be placed ({PlatformWords.Why(e)})";
            _ctx.Log.Line($"#{f.Seq}: {_broken}");
            _ = TellAsync();                                    // ends the capture, and the feature opens Windows' own tool next time
            Down("it could not be drawn", 0);
            CloseAll();
            return;
        }
        double placed = Since(t0);
        for (int i = 0; i < f.Monitors.Count; i++) _ = PaintAsync(f, f.Monitors[i], _wins[i], reads[i], t0, placed);
    }

    static async Task DropAsync(Task<ShotPicture> read) { try { (await read).Dispose(); } catch (Exception) { } }   // nobody will look at it

    static double Since(long t0) => Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

    /// Reads, paints, and only when it is painted says so: the feature never shows an empty overlay.
    async Task PaintAsync(ShotFrame f, ShotMonitor m, ShotOverlayWindow w, Task<ShotPicture>? read, long t0, double placed)
    {
        string? problem = null;
        double readMs = 0;
        if (read == null) { problem = m.Problem ?? "Mantle has no picture of this screen"; w.Fail(problem); }
        else
        {
            try
            {
                using var pic = await read;
                if (!Is(f)) return;
                readMs = pic.ReadMs;
                w.Paint(pic);
            }
            catch (Exception e)
            {
                if (!Is(f)) return;
                // Its own reason is said as it is; never the message of a file error, which carries the path.
                string? own = (e as ShotFrameException)?.Message;
                problem = own ?? $"the frozen frame of this screen could not be decoded ({PlatformWords.Why(e)})";
                w.Fail(ShotWords.Unusable(own));
            }
        }
        double painted = Since(t0);
        await DrawnAsync(w);
        if (!Is(f)) return;
        w.Ready = true;
        double ms = Since(t0);
        _ctx.Log.Line($"#{f.Seq}: screen {w.Number} {m.Rect.W}x{m.Rect.H} at {w.Scale * 100:0} %: placed {placed:0} ms, read {readMs:0} ms, painted {painted:0} ms, drawn {ms:0} ms after the frame"
            + (problem == null ? "" : "; no picture: " + (m.Problem == null ? problem : "the capture has none")));
        var args = new JsonObject { ["seq"] = f.Seq, ["monitor"] = m.Index, ["ms"] = problem == null ? Math.Round(ms) : 0 };
        if (problem != null) args["problem"] = problem;
        await CallAsync(Shot.ReadyCmd, args);
    }

    /// Two frames of the UI thread (the one that lays out and draws the picture, and the one after it), then the compositor's
    /// word that it has handed them over, then DWM's that it has shown them. Two frames alone let the page's plain dark
    /// background through now and then. One deadline for all of it: a late picture never keeps the capture waiting.
    async Task DrawnAsync(ShotOverlayWindow w)
    {
        var late = Task.Delay(DrawnMs);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int n = 0;
        void Tick(object? s, object e) { if (++n >= 2) done.TrySetResult(); }
        CompositionTarget.Rendering += Tick;
        try { await Task.WhenAny(done.Task, late); }
        finally { CompositionTarget.Rendering -= Tick; }
        if (late.IsCompleted) return;
        try
        {
            var commit = w.Compositor.RequestCommitAsync().AsTask();
            if (await Task.WhenAny(commit, late) != commit)
            {
                _ = commit.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);   // nobody waits for it any more
                return;
            }
            await commit;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line($"screen {w.Number}: the compositor did not say when its picture was handed over ({PlatformWords.Why(e)}); it counts as done");
        }
        await Task.WhenAny(Task.Run(ShotNative.Flush), late);
    }

    // ---- in front ----

    async Task RevealAsync(ShotFrame f, string why)
    {
        int turn = ++_turn;
        long t0 = Stopwatch.GetTimestamp();
        var up = _wins.Where(w => w is { Ready: true, Monitor: not null }).ToList();
        var cur = ShotNative.Cursor();
        var main = up.Find(w => cur is { } c && w.Rect.Holds(c.X, c.Y)) ?? up.FirstOrDefault();
        if (main == null) { await ShownAsync(f, false, t0, "no screen had its picture ready", IntPtr.Zero); return; }

        if (cur is { } at) foreach (var w in up) w.Point(at.X, at.Y);
        double pointed = Since(t0);
        foreach (var w in up) w.Raise();
        double raised = Since(t0);
        var ask = Keys(f, main);
        double held = Since(t0);                                // what this took of the UI thread
        if (ask != null) await Task.WhenAny(ask, Task.Delay(AskMs));   // an app that answers at once is asked and looked at in one go
        if (!Is(f) || turn != _turn) return;
        bool again = false;
        string? bad;
        IntPtr front;
        while (true)
        {
            await Task.Run(ShotNative.Flush);
            if (!Is(f) || turn != _turn) return;
            (bad, front) = Check(up);
            double ms = Since(t0);
            if (bad == null) break;
            bool shell = front != IntPtr.Zero && ShotWords.ShellHost(ShotNative.ExeOf(front), ShotNative.ClassOf(front)) is { Snip: false };
            // an app that is still being waited for gets longer: the front is ours as soon as it answers
            if (ms > (ask is { IsCompleted: false } ? VerifyBusyMs : shell ? VerifyShellMs : VerifyMs)) break;
            if (!again && ms > AgainMs) { again = true; foreach (var w in up) w.Raise(); ask = Keys(f, main) ?? ask; }
            await Task.Delay(StepMs);
            if (!Is(f) || turn != _turn) return;
        }
        if (bad == null) { _verified = true; _shownAt = Stopwatch.GetTimestamp(); }
        if (Since(t0) is var all && all > SayMs)
            _ctx.Log.Line($"#{f.Seq}: came up in {all:0} ms: pointer {pointed:0}, windows shown {raised - pointed:0}, page {held - raised:0} (the UI thread was held {held:0} ms); the front, beside it: "
                + (ask == null ? "not asked for" : ask.IsCompletedSuccessfully ? $"{ask.Result.How}, plain call {ask.Result.PlainMs:0}, sharing the input {ask.Result.SharedMs:0}" : "the window that had it has not answered yet"));
        await ShownAsync(f, bad == null, t0, bad, front);
    }

    /// Gives the keyboard to one overlay, unless one of them has it already.
    Task<Native.Focus.Asked>? Keys(ShotFrame f, ShotOverlayWindow main)
    {
        if (_takesKeys && Mine(Native.Win32.GetForegroundWindow())) return null;
        main.TakeKeyboard();
        return _takesKeys ? Front(f, main) : null;
    }

    /// Asks Windows for the front on a thread that is not this one: it can wait for the app that has it (Focus.Ask), and a
    /// full-screen game that was leaving the screen held Mantle's one UI thread for half a second here. One question at a time: a
    /// second one would wait for the same app.
    Task<Native.Focus.Asked> Front(ShotFrame f, ShotOverlayWindow w)
    {
        if (_front is { IsCompleted: false } open) return open;
        IntPtr h = w.Hwnd;
        var ask = _front = Task.Run(() => Is(f) ? Native.Focus.Ask(h, () => Is(f)) : new("no longer wanted", IntPtr.Zero, 0, 0));
        _ = FrontCameAsync(f, w, ask);
        return ask;
    }

    async Task FrontCameAsync(ShotFrame f, ShotOverlayWindow w, Task<Native.Focus.Asked> ask)
    {
        var got = await ask;
        if (_gone) return;
        if (w.Up && _f != null)
        {
            if (!Mine(Native.Win32.GetForegroundWindow())) return;
            w.TakeKeyboard();
            Shell.Windowing.KeysHome.Raised(w.Hwnd);
        }
        // It ended while the app in front was still being waited for: a put-away window must not keep the keys.
        else if (_f == null && got.Before != IntPtr.Zero && Mine(Native.Win32.GetForegroundWindow()))
            _ctx.Log.Line($"#{f.Seq}: the front came after the capture had ended: " + (Native.Win32.SetForegroundWindow(got.Before) ? "handed back" : "Windows refused to hand it back"));
    }

    bool Mine(IntPtr h) => _wins.Exists(w => w.Hwnd == h);

    /// Is it really there, to a person's eye? Null, or what is wrong and the window that is in the way.
    (string? Why, IntPtr Front) Check(List<ShotOverlayWindow> up)
    {
        foreach (var w in up)
        {
            var want = w.Monitor!.Rect;
            string s = up.Count > 1 ? $"the overlay on screen {w.Number}" : "the overlay";
            if (ShotNative.RectOf(w.Hwnd) is not { } r) return ($"{s} has no window any more", IntPtr.Zero);
            if (r != want) return ($"{s} is {r.W}x{r.H} at {r.X},{r.Y}, not {want.W}x{want.H} at {want.X},{want.Y}", IntPtr.Zero);
            if (!Native.Win32.IsWindowVisible(w.Hwnd) || Shell.Windowing.WindowKinds.IsCloaked(w.Hwnd)) return ($"{s} is not visible", IntPtr.Zero);
            if (!ShotNative.Topmost(w.Hwnd)) return ($"{s} is not on top of the other windows", IntPtr.Zero);
            if (Host.Quiet) continue;                           // a --test window lets every point through
            var at = ShotNative.At(want.X + want.W / 2, want.Y + want.H / 2);
            if (at != w.Hwnd) return ($"another window is over the middle of {s} ({ShotNative.Name(at)})", at);
        }
        if (!_takesKeys) return (null, IntPtr.Zero);
        var fg = Native.Win32.GetForegroundWindow();
        return Mine(fg) ? (null, IntPtr.Zero) : ($"the keyboard is still with another window ({ShotNative.Name(fg)})", fg);
    }

    async Task ShownAsync(ShotFrame f, bool ok, long t0, string? why, IntPtr front)
    {
        var args = new JsonObject { ["seq"] = f.Seq, ["ok"] = ok, ["ms"] = Math.Round(Since(t0)) };
        if (!ok) { args["why"] = why; Who(args, front); }
        await CallAsync(Shot.ShownCmd, args);
    }

    static void Who(JsonObject args, IntPtr h)
    {
        if (h == IntPtr.Zero) return;
        if (ShotNative.ExeOf(h) is { } exe) args["exe"] = exe;
        args["cls"] = ShotNative.ClassOf(h);
    }

    public void Focused(ShotOverlayWindow w, bool on)
    {
        if (_f is not { } f) return;
        if (on) _hadKeys = true;
        else if (_hadKeys && _verified && _takesKeys) _ = LostAsync(f);
    }

    /// The keyboard left. Within the first moments that is usually a late window of someone else's: take it back once. After
    /// that the person moved on, and an overlay nobody can type to must not stay over their screens.
    async Task LostAsync(ShotFrame f)
    {
        await Task.Delay(60);                                   // from one overlay to the other there is a moment with neither
        if (!Is(f) || !_verified || _cancelled) return;
        var fg = Native.Win32.GetForegroundWindow();
        if (Mine(fg)) return;
        string cls = ShotNative.ClassOf(fg);
        string? exe = ShotNative.ExeOf(fg);
        if (!_retaken && Since(_shownAt) < ShotWords.EarlyBlurMs && ShotWords.ShellHost(exe, cls) == null)
        {
            _retaken = true;
            _ctx.Log.Line($"#{f.Seq}: another window ({ShotNative.Name(fg)}) took the keyboard {Since(_shownAt):0} ms after the overlay came up: taking it back once");
            if ((_wins.Find(x => x.Up && ShotNative.Cursor() is { } c && x.Rect.Holds(c.X, c.Y)) ?? _wins.Find(x => x.Up)) is { } back) Keys(f, back);
            await Task.Delay(60);
            if (!Is(f) || Mine(Native.Win32.GetForegroundWindow())) return;
        }
        var args = new JsonObject { ["seq"] = f.Seq, ["why"] = $"the overlay lost the keyboard to another window ({ShotNative.Name(fg)})", ["lost"] = true };
        Who(args, fg);
        await CancelAsync(f, args);
    }

    // ---- the end ----

    void Down(string why, long giveBack)
    {
        var fg = Native.Win32.GetForegroundWindow();
        // While the overlay is still the foreground window Mantle may hand the keyboard on; once it is hidden Windows picks.
        int seq = _f?.Seq ?? 0;
        if (giveBack != 0 && _takesKeys && Mine(fg))
        {
            var had = new IntPtr(giveBack);
            var (to, no) = ShotWords.GiveBack(giveBack, Native.Win32.IsWindow(had), Native.Win32.IsWindowVisible(had), Native.Win32.IsCloaked(had));
            if (to != 0 && !Native.Win32.SetForegroundWindow(new IntPtr(to))) no = "Windows refused";
            if (no != null) _ctx.Log.Line($"#{seq}: the keyboard was not handed back ({no}): Windows picks the next window");
        }
        _f = null; _turn++; _verified = false; _warning = null;
        foreach (var w in _wins) if (w.Monitor != null) w.Park(_park == Parking.Cloaked);
        if (_park == Parking.Fresh) CloseAll();
        if (_refit.Closed() && _rebuild != null) { _rebuild.Stop(); _rebuild.Start(); }   // the screens changed while it was open
        _ctx.Log.Line($"#{seq}: put away ({(why.Length > 80 ? why[..80] : why)})");
    }

    /// The recording starts on this word: hidden, and one screen drawn without it.
    async Task SayGoneAsync(int seq)
    {
        await Task.Run(ShotNative.Flush);
        await CallAsync(Shot.GoneCmd, new JsonObject { ["seq"] = seq });
    }

    public void Cancelled(string why)
    {
        if (_f is { } f) _ = CancelAsync(f, new JsonObject { ["seq"] = f.Seq, ["why"] = why });
    }

    async Task CancelAsync(ShotFrame f, JsonObject args)
    {
        if (_cancelled) return;
        _cancelled = true;
        await StuckAsync(f, CallAsync(Shot.CancelCmd, args), "cancelled");
    }

    /// The feature ends a capture (EndEvent). If it does not, the overlay still goes: nothing may stay over a person's screens.
    async Task StuckAsync(ShotFrame f, Task call, string what)
    {
        await Task.WhenAny(call, Task.Delay(StuckMs));
        for (int i = 0; i < 5 && Is(f); i++) await Task.Delay(StuckMs / 5);
        if (Is(f)) Down($"{what}, and the screenshot feature did not end it within {StuckMs} ms: ended here", 0);
    }

    public void Picked(ShotOverlayWindow w, PickResult r) => _ = PickedAsync(w, r);

    async Task PickedAsync(ShotOverlayWindow w, PickResult r)
    {
        if (_f is not { } f || w.Monitor is not { } m || _picked || _cancelled) return;
        _picked = true;
        bool record = Recording && _mode != Shot.Text;
        var args = new JsonObject {
            ["seq"] = f.Seq, ["grab"] = f.Grab, ["monitor"] = m.Index, ["mode"] = _mode, ["via"] = r.Via, ["kind"] = r.Kind,
            ["x"] = r.Rect.X, ["y"] = r.Rect.Y, ["w"] = r.Rect.W, ["h"] = r.Rect.H,
        };
        if (record) { args["record"] = true; if (r.Hwnd != 0) args["hwnd"] = r.Hwnd; }
        var res = await _ctx.CallAsync(Name(Shot.CommitCmd), args);
        if (!Is(f) || _cancelled) return;                       // it was taken: the end came with it
        if (res.Ok) { await StuckAsync(f, Task.CompletedTask, "taken"); return; }
        _ctx.Log.Line($"#{f.Seq}: the pick was refused, a new one can be made");
        _picked = false;
        foreach (var x in _wins) x.Again(f, Shot.Pick(_mode));
        Warn("That could not be captured: " + (res.Error ?? "no reason was given"));
    }

    // ---- the mode, Record and the hint: one state for every screen ----

    bool Recording => _record is { On: true, Available: true };

    ShotHudState Hud() => new(_mode, Recording, _record.Available, _record.Why, _ocr?.Available == true, _ocr == null ? ShotHudWords.OcrUnknown : _ocr.Why, _warning);

    void ShowHud() { if (_f == null) return; var s = Hud(); foreach (var w in _wins) if (w.Monitor != null) w.Hud(s); }

    void Warn(string? why) { _warning = why; ShowHud(); }

    void SetMode(string mode)
    {
        _mode = mode;
        foreach (var w in _wins) w.SetMode(Shot.Pick(mode));
    }

    public void Pressed(ShotOverlayWindow w, string mode)
    {
        if (_f == null || _picked || _cancelled) return;
        if (mode == Shot.Text)
        {
            if (Recording) { Warn(ShotHudWords.TextNoRecord); return; }
            if (_ocr?.Available != true) { Warn(ShotHudWords.NoText(_ocr == null ? ShotHudWords.OcrUnknown : _ocr.Why)); return; }
        }
        bool changed = mode != _mode;
        SetMode(mode);
        Warn(null);
        if (changed) _ = CallAsync(Shot.ModeCmd, new JsonObject { ["mode"] = mode });
    }

    public void PressedRecord() => _ = RecordAsync();

    async Task RecordAsync()
    {
        if (_f is not { } f || _picked || _cancelled) return;
        if (!_record.Available) { Warn(ShotHudWords.NoRecord(_record.Why)); return; }
        bool on = !_record.On;
        _warning = null;
        Recorder(_record with { On = on });
        if (on && _mode != f.Mode) _ = CallAsync(Shot.ModeCmd, new JsonObject { ["mode"] = _mode });
        var r = await _ctx.CallAsync(Name(Shot.RecordCmd), new JsonObject { ["on"] = on });
        if (r.Ok || !Is(f)) return;
        Recorder(_record with { On = !on });
        Warn(ShotHudWords.NoRecord(r.Error));
    }

    void Recorder(ShotRecordState r)
    {
        _record = r;
        if (Recording && _mode == Shot.Text) SetMode(Shot.Rect);     // Copy text is for screenshots
        ShowHud();
    }

    static readonly OcrForPage NoText = new(false, "Windows has no text reader for this language", null);   // --test only

    void Ocr(OcrForPage o)
    {
        if (_noText) o = NoText;
        bool was = _ocr?.Available == true;
        string? no = was ? null : ShotHudWords.NoText(_ocr == null ? ShotHudWords.OcrUnknown : _ocr.Why);
        _ocr = o;
        if (_f == null) return;
        if (o.Available) { if (_warning != null && _warning == no) _warning = null; }
        else if (_mode == Shot.Text) { SetMode(Shot.Rect); _warning = ShotHudWords.NoText(o.Why); }
        ShowHud();
    }

    public void PointerCame(ShotOverlayWindow w) { foreach (var x in _wins) if (x != w) x.Leave(); }

    // ---- the host's side ----

    static string Name(string cmd) => Shot.Feature + "." + cmd;

    async Task CallAsync(string cmd, JsonObject args)
    {
        var r = await _ctx.CallAsync(Name(cmd), args);
        // "Not open" after an end is a race, not a fault; anything else is said.
        if (!r.Ok && !_gone && r.Error != ShotWords.NotOpen) _ctx.Log.Line($"{Name(cmd)}: {OcrWords.NoPaths(r.Error ?? "no reason was given")}");
    }

    /// Open a capture (nothing to show before there is a frozen picture).
    public void Show(string why) => _ = CallAsync(Shot.StartCmd, []);

    public void Hide(string why) => Cancelled(why);

    public void Destroy(string why)
    {
        if (_gone) return;
        if (_f != null) Down(why, 0);
        _gone = true;
        ShotCardWindow.Changed -= CardChanged;
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        _rebuild?.Stop();
        _watch?.Dispose(); _watch = null;
        CloseAll();
        _ctx.Log.Line($"closed ({why})");
    }
}
