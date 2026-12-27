using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>The window and the memory: taking over the hidden Spotify an earlier Mantle started, what the card reads, Open and Hide.</summary>
public sealed partial class SpotifyApp
{
    string _lastTake = "";

    JsonObject TakeFailed(SpotifyProc? m, string reason)
    {
        var text = $"Could not take over the hidden Spotify an earlier Mantle started{(m == null ? "" : $" (pid {m.Pid})")}: {SpotifyRules.Scrub(reason, 200)}. Its memory is not watched";
        if (text != _lastTake) { _lastTake = text; Log(text); }
        const string plain = "Mantle couldn’t take over the hidden Spotify it started before it restarted, so its memory isn’t watched. Quit Spotify and start it from here to fix this";
        _win = new Win("failed") { TakeOverFailed = true, Source = "an earlier Mantle", At = Wall, Reason = plain };
        Publish(_last);
        return new JsonObject { ["ok"] = false, ["adopted"] = false, ["reason"] = plain, ["detail"] = text };
    }

    /// <summary>A new Mantle finds the hidden Spotify an earlier one started (its command line proves it) and holds it as its
    /// own. Reads only: nothing is hidden, shown, trimmed or restarted here. A test run says it and takes nothing over.</summary>
    public async Task<JsonObject> TakeOver(string why)
    {
        static JsonObject Skip(string reason) => new() { ["ok"] = true, ["adopted"] = false, ["reason"] = reason };
        if (_win is { TakeOverFailed: false }) return Skip("Mantle already holds a Spotify window state");
        if (_starting || _quitting || _taking) return Skip("Spotify is being started, quit or checked");
        _taking = true;
        var ep = _epoch;
        // Quit, started or turned off while this read: what it found is no longer what runs.
        bool Late() => ep != _epoch || _starting || _quitting || _win is { TakeOverFailed: false };
        const string late = "the Spotify feature stopped, or Spotify was started or quit meanwhile";
        try
        {
            IReadOnlyList<SpotifyProc> list;
            try { list = await _proc.List(); }
            catch (Exception e)
            {
                var pids = await RunningOrNull();
                if (Late()) return Skip(late);
                return pids is { Count: 0 } ? Skip("Spotify is not running")
                    : TakeFailed(null, $"Mantle could not check whether the running Spotify is that one ({PlatformWords.Why(e)})");
            }
            if (Late()) return Skip(late);
            var pick = SpotifyRules.Pick(list, _p.Exe);
            if (pick.Several.Count > 0)
                return TakeFailed(null, $"{pick.Several.Count} Spotify processes look like it (pid {string.Join(", ", pick.Several.Select(p => p.Pid))}), so none was taken over");
            if (pick.Match is not { } m)
            {
                var text = pick.Seen.Count == 0 ? "" : $"not taking over Spotify ({why}): {string.Join("; ", pick.Seen.Select(x => $"pid {x.Pid}: {x.Why}"))}. It is left alone";
                if (text != "" && text != _lastTake) { _lastTake = text; Log(text); }
                if (_win is { TakeOverFailed: true }) { _win = null; Publish(_last); }
                return Skip(text == "" ? "Spotify is not running" : text);
            }
            string? created = null;
            bool? visible = null;
            try
            {
                var r = await _proc.Mem(m.Pid, "");
                if (Late()) return Skip(late);
                if (!r.Running) return TakeFailed(m, $"the helper would not read it ({(string.IsNullOrEmpty(r.Why) ? "it is not running" : r.Why)})");
                created = r.Created;
                visible = r.Visible > 0;
                if (SpotifyRules.FileTimeMs(created) is { } ms && m.CreatedMs is { } was && Math.Abs(ms - was) > 2000)
                    return TakeFailed(m, $"pid {m.Pid} is not the same process it was a moment ago (its start time changed)");
            }
            catch (SpotifyException e) when (e.Code is "old" or "nosidecar") { /* the slower look below */ }
            catch (Exception e) { return Late() ? Skip(late) : TakeFailed(m, $"its memory and window could not be read ({PlatformWords.Why(e)})"); }
            if (visible == null)
            {
                try { visible = await _proc.Visible(); }
                catch (Exception e) { return Late() ? Skip(late) : TakeFailed(m, PlatformWords.Why(e)); }
            }
            if (Late()) return Skip(late);
            var shown = visible == true;
            var since = m.CreatedMs ?? SpotifyRules.FileTimeMs(created);
            var age = since is { } s ? $", running for {SpotifyRules.Span(Wall - s)}" : "";
            if (_p.DryRun)
            {
                var t = $"dry run: would take over the Spotify an earlier Mantle started hidden (pid {m.Pid}{age}, window {(shown ? "showing" : "hidden")}); not taken over in a test run";
                if (t != _lastTake) { _lastTake = t; Log(t); }
                return new JsonObject { ["ok"] = true, ["adopted"] = false, ["dryRun"] = true, ["pid"] = m.Pid, ["visible"] = shown, ["created"] = created, ["reason"] = t };
            }
            _lastTake = "";
            _win = new Win(shown ? "shown" : "hidden") { How = SpotifyRules.Adopted, Adopted = true, Pid = m.Pid, Created = created, Since = since, Source = "an earlier Mantle", At = Wall };
            if (shown) Log($"took over the Spotify an earlier Mantle started hidden (pid {m.Pid}{age}); its window is showing, so its memory is watched again once it is hidden");
            else
            {
                _watch.Start(m.Pid, "taken over after a Mantle restart", created);
                Log($"took over the hidden Spotify an earlier Mantle started (pid {m.Pid}{age}); trimming it over {SpotifyTrim.N(_p.TrimAboveMb())} MB");
            }
            Publish(_last);
            return new JsonObject { ["ok"] = true, ["adopted"] = true, ["pid"] = m.Pid, ["state"] = _win.State, ["created"] = created };
        }
        finally { _taking = false; }
    }

