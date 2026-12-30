using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.Core.Features.Desktop;
using Mantle.Core.State;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Desktop;

// THE LAYER FOLLOWS THE DISPLAY AND OUTLIVES EXPLORER (lane native-r7-desktop-3; main.js desktopGone, scheduleDesktopAttach,
// remakeDesktop, desktopGiveUp, shellRestarted; lib/display-fit.js makeDesktopFit).
//
// - A display change (DESK-016): the first of a burst sizes the layer to the main display at once, the rest become one
//   more after 400 ms of quiet; through the sidecar's desktop {fit:true} (physical px, mapped into the window it is a child
//   of), never while it is held hidden on its way under the icons (sized as soon as it is there), never in --test (an
//   ordinary small window). Then its content is checked against the display at the display's scale. A layer inside the
//   desktop that is at another scale than the display is made anew, once per scale (Windows never tells such a window);
//   any other mismatch gets one resize (1 px shorter, then back), and is said in words if that does not help.
// - Closed while Mantle runs (DESK-011): Explorer restarting takes its child windows with it. A new layer is made and put
//   under the icons on a back-off of 1.5, 3, 5, 8, 12, 20 s, at most 5 remakes in ten minutes, held hidden until it is
//   there; out of tries it is closed, never shown over the apps. Windows put back (DESK-013): not made again.
// - Explorer came back (DESK-012, TaskbarCreated, heard by ShellWatch): a layer waiting for its next try goes now, one that
//   was given up on is made again, one still there is re-checked (the sidecar rejoins an orphan). One per 3 s.
// A --test run makes the layer again (shown as an ordinary window, never attached) and says the rest in words.
internal sealed partial class DesktopSurface
{
    /// Once, at the first show (or, live, when the layer starts on its way under the icons): a layer that stays parked
    /// (a --test run without MANTLE_TEST_DESKTOP) has no listening thread at all.
    void StartShellWatch()
    {
        if (_shellWatch != null || _destroyed) return;
        var q = _ctx.Dispatcher;
        _shellWatch = new ShellWatch(why => q.TryEnqueue(() => DisplayChanged(why)), how => q.TryEnqueue(() => ShellBack(how)), _ctx.Log.Line);
        string? err = _shellWatch.Start();
        _ctx.Log.Line(err == null
            ? "listening for display changes and Explorer coming back (TaskbarCreated) on a hidden window of its own"
            : $"display changes and Explorer coming back go unheard: {err}");
    }

    // ---- closed while Mantle runs ----

    void Gone(Microsoft.UI.Xaml.Window win, string how)
    {
        if (_destroyed || _win != win) return;   // our own Destroy, or a window already replaced
        NoWindow("its window closed", "the desktop layer closed");
        var v = DesktopLayer.Verdict(false, Paused(), _remakeAt, Environment.TickCount64);
        _remakeAt = v.At;
        if (v.Reason == null) return;
        SetDesktopPiece(new DesktopPiece(false, null, v.Reason));
        _ctx.Log.Line($"it closed while Mantle runs ({how}): {(v.Again ? $"making a new one ({v.At.Count} of {DesktopLayer.RemakeMax} in ten minutes)" : v.Reason)}");
        if (v.Again) ScheduleAttach(0, true, null);
    }

    /// The layer has no window from here on: what hung on it is let go, and nothing late may show it.
    void NoWindow(string rest, string menu)
    {
        _win = null; _shown = false; _held = false;
        _lastRects = ""; _areas = Array.Empty<CoverArea>();   // the next window's widgets are told anew, also where they lie as these did
        _gate.Closed();   // a show still on its way for this window is dropped (DeskShowGate)
        LetGo(WallGone, "its wallpaper");
        LetGo(() => _panes?.GlassRelease(), "its panes' glass");   // its window is gone: the panes made with the next one get their own
        System.Threading.Interlocked.Exchange(ref s_attached, 0);
        _recheckT?.Stop();
        Rest(rest);
        CloseMenu(menu);
    }

