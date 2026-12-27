using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>Quit and Restart: one Spotify tree, by its main pid, and never by image name.</summary>
public sealed partial class SpotifyApp
{
    sealed record Tree(bool None, IReadOnlyList<int> Roots, IReadOnlyCollection<int> All, string Who, string? Reason);
    sealed record Closed(bool Ok, string Via, bool None = false, bool Forced = false, double WaitedMs = 0, string? Detail = null, string? Reason = null);

    static string Pids(int pid) => SpotifyRules.PidWords(new[] { pid });
    static Tree Unknown(string reason) => new(false, Array.Empty<int>(), Array.Empty<int>(), "", reason);

    async Task<Tree> MainSpotify()
    {
        IReadOnlyList<int> pids;
        try { pids = await _proc.Running(); }
        catch (Exception e) { return Unknown($"Mantle could not list Spotify’s processes ({PlatformWords.Why(e)})"); }
        if (pids.Count == 0) return new Tree(true, pids, pids, "", null);
        if (_win is { Pid: > 0 } w)
        {
            if (pids.Contains(w.Pid)) return new Tree(false, new[] { w.Pid }, new[] { w.Pid }, $"the Spotify Mantle {(w.Adopted ? "took over" : "started")}", null);
            Log($"the Spotify Mantle started (pid {w.Pid}) is not running any more; looking for the main Spotify process instead");
        }
        IReadOnlyList<SpotifyProc> rows;
        try { rows = await _proc.List(); }
        catch (Exception e) { return Unknown($"Mantle could not find its main process ({PlatformWords.Why(e)})"); }
        var roots = SpotifyRules.Roots(rows).Select(p => p.Pid).ToList();
        if (roots.Count == 0) return Unknown($"Mantle could not find its main process among {SpotifyRules.PidWords(pids.Take(8).ToList())}");
        return new Tree(false, roots, roots.SelectMany(r => SpotifyRules.Tree(rows, r)).ToHashSet(),
            roots.Count == 1 ? "the main Spotify process" : $"the {roots.Count} main Spotify processes", null);
    }

    /// Wait until <paramref name="mine"/> matches no running Spotify. A list that cannot be read is never taken as "gone".
    async Task<bool> Gone(Func<int, bool> mine, double ms, double step)
    {
        var until = _clock.NowMs + ms;
        while (_clock.NowMs < until)
        {
            await Delay(Math.Min(step, _t.Poll));
            if (await RunningOrNull() is { } now && !now.Any(mine)) return true;
        }
        return false;
    }

    static string OwnQuit(JsonObject v) => Ok(v) ? "Spotify’s own LifecycleAPI.shutdown"
        : $"Spotify’s own quit was unavailable ({SpotifyRules.Clip(string.IsNullOrEmpty(Reason(v)) ? "no answer" : Reason(v), 100)})";

    async Task<string> Each(IReadOnlyList<int> pids, Func<int, Task<string?>> act)
    {
        var errs = new List<string>();
        foreach (var pid in pids)
        {
            string? err;
            try { err = await act(pid); } catch (Exception e) { err = PlatformWords.Why(e); }
            if (err != null) errs.Add($"{Pids(pid)}: {SpotifyRules.Clip(err, 100)}");
        }
        return errs.Count == 0 ? "" : ": " + string.Join("; ", errs);
    }

    /// <summary>Spotify's own quit; then a close request to the main pid's tree; and only if that tree still runs after both,
    /// that same tree is forced closed. Without a main pid nothing is closed by process id.</summary>
    async Task<Closed> CloseByPid()
    {
        var t0 = _clock.NowMs;
        var m = await MainSpotify();
        if (m.None) return new Closed(true, "Spotify was not running", None: true);
        var known = m.Roots.Count > 0;
        Task<bool> Left(double ms) => Gone(p => !known || m.All.Contains(p), ms, 300);
        var v = await Page("quit", null, _t.Eval, quiet: true);
        var own = OwnQuit(v);
        var words = SpotifyRules.PidWords(m.Roots);
        if (Ok(v) && await Left(_t.CloseWait)) return new Closed(true, own + (known ? $" ({words})" : ""));
        if (!known)
            return new Closed(false, own, Detail: $"{(Ok(v) ? $"it did not quit by itself in {SpotifyRules.Secs(_clock.NowMs - t0)}" : own)}, and {m.Reason}, so Mantle closed nothing by process id",
                Reason: "Spotify didn’t quit, and Mantle couldn’t tell which program to close. Quit it from its own window");
        var errs = await Each(m.Roots, _proc.ClosePid);
        var asked = $"{(Ok(v) ? "Spotify did not quit by itself, so " : $"{own}, so ")}Windows asked {m.Who} ({words}) to close (taskkill /PID /T without /F{errs})";
        if (await Left(_t.ForceAfter)) return new Closed(true, asked);
        var waited = _clock.NowMs - t0;
        var kerrs = await Each(m.Roots, _proc.KillPid);
        var via = $"{asked}; it was still running {SpotifyRules.Secs(waited)} after the first ask, so Mantle forced that tree closed (taskkill /PID /T /F{kerrs})";
        if (await Left(_t.ForceWait)) return new Closed(true, via, Forced: true, WaitedMs: waited);
        return new Closed(false, via, Forced: true, WaitedMs: waited, Detail: $"still running after taskkill /PID /T /F on {words}{kerrs}",
            Reason: "Spotify is still running even after Mantle forced it to close. Try again, or end it in Task Manager");
    }

