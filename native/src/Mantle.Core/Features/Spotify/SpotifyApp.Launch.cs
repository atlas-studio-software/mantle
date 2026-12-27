using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>Starting Spotify hidden, waiting for its page, and hiding the window of the Spotify Mantle started (never another one).</summary>
public sealed partial class SpotifyApp
{
    static string Pid(int pid) => pid > 0 ? pid.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";
    static int Whole(double ms) => (int)Math.Round(ms / 1000);

    /// The connected state Spotify's page answered with after a start.
    static Now Up(JsonNode v) => new(true, "connected", null, SpotifyRules.Text(v, "via"), Copy(SpotifyRules.At(v, "caps")), SpotifyRules.Text(v, "version"));

    public async Task<JsonObject> Start()
    {
        if (_starting) return No("starting", "Spotify is already being started");
        if (!_proc.Exists(_p.Exe)) { await StatusFromClosed(); return No(_last.State, _last.Reason); }
        IReadOnlyList<int> pids;
        try { pids = await _proc.Running(); }
        catch (Exception e) { Detail("the process list failed", PlatformWords.Kind(e)); return No("error", SpotifyRules.Unsure); }
        if (pids.Count > 0) return No("noport", "Spotify is already running: use Restart instead (a second start only wakes the running one)");
        if (_starting) return No("starting", "Spotify is already being started");
        if (_p.DryRun) return Dry($"dry run: would start {_p.Exe} {SpotifyRules.Flag} {string.Join(' ', SpotifyRules.HiddenArgs)} and hide its window");
        _revive.Cancel("Spotify was started from the card");
        _starting = true;
        return await StartWithPort(Array.Empty<string>(), "Starting", true);
    }

    static JsonObject Dry(string reason) => new() { ["ok"] = true, ["dryRun"] = true, ["reason"] = reason };

    /// <summary>The one start that is not a click: after a game, for a hidden Spotify that closed during it
    /// (<see cref="SpotifyRevive"/> decides). Hidden, and not playing.</summary>
    async Task<(bool Ok, string? Reason, bool DryRun)> RelaunchHidden(string why)
    {
        if (_starting) return (false, "Spotify is already being started", false);
        if (!_proc.Exists(_p.Exe)) return (false, "Spotify isn’t installed where Mantle starts it from", false);
        if (await RunningOrNull() is { Count: > 0 }) return (false, "Spotify is already running", false);
        if (_starting) return (false, "Spotify is already being started", false);
        if (_p.DryRun) return (true, $"dry run: would start {_p.Exe} {SpotifyRules.Flag} {string.Join(' ', SpotifyRules.HiddenArgs)} {why}", true);
        _starting = true;
        var r = await StartWithPort(Array.Empty<string>(), "Starting", true, why);
        return Ok(r) ? (true, null, false) : (false, Reason(r) ?? _last.Reason ?? "no reason given", false);
    }

    async Task<IReadOnlyList<int>?> RunningOrNull()
    {
        try { return await _proc.Running(); } catch (Exception e) { Detail("the process list failed", PlatformWords.Kind(e)); return null; }
    }

    async Task<JsonObject> StartWithPort(IReadOnlyList<string> extra, string verb, bool hide, string source = "the Spotify card")
    {
        Publish(new Now(false, "starting", hide ? $"{verb} Spotify hidden…" : $"{verb} Spotify with Up next’s port…"));
        var ep = _epoch;
        int pid;
        string? why;
        try { (pid, why) = await _proc.Launch(_p.Exe, new[] { SpotifyRules.Flag }.Concat(hide ? SpotifyRules.HiddenArgs : extra).ToList()); }
        catch (Exception e) { (pid, why) = (0, PlatformWords.Why(e)); }
        if (why != null)
        {
            _starting = false;
            Detail("Spotify.exe did not start", why);
            return await StatusAfter("Windows couldn’t start Spotify. Try again; if it keeps happening, reinstall Spotify from spotify.com");
        }
        return await AfterLaunch(pid, hide, source, ep);
    }

    async Task<(JsonObject? Up, bool Stopped, bool Loading, string Why)> WaitForPort(int ep)
    {
        var until = _clock.NowMs + _t.StartWait;
        var why = "the debugging port never opened";
        var loading = false;
        while (_clock.NowMs < until)
        {
            await Delay(_t.Poll);
            if (ep != _epoch) return (null, true, false, "the Spotify feature stopped");
            var t = await _link.Find();
            if (t.Busy != null) { why = t.Busy; continue; }
            if (t.Closed != null) continue;
            var v = await Page("probe", null, _t.Eval, quiet: true);
            if (Ok(v)) return (v, false, false, "");
            why = Reason(v) ?? why;
            loading = SpotifyRules.Bool(v, "loading");
        }
        return (null, false, loading, why);
    }