    /// The scale the layer was last made anew for; 0 when it is right (DesktopLayer.Anew: once per scale).
    double _anewFor;

    /// The display's scale changed under a layer inside Explorer's desktop: this window is closed and a new one goes under
    /// the icons at once, held hidden until it is there. Not one of the five remakes in ten minutes: those are for a layer
    /// that keeps dying.
    void MakeAnew(Microsoft.UI.Xaml.Window old, double own, double display, string why)
    {
        _anewFor = display;
        string words = DesktopLayer.AnewWhy(own, display);
        _ctx.Log.Line($"{words} ({why})");
        NoWindow("it is made anew for the display's scale", "the desktop layer is made anew");
        LetGo(() => old.Content = null, "its content");
        LetGo(old.Close, "the old window");   // _win is null by now: its Closed does nothing
        SetDesktopPiece(new DesktopPiece(false, null, words));
        ScheduleAttach(0, true, "after the display's scale changed");
        Ladder.TryNow();   // no back-off: nothing went wrong
    }

    /// Letting go of what hung on a window that is no longer there may be refused; the next layer is made all the same.
    void LetGo(Action what, string name)
    {
        try { what(); } catch (Exception e) { _ctx.Log.Line($"{name} did not close with its window: {PlatformWords.Kind(e)}"); }
    }

    /// Explorer's end takes its child windows with it, and a XAML window whose window was taken is never told: no Closed
    /// came for the layer, and nothing made it again.
    bool Vanished(string how)
    {
        if (_win is not { } win || _hwnd == IntPtr.Zero || Win32.IsWindow(_hwnd)) return false;
        Host.Torn ??= "Windows Explorer took the desktop layer's window along";
        Gone(win, how);
        return true;
    }

    /// The back-off, the retries and the give-up are Core's RemakeLadder (unit-tested on a hand-moved clock); this
    /// surface makes the window, attaches it and says the outcome.
    RemakeLadder Ladder
    {
        get {
            if (_ladder != null) return _ladder;
            var ui = System.Threading.SynchronizationContext.Current ?? new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(_ctx.Dispatcher);
            _ladder = new RemakeLadder(new Mantle.Core.Features.HostClock(null, ui), AttemptAsync);
            _ladder.Done += (n, when) => DeskShowGate.Observe(UnderTheIconsAsync(n, when), _ctx.Log.Line, "showing it under the icons");
            _ladder.GaveUp += GiveUp;
            return _ladder;
        }
    }
    RemakeLadder? _ladder;
    string? _lastMode;

    /// Try n: make the window (first try only) and put it under the icons, after the back-off for n.
    void ScheduleAttach(int n, bool make, string? when) => Ladder.Schedule(n, make, when);

    Task RemakeAsync(int n, bool make, string? when) => Ladder.RunAsync(n, make, when);

    /// One try: null when it did not run (destroyed, put back, or a test run that makes it without attaching).
    /// A try that throws counts as a refused try (the ladder retries, then gives up), never as an unobserved task.
    async Task<RemakeTry?> AttemptAsync(int n, bool make, string? when)
    {
        try { return await TryAttachAsync(n, make, when); }
        catch (Exception e) {
            _ctx.Log.Line($"a try to put it under the icons threw ({PlatformWords.Kind(e)}); counted as a refused try");
            return new RemakeTry(false, PlatformWords.Why(e));
        }
    }