    /// The tree Mantle knew is gone: no connection, retry, watch or window record is left pointing at it.
    void ClosedTree(string why)
    {
        _link.Drop(why);
        ClearHideRetry();
        _watch.Stop(why);
        _win = null;
    }

    static string Is(Closed c) => c.None ? "it was not running" : $"it is closed{(c.Forced ? " (FORCED)" : "")}";

    public async Task<JsonObject> Quit()
    {
        if (_p.DryRun)
            return Dry($"dry run: would quit Spotify (its own LifecycleAPI.shutdown, then taskkill /PID <its main pid> /T without /F, forced only if it is still running {SpotifyRules.Secs(_t.ForceAfter)} later)");
        if (_quitting) return No("busy", "Spotify is already being quit");
        _quitting = true;
        _revive.Cancel("Spotify was quit from the card");
        try
        {
            var c = await CloseByPid();
            Log($"quit Spotify: {(c.Ok ? Is(c) : "it is STILL running")} ({c.Via})");
            if (!c.Ok)
            {
                if (c.Detail != null) Log($"quit Spotify: {SpotifyRules.Scrub(c.Detail)}");
                _link.Drop("Spotify did not quit");
                await LookQuietly();
                return With(No("error", c.Reason), ("forced", c.Forced));
            }
            ClosedTree("Spotify was quit from the card");
            Publish(new Now(false, "notrunning", SpotifyRules.NotRunning));
            return new JsonObject
            {
                ["ok"] = true, ["via"] = c.Via, ["forced"] = c.Forced,
                ["note"] = c.Forced ? $"Spotify didn’t quit on its own within {SpotifyRules.Secs(c.WaitedMs)}, so Mantle closed it. Spotify is closed." : null,
            };
        }
        finally { _quitting = false; }
    }

    async Task LookQuietly()
    {
        try { await Look(); } catch (Exception e) { Detail("the status check failed", PlatformWords.Kind(e)); }
    }

    /// Close the running Spotify and start it with the port. Playback stops: the card says so first.
    public async Task<JsonObject> Restart()
    {
        if (_starting) return No("starting", "Spotify is already being restarted");
        if (!_proc.Exists(_p.Exe)) { await StatusFromClosed(); return No(_last.State, _last.Reason); }
        if (_p.DryRun)
            return Dry($"dry run: would close Spotify by its main pid (its own quit, then taskkill /PID /T without /F, forced only if it is still running {SpotifyRules.Secs(_t.ForceAfter)} later) and start {_p.Exe} {SpotifyRules.Flag}");
        if (_quitting) return No("busy", "Spotify is being quit right now, so it was not restarted");
        _revive.Cancel("Spotify was restarted from the card");
        _starting = true;
        var ep = _epoch;
        try
        {
            bool wasVisible;
            try { wasVisible = await _proc.Visible(); }
            catch (Exception e) { Detail("the window check failed", PlatformWords.Kind(e)); wasVisible = true; }
            Publish(new Now(false, "starting", "Closing Spotify…"));
            var c = await CloseByPid();
            Log($"restart Spotify: {(c.Ok ? Is(c) : "it is STILL running, so it was not started again")} ({c.Via})");
            if (!c.Ok)
            {
                if (c.Detail != null) Log($"restart Spotify: {SpotifyRules.Scrub(c.Detail)}");
                _starting = false;
                return With(await StatusAfter(c.Reason!), ("forced", c.Forced));
            }
            if (!c.None) ClosedTree("Spotify was restarted from the card");
            await Delay(400);
            var r = await StartWithPort(wasVisible ? Array.Empty<string>() : new[] { "--minimized" }, "Restarting", false);
            var closeNote = c.Forced ? $"Spotify didn’t close on its own within {SpotifyRules.Secs(c.WaitedMs)}, so Mantle closed it before starting it again" : "";
            if (!Ok(r) && closeNote != "") r["reason"] = $"{Reason(r)}. Before that: {closeNote}";
            var note = string.Join(". ", new[] { closeNote, SpotifyRules.Text(r, "note") }.Where(x => !string.IsNullOrEmpty(x)));
            return With(r, ("forced", c.Forced), ("note", note == "" ? null : note));
        }
        catch (Exception e)
        {
            _starting = false;
            Detail("the restart threw", PlatformWords.Kind(e));
            return ep == _epoch ? await StatusAfter("Mantle couldn’t restart Spotify. Try again") : No("off", SpotifyRules.TurnedOff);
        }
    }
}