    async Task<JsonObject> AfterLaunch(int pid, bool hide, string source, int ep)
    {
        var w = await WaitForPort(ep);
        // Turned off while Spotify started: nothing more happens here (no hide, no retry, no memory watch left running).
        JsonObject Off()
        {
            _starting = false;
            Log($"Spotify was started from {source}, but the Spotify queue stopped meanwhile, so Mantle did not hide or watch it");
            return No("off", "The Spotify queue was turned off while Spotify started");
        }
        if (w.Stopped || ep != _epoch) return Off();
        if (w.Up == null && w.Loading)
        {
            var text = $"Spotify is still loading. Mantle {(hide ? "hides it and " : "")}connects once it has loaded";
            Log($"{text} (pid {Pid(pid)}, from {source}; waiting up to {Whole(_t.LoadWait)} s)");
            Publish(new Now(false, "loading", text));
            Go(FinishLoading(pid, hide, source, w.Why, ep), "waiting for Spotify’s page");
            return new JsonObject { ["ok"] = true, ["loading"] = true, ["note"] = text };
        }
        if (w.Up == null)
        {
            _starting = false;
            Detail("Spotify started but its page never answered", w.Why);
            return await StatusAfter($"Spotify started, but Mantle couldn’t connect to it within {Whole(_t.StartWait)} s. Try Restart Spotify; if it keeps happening, this version of Spotify may not allow it");
        }
        var hid = hide ? await HideLaunched(pid, source) : null;
        if (ep != _epoch) { ClearHideRetry(); _watch.Stop("the Spotify feature stopped"); return Off(); }
        _starting = false;
        Publish(Up(w.Up));
        return hid == null ? new JsonObject { ["ok"] = true }
            : new JsonObject { ["ok"] = true, ["hidden"] = hid.Ok, ["hiding"] = hid.Hiding, ["how"] = hid.How, ["reason"] = hid.Ok ? null : hid.Reason };
    }

    /// Spotify answers, but its page still loads (it can take minutes): keep looking, quietly, then hide it and connect.
    async Task FinishLoading(int pid, bool hide, string source, string why, int ep)
    {
        var until = _clock.NowMs + Math.Max(0, _t.LoadWait - _t.StartWait);
        try
        {
            while (_clock.NowMs < until)
            {
                await Delay(_t.LoadPoll);
                if (ep != _epoch) { _starting = false; return; }
                var v = await Page("probe", null, _t.Eval, quiet: true);
                if (Ok(v))
                {
                    Log($"Spotify’s page finished loading (pid {Pid(pid)}, from {source})");
                    if (hide) await HideLaunched(pid, source);
                    _starting = false;
                    if (ep != _epoch) { ClearHideRetry(); _watch.Stop("the Spotify feature stopped"); return; }
                    Publish(Up(v));
                    return;
                }
                why = Reason(v) ?? why;
                if (!SpotifyRules.Bool(v, "loading")) break;
            }
            _starting = false;
            Log($"Spotify’s page did not finish loading within {Whole(_t.LoadWait)} s ({why})");
            await StatusAfter($"Spotify started, but it didn’t finish loading within {Whole(_t.LoadWait)} s. Open its window to see what it shows");
        }
        finally { _starting = false; }
    }

    // ---- hiding the window
    sealed record Hide(bool Ok, string? How = null, string? Reason = null, string? Why = null, bool Final = false, bool Showing = false, bool Hiding = false);

    /// Only the Spotify Mantle just started: a start that only woke one already running hands over and exits, and that one is left alone.
    async Task<Hide> HideLaunched(int pid, string source)
    {
        var pids = await RunningOrNull();
        if (pids != null && pid > 0 && !pids.Contains(pid))
        {
            _win = new Win("failed")
            {
                Handover = true, Pid = pid, Source = source, At = Wall,
                Reason = "Spotify’s window was left alone: the start handed over to a Spotify that was already running",
            };
            Log(_win.Reason);
            return new Hide(false, Reason: _win.Reason);
        }
        ClearHideRetry();
        var (since, ep, note) = (Wall, _epoch, "");
        var r = await HideTry(0);
        if (!r.Ok && r.Showing)
        {
            r = await HideTry(0);
            if (r.Ok) note = " (second try: it came back once)";
        }
        if (ep != _epoch) return r;
        return r.Ok ? Hid(pid, source, r.How!, note, true) : HideFailed(pid, source, r, 1, since, true);
    }