    async Task<RemakeTry?> TryAttachAsync(int n, bool make, string? when)
    {
        if (_destroyed || Paused()) return null;
        if (make || _win == null) {
            MakeWindow();
            _made++;
            Refill();
            if (_ctx.Test) {
                // a test run never touches the shell: the new layer is made and shown as an ordinary window, never attached
                SetDesktopPiece(new DesktopPiece(false, null, DesktopLayer.TestRemade));
                Show("made again after it closed");
                _ctx.Log.Line($"made again ({_made}) after it closed; a test run never puts it under the icons");
                return null;
            }
            _held = true;   // hidden until it is under the icons: shown over the apps it would eat every click
        }
        int gen = _gate.Gen;   // the window this try is for: a newer one or a close before the answer makes it late
        var r = await AttachAsync(when ?? "made again after Explorer restarted", gen);
        if (_destroyed) return null;
        if (r.Late != null) { _ctx.Log.Line($"a late answer to the try to put window {gen} under the icons was dropped: {r.Late}"); return null; }
        _lastMode = r.Mode;
        return new RemakeTry(r.Ok, r.Error);
    }

    /// The ladder's Done, after the try's answer (in the same turn or a later one of this thread): the window it attached
    /// may have closed, been given up on or been replaced since, and again while a pending fit runs. It shows only that same, still open window; a late
    /// one is dropped and said (DeskShowGate). Its failures are logged by DeskShowGate.Observe at the Done wiring.
    async Task UnderTheIconsAsync(int n, string? when)
    {
        string what = when != null ? $"going under the icons {when}" : "going under the icons again";
        int gen = _gate.AttachedGen;
        if (DroppedLate(gen, what)) return;
        _held = false;
        if (_fitPending != null) await FitAsync(_fitPending + ", now that it is under the icons", true);
        if (DroppedLate(gen, what + " and being sized")) return;
        Show(when != null ? $"under the icons {when}" : "made again and under the icons");
        _ctx.Log.Line(when != null
            ? $"under the icons ({_lastMode ?? "mode not reported"}) on retry {n + 1} {when}"
            : $"made again and back under the icons ({_lastMode ?? "mode not reported"}) on attempt {n + 1}");
        if (_anewFor != 0) await FitAsync("made anew for the display's scale", false);   // is it right now? said either way
    }

    bool DroppedLate(int gen, string what)
    {
        if (_gate.Late(gen) is not { } why) return false;
        _ctx.Log.Line($"a late show after {what} was dropped: {why}");
        return true;
    }

    /// Out of tries: the layer is closed, NEVER shown over the apps; Windows' own wallpaper shows (main.js desktopGiveUp).
    void GiveUp(int tries, string? why, string? when)
    {
        var w = _win;
        _win = null; _held = false; _shown = false;
        _gate.Closed();
        _recheckT?.Stop();
        WallGone();
        Rest("given up on");
        if (_coverOn) CoverHealth(false, WidgetCover.NoLayer);
        System.Threading.Interlocked.Exchange(ref s_attached, 0);
        try { w?.Close(); } catch (Exception e) { _ctx.Log.Line("its window did not close: " + PlatformWords.Kind(e)); }
        SetDesktopPiece(new DesktopPiece(false, null, DesktopLayer.GaveUp(tries, why, when)));
        _ctx.Log.Line($"{(when != null ? $"could not go under the icons {when}" : "made again but could not go under the icons")} after {tries} tries, so it was closed (never shown over the apps): {why ?? "no reason given"}");
    }

    /// A new window's panes get what the old ones showed.
    void Refill()
    {
        Paint();
        Strip(_ctx.State);
        PaintClock();
        ShowMc();
        if ((_fx?.Stats ?? _lastStats) is { } st) _panes?.SetStats(st);
        _panes?.SetWidgets(_widgetsOn);   // the Mission Control check starts again when the new layer is shown (Wake)
    }

    // ---- Explorer came back ----