    /// <summary>What the card's status line, player buttons and heart show. Read only when the card asks.</summary>
    public async Task<JsonObject> Info()
    {
        SpotifySnapshot? mem = null;
        string? memReason = null;
        try { mem = await _proc.Snapshot(); }
        catch (Exception e) { Detail("the memory read failed", PlatformWords.Kind(e)); memReason = "Mantle couldn’t read Spotify’s memory just now"; }
        if (mem != null && _win is { State: "hidden" } && mem.Visible > 0) ShownWhileHidden("the card’s read");
        // A hide that was still being tried, or given up on, may have landed late: the card never says "Not hidden" over a hidden window.
        else if (mem is { Count: > 0, Visible: 0 } && Mine && _win is { } w && (w.State == "hiding" || w is { State: "failed", Own: true }))
        {
            var tries = Math.Max(1, w.Tries);
            Hid(w.Pid, w.Source, SpotifyRules.HowLate, $", seen by the card’s read after {tries} tr{(tries == 1 ? "y" : "ies")}", w.FromStart);
        }
        JsonNode? player = null;
        string? playerReason = null;
        if (_last.State == "connected")
        {
            var v = await Page("state");
            if (Ok(v)) player = SpotifyRules.At(v, "player");
            else playerReason = Reason(Plain(v, "say what is playing"));
        }
        var (liked, likedUri, likedReason) = await LikedOf(player);
        return new JsonObject
        {
            ["ok"] = true, ["state"] = _last.State, ["window"] = WinView(), ["running"] = mem == null ? null : mem.Count > 0, ["visible"] = mem == null ? null : mem.Visible > 0,
            ["memory"] = mem == null ? null : new JsonObject
            {
                ["n"] = mem.Count, ["wsMB"] = mem.WsMb, ["privateWsMB"] = mem.PrivateWsMb, ["privateMB"] = mem.PrivateMb, ["visible"] = mem.Visible,
            },
            ["memoryReason"] = memReason, ["player"] = Copy(player), ["playerReason"] = playerReason, ["liked"] = liked, ["likedUri"] = likedUri, ["likedReason"] = likedReason,
        };
    }

    public Task<JsonObject> OpenWindow() => WindowTo(true);
    public Task<JsonObject> HideWindow() => WindowTo(false);

    async Task<JsonObject> WindowTo(bool show)
    {
        if (_p.DryRun) return Dry($"dry run: would {(show ? "open" : "hide")} Spotify’s window");
        var v = await Page("window", new JsonObject { ["to"] = show ? "show" : "hidden" }, show ? null : HideWaitMs(0));
        if (!Ok(v))
        {
            var said = Plain(v, "do that");
            // Mantle's own Spotify that is slow to answer: tried again, and said.
            if (!show && Mine && SpotifyRules.Text(v, "state") != "starting")
            {
                var r = HideFailed(_win!.Pid, "the card", HideTrouble(v), 1, Wall, false);
                return With(said, ("hiding", r.Hiding), ("reason", r.Reason), ("window", WinView()));
            }
            return said;
        }
        ClearHideRetry();
        await Delay(_t.WindowVerify);
        bool? showing = null;
        string? why = null;
        try { showing = await _proc.Visible(); }
        catch (Exception e) { why = PlatformWords.Why(e); }
        var verified = showing == show;
        var (pid, created, via) = (_win?.Pid ?? 0, _win?.Created, SpotifyRules.Text(v, "via"));
        if (show || verified) _win = new Win(show ? "shown" : "hidden") { How = SpotifyRules.HowCard, Pid = pid, Created = created, Source = "the card", At = Wall };
        if (show) _watch.Stop("Spotify’s window was opened from the card");
        else if (verified && pid > 0) _watch.Start(pid, "hidden again from the card", created);
        Log($"{(show ? "opened" : "hid")} Spotify’s window from the card via {via}: {(verified ? "done" : $"not confirmed ({why ?? (showing == true ? "still showing" : "not showing")})")}");
        if (why != null) Detail("the window check failed", why);
        var reason = verified ? null : why != null ? "Spotify took it, but Mantle couldn’t check its window"
            : show ? "Spotify took it, but its window is not showing" : "Spotify took it, but its window is still showing";
        var answer = new JsonObject { ["ok"] = true, ["verified"] = verified, ["via"] = via, ["reason"] = reason };
        if (!show && !verified && Mine)
        {
            var r = HideFailed(pid, "the card", new Hide(false, Reason: reason, Why: why != null ? "Mantle could not check its window" : "its window is still showing", Showing: why == null), 1, Wall, false);
            return With(answer, ("hiding", r.Hiding), ("reason", r.Hiding ? $"{reason}. {r.Reason}" : r.Reason), ("window", WinView()));
        }
        Publish(_last);
        return With(answer, ("window", WinView()));
    }
}