    /// Each try waits longer for Spotify than the last.
    double HideWaitMs(int n) => Math.Min(_t.HideEvalMax, Math.Round(_t.HideEval * (1 + Math.Max(0, n) / 2.0)));
    bool Mine => _win is { TakeOverFailed: false, Handover: false, Pid: > 0 };
    void ClearHideRetry() { _hideTimer?.Dispose(); _hideTimer = null; }

    static Hide HideTrouble(JsonObject h)
    {
        var (code, state) = (Code(h), SpotifyRules.Text(h, "state"));
        var reason = SpotifyRules.Bool(h, "transport") ? (code == "hung" ? "Spotify was too slow to answer" : "Spotify closed the connection")
            : SpotifyRules.Bool(h, "env") ? Reason(h)
            : code == "nowindowapi" ? "This version of Spotify can’t hide its window from Mantle" : SpotifyRules.PlainOf(code, "hide its window");
        if (code == "nowindowapi" || state is "internals" or "portbusy") return new Hide(false, Reason: reason, Final: true);
        return new Hide(false, Reason: reason, Why: state == "loading" ? "Spotify is still loading" : "Spotify is slow to answer");
    }

    static readonly Hide Unchecked = new(false, Reason: "Mantle couldn’t check Spotify’s window", Why: "Mantle could not check its window");

    /// One hide: Spotify's own window service, then a look.
    async Task<Hide> HideTry(int n)
    {
        var h = await Page("window", new JsonObject { ["to"] = "hidden" }, HideWaitMs(n), quiet: true);
        if (!Ok(h)) return HideTrouble(h);
        await Delay(_t.HideVerify);
        bool showing;
        try { showing = await _proc.Visible(); }
        catch (Exception e) { Detail("the window check failed", PlatformWords.Kind(e)); return Unchecked; }
        return showing ? new Hide(false, Reason: "Spotify took the hide, but its window is still showing", Why: "its window is still showing", Showing: true)
            : new Hide(true, SpotifyRules.HowAsked);
    }

    /// Is the window of that one Spotify showing? Null when it cannot be told.
    async Task<(bool Gone, bool? Visible)> WindowSeen(int pid)
    {
        try { var r = await _proc.Mem(pid, ""); return r.Running ? (false, r.Visible > 0) : (true, null); }
        catch (SpotifyException e) when (e.Code is "old" or "nosidecar") { /* the slower look below */ }
        catch (Exception e) { Detail("the window check failed", PlatformWords.Kind(e)); return (false, null); }
        if (await RunningOrNull() is { } pids && !pids.Contains(pid)) return (true, null);
        try { return (false, await _proc.Visible()); }
        catch (Exception e) { Detail("the window check failed", PlatformWords.Kind(e)); return (false, null); }
    }

    /// <summary>The window is hidden. <paramref name="settle"/>: after a start, a window that comes back soon is Spotify's
    /// own doing (it shows itself again when its page has loaded), and is hidden once more.</summary>
    Hide Hid(int pid, string? source, string how, string note, bool settle)
    {
        ClearHideRetry();
        var now = Wall;
        _win = new Win("hidden") { How = how, Pid = pid, Source = source, At = now, SettleUntil = settle ? now + _t.RehideSettle : 0, Created = _win?.Pid == pid ? _win.Created : null };
        Log($"hid the Spotify window Mantle started (pid {Pid(pid)}, from {source}): {how}{note}");
        if (pid > 0) _watch.Start(pid, $"hidden from {source}", _win.Created);
        Publish(_last);
        return new Hide(true, how);
    }

    Hide HideFailed(int pid, string? source, Hide r, int tries, double since, bool fromStart)
    {
        ClearHideRetry();
        var now = Wall;
        var created = _win?.Pid == pid ? _win.Created : null;
        if (r.Final || tries > _t.HideRetryMax || pid <= 0)
        {
            var took = now - since;
            var over = tries > 1 ? $". Mantle tried {tries} times over {(took < 60_000 ? SpotifyRules.Secs(took) : SpotifyRules.Span(took))}, then stopped" : "";
            _win = new Win("failed")
            {
                Own = true, GaveUp = tries > 1, Pid = pid, Source = source, At = now, Since = since, Tries = tries, Created = created,
                Reason = $"Could not hide Spotify’s window: {r.Reason}{over}",
            };
            Log(_win.Reason);
            Publish(_last);
            return new Hide(false, Reason: _win.Reason);
        }
        var ms = tries - 1 < _t.HideRetry.Count ? _t.HideRetry[Math.Max(0, tries - 1)] : _t.HideRetryEvery;
        _win = new Win("hiding")
        {
            Own = true, Pid = pid, Source = source, At = now, Since = since, Tries = tries, RetryAt = now + ms, Created = created,
            RetryWhy = r.Why ?? "Spotify is slow to answer", LastReason = r.Reason, FromStart = fromStart,
        };
        var said = $"Its window is not hidden yet ({_win.RetryWhy}); Mantle keeps trying";
        Log($"Spotify’s window is not hidden yet (pid {pid}, try {tries}: {r.Reason}); trying again in {SpotifyRules.Secs(ms)}");
        ArmHide(pid, ms);
        Publish(_last);
        return new Hide(false, Reason: said, Hiding: true);
    }