    void ShellBack(string how)
    {
        long now = Environment.TickCount64;
        if (now - _shellBackAt < 3000) return;   // one per 3 s
        _shellBackAt = now;
        _shellBackCount++;
        _ctx.Log.Line(DesktopLayer.ShellBackLine(how, _shellBackCount, _ctx.Test));
        Vanished("Explorer took it along");   // the new one then waits for its next try, which goes now
        switch (DesktopLayer.ShellBack(_ctx.Test, _destroyed, Paused(), _ladder?.Pending == true, _win != null, _held)) {
            case "none": return;
            case "wait": _ctx.Log.Line("Explorer is back and a try to put it under the icons is already on its way"); return;
            case "try-now": Ladder.TryNow(); return;
            case "make": {
                var v = DesktopLayer.Verdict(false, Paused(), _remakeAt, now);
                _remakeAt = v.At;
                if (!v.Again) { _ctx.Log.Line("Explorer is back but it is not made again: " + v.Reason); return; }
                _ctx.Log.Line($"making it again now that Explorer is back ({v.At.Count} of {DesktopLayer.RemakeMax} in ten minutes)");
                SetDesktopPiece(new DesktopPiece(false, null, DesktopLayer.ShellBackMaking));
                ScheduleAttach(0, true, null);
                return;
            }
            default: _ = RecheckAfterShellBack(); return;
        }
    }

    async Task RecheckAfterShellBack()
    {
        var r = await Sidecar("desktop", new JsonObject { ["hwnd"] = _hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["recheck"] = true });
        if (!r.Ok) { _ctx.Log.Line("re-check after Explorer came back failed: " + r.Error); return; }
        bool moved = r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("moved", out var m) && m.ValueKind == JsonValueKind.True;
        string? covering = r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("covering", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        _ctx.Log.Line($"re-checked after Explorer came back: {(moved ? $"put back ({covering ?? "it had moved"})" : "still in place")}");
    }

    // ---- the display changed ----

    void DisplayChanged(string why)
    {
        if (_burstT is { IsRunning: true }) { _burstPending = true; _burstWhy = why; _burstT.Stop(); _burstT.Start(); return; }
        _ = FitAsync(why, false);
        _burstT ??= Timer(TimeSpan.FromMilliseconds(DesktopLayer.DisplayQuietMs), () => {
            if (!_burstPending) return;
            _burstPending = false;
            _ = FitAsync(_burstWhy + " (end of a burst)", false);
        });
        _burstT.Start();
    }

    bool _fitting;
    async Task FitAsync(string why, bool attached)
    {
        if (Vanished("it was gone when the display changed")) return;   // the next one is made at the display's size
        var (act, reason) = DesktopLayer.FitVerdict(_win != null, _ctx.Test, Paused(), _held && !attached);
        if (act == "later") { _fitPending = why; _ctx.Log.Line($"not sized yet ({why}): {reason}"); return; }
        if (act == "skip") { _ctx.Log.Line($"not sized ({why}): {reason}"); return; }
        if (_fitting) { _fitPending = why; return; }   // runs never overlap: the one working picks this up
        _fitting = true; _fitPending = null;
        int gen = _gate.Gen;   // the window this is about
        try {
            var r = await Sidecar("desktop", new JsonObject { ["hwnd"] = _hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["fit"] = true });
            if (!r.Ok) {
                string failed = $"the desktop layer could not be sized to the main display ({why}): {r.Error}";
                _ctx.Log.Line(failed);
                SetDesktopPiece(new DesktopPiece(System.Threading.Interlocked.Read(ref s_attached) != 0, _mode, failed));
                return;
            }
            var res = r.Result;
            int[] rect = Array.Empty<int>();
            if (res.ValueKind == JsonValueKind.Object && res.TryGetProperty("rect", out var rr) && rr.ValueKind == JsonValueKind.Array && rr.GetArrayLength() == 4) {
                rect = new int[4]; int i = 0;
                foreach (var v in rr.EnumerateArray()) rect[i++] = v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            }
            bool changed = res.ValueKind == JsonValueKind.Object && res.TryGetProperty("changed", out var ch) && ch.ValueKind == JsonValueKind.True;
            await Task.Delay(150);
            var fill = Fill();
            double own = _root?.XamlRoot?.RasterizationScale ?? 0, display = DisplayScale(MainDisplay());
            // asked of Windows itself: the sidecar's "child" is false whenever the size stayed the same, and a scale-only change keeps it
            bool inside = IsChild();
            if (DesktopLayer.Anew(inside, own, display, _anewFor) && MayMakeAnew(gen) && _win is { } old) { MakeAnew(old, own, display, why); return; }
            if (fill.Ok == false && rect.Length == 4 && rect[2] - rect[0] > 1 && rect[3] - rect[1] > 1) {
                // a scale-only change keeps the physical size, and a child window is not told the scale changed: one resize
                int w = rect[2] - rect[0], h = rect[3] - rect[1];
                var a = await Sidecar("desktop", new JsonObject { ["hwnd"] = _hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["fit"] = true, ["x"] = rect[0], ["y"] = rect[1], ["w"] = w, ["h"] = h - 1 });
                var b = a.Ok ? await Sidecar("desktop", new JsonObject { ["hwnd"] = _hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), ["fit"] = true }) : a;
                var was = fill;
                if (!b.Ok) fill = (false, $"{was.Reason}; resizing it so it re-reads the scale failed ({b.Error})");
                else {
                    for (int t = 0; t < 5 && _win != null; t++) {
                        await Task.Delay(150);
                        fill = Fill();
                        if (fill.Ok == true) { fill = (true, $"{fill.Reason}, after a resize made it re-read the scale ({was.Reason})"); break; }
                    }
                    if (fill.Ok == false) fill = (false, $"{fill.Reason}; a resize to make it re-read the scale did not help");
                }
            }
            if (fill.Ok == true) _anewFor = 0;
            string size = rect.Length == 4 ? $"{rect[2] - rect[0]}x{rect[3] - rect[1]} px" : "size not reported";
            _ctx.Log.Line(changed
                ? $"sized to the main display ({why}): now {size}{(inside ? ", inside the desktop" : "")}; {fill.Reason}"
                : $"already the main display's size ({why}): {size}; {fill.Reason}");
            bool on = System.Threading.Interlocked.Read(ref s_attached) != 0;
            SetDesktopPiece(new DesktopPiece(on, _mode, fill.Ok == false ? $"the desktop layer was sized to the display, but {fill.Reason}" : on ? DesktopLayer.Attached(_mode) : DesktopLayer.TestNeverAttached));
        } finally {
            _fitting = false;
            if (_fitPending != null && !_held) { var again = _fitPending; _fitPending = null; _ = FitAsync(again, false); }
        }
    }

    /// Asked again after the waits of a fit: the same window, still under the icons (a put-back and an exit let go of it
    /// first, Releases), Windows not put back and Mantle not ending.
    bool MayMakeAnew(int gen) => !_destroyed && !Paused() && !Mantle.Core.Lifecycle.UiExitGate.App.Closed && _gate.Late(gen) == null
        && System.Threading.Interlocked.Read(ref s_attached) == _hwnd.ToInt64() && _hwnd != IntPtr.Zero;

    static IntPtr MainDisplay() => Win32.MonitorFromPoint(new Win32.POINT { X = 0, Y = 0 }, 1 /* MONITOR_DEFAULTTOPRIMARY */);

    /// A display's scale (1.25 = 125 %), 0 when Windows does not say.
    static double DisplayScale(IntPtr mon) => Win32.GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out _) == 0 ? dx / 96.0 : 0;

    /// The layer's content against the main display at the display's scale (lib/display-fit.js pageFillVerdict).
    (bool? Ok, string Reason) Fill()
    {
        if (_root?.XamlRoot == null) return (null, "the desktop layer did not say how big it is");
        var mon = MainDisplay();
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        if (!Win32.GetMonitorInfoW(mon, ref mi)) return (null, "the main display reported no size");
        return DesktopLayer.PageFill(_root.ActualWidth, _root.ActualHeight, _root.XamlRoot.RasterizationScale,
            mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top, DisplayScale(mon));
    }
}