    void ArmHide(int pid, double ms)
    {
        ClearHideRetry();
        _hideTimer = _clock.Later(TimeSpan.FromMilliseconds(Math.Max(0, ms)), () => { _hideTimer = null; Go(HideAgain(pid), "hiding Spotify again"); });
    }

    async Task HideAgain(int pid)
    {
        if (_win is not { State: "hiding" } was || was.Pid != pid) return;       // opened, hidden, quit or restarted meanwhile
        if (_starting || _quitting) { ArmHide(pid, 2000); return; }
        var ep = _epoch;
        var me = _win = was with { Trying = true };                              // any change meanwhile replaces it
        bool Still() => ep == _epoch && ReferenceEquals(_win, me);
        Publish(_last);
        // Look first: a hide that timed out often lands late.
        var seen = await WindowSeen(pid);
        if (!Still()) return;
        if (seen.Gone)
        {
            Log($"stopped hiding Spotify’s window: the Spotify Mantle started (pid {pid}) is not running any more");
            _win = null;
            await Look();
            Publish(_last);
            return;
        }
        if (seen.Visible == false) { Hid(pid, me.Source, SpotifyRules.HowLate, $" on try {me.Tries + 1}", me.FromStart); return; }
        var r = await HideTry(me.Tries);
        if (!Still()) return;
        var since = me.Since ?? me.At;
        if (r.Ok) Hid(pid, me.Source, r.How!, $" on try {me.Tries + 1}, {SpotifyRules.Secs(Wall - since)} after the first", me.FromStart);
        else HideFailed(pid, me.Source, r, me.Tries + 1, since, me.FromStart);
    }

    /// The window Mantle hid is showing: soon after a start Spotify did it (hidden again, once); later the user opened it (left open).
    void ShownWhileHidden(string via)
    {
        if (_win is not { State: "hidden" } w) return;
        var now = Wall;
        _watch.Stop("Spotify’s window is showing");
        if (w.Pid > 0 && w.SettleUntil > 0 && now < w.SettleUntil)
        {
            Log($"Spotify’s window came back {SpotifyRules.Secs(now - w.At)} after Mantle hid it (pid {w.Pid}, seen by {via}); hiding it again");
            _win = new Win("hiding") { Own = true, Pid = w.Pid, Created = w.Created, Source = w.Source, At = now, Since = now, RetryAt = now, RetryWhy = "its window came back" };
            ArmHide(w.Pid, 0);
        }
        else _win = w with { State = "shown", How = "opened outside the card", Reason = null, SettleUntil = 0 };
        Publish(_last);
    }

    /// A pin or launcher row brought the running Spotify forward: the user wants it seen.
    public void Opening(string source)
    {
        if (!Mine || _win is not { } w) return;
        if (w.State == "hiding")
        {
            ClearHideRetry();
            Log($"stopped hiding Spotify’s window: it was brought forward from {source}");
            _win = w with { State = "shown", How = $"brought forward from {source}", Reason = null, Trying = false, RetryAt = 0 };
            _watch.Stop($"Spotify was brought forward from {source}");
            Publish(_last);
        }
        else if (w.SettleUntil > 0) _win = w with { SettleUntil = 0 };
    }

    /// A pin or launcher row started Spotify with the port: wait for it, hide it and watch it, as a start from the card.
    public async Task<JsonObject> Adopt(int pid, string source)
    {
        if (_starting)
        {
            Log($"a Spotify started from {source} was not hidden here: one is already being started");
            return No("starting", "Spotify is already being started");
        }
        _starting = true;
        _revive.Cancel($"Spotify was started from {source}");
        Publish(new Now(false, "starting", "Starting Spotify hidden…"));
        try { return await AfterLaunch(pid, true, source, _epoch); }
        catch (Exception e)
        {
            _starting = false;
            Detail($"hiding the Spotify started from {source} threw", PlatformWords.Kind(e));
            return await StatusAfter("Mantle couldn’t hide the Spotify it just started. Use Hide window");
        }
    }
}
