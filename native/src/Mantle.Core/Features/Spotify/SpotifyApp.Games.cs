using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// "Close Spotify while I game": when a known game starts, Mantle's own Spotify is closed if nothing plays, and started
/// again, hidden and not playing, after the game (<see cref="SpotifyRevive"/>). It is kept open, and that is said, when
/// music plays, when that cannot be read, or when it is not Mantle's. Once per game; never forced.
/// </summary>
public sealed partial class SpotifyApp
{
    bool _gameBusy;

    static JsonObject Act(string action, string? game = null, string? reason = null, bool ok = true) =>
        new() { ["ok"] = ok, ["action"] = action, ["game"] = game, ["reason"] = reason };
    static string Said(bool? x) => x == null ? "unknown" : x.Value ? "playing" : "not playing";

    /// Mantle rests for a game (or wakes after it).
    public async Task<JsonObject> GameRest(bool on, string? why = null)
    {
        var because = string.IsNullOrEmpty(why) ? on ? "a game runs" : "the game exited" : why;
        if (!on) { _revive.GameOver(); return Act("wake"); }
        if (!_p.CloseOn())
        {
            Log($"a game started ({because}): “{SpotifyRevive.CloseToggle}” is off, so Spotify is left alone");
            return Act("off");
        }
        if (_gameBusy) return Act("busy");
        _gameBusy = true;
        try { return await CloseForGame(because, _clock.NowMs); }
        finally { _gameBusy = false; }
    }

    async Task<JsonObject> CloseForGame(string why, double t0)
    {
        IReadOnlyList<GameMode.GameProc> list;
        try { list = await _proc.Games(); }
        catch (Exception e)
        {
            Log($"a game started ({why}), but Mantle could not tell which ({PlatformWords.Kind(e)}); Spotify is left alone");
            return Act("noscan", null, PlatformWords.Why(e), ok: false);
        }
        if (list.Count == 0) return Act("nogame");                    // game mode by hand, no known game
        var s = _revive.Session(list);
        var game = s.Game == "" ? "the game" : s.Game;
        if (!s.First) return Act("same", game);
        JsonObject Keep(string reason, string? logWhy = null)
        {
            _revive.Kept(game, reason);
            Log($"Spotify was kept open for {game}: {logWhy ?? reason}");
            return Act("kept", game, reason);
        }
        var pid = Mine && (_win!.State is "hidden" or "shown" or "hiding" || _win is { State: "failed", Own: true }) ? _win.Pid : 0;
        if (pid == 0)
        {
            IReadOnlyList<int> pids;
            try { pids = await _proc.Running(); }
            catch (Exception e) { return Keep("Mantle couldn’t tell whether Spotify was running", $"the process list failed ({PlatformWords.Why(e)})"); }
            if (pids.Count == 0)
            {
                Log($"{game} started: Spotify is not running, so there is nothing to close");
                return Act("notrunning", game);
            }
            return Keep($"this Spotify was not started by Mantle, so Mantle leaves it alone while {game} runs", $"{pids.Count} Spotify process{(pids.Count == 1 ? "" : "es")}, none started by Mantle");
        }
        if (_starting || _quitting) return Keep($"Spotify was being started or quit when {game} started");
        var st = await Page("state", null, _t.Eval, quiet: true);
        bool? media;
        try { media = _p.MediaPlaying(); } catch (Exception e) { Detail("the media session was not read", PlatformWords.Kind(e)); media = null; }
        bool? own = Ok(st) && SpotifyRules.At(st, "player") is JsonObject p ? SpotifyRules.Bool(p, "hasItem") && !SpotifyRules.Bool(p, "paused") : null;
        if (own == true || media == true) return Keep($"music was playing when {game} started", $"music was playing (Spotify: {Said(own)}, media session: {Said(media)})");
        if (own == null)
            return Keep($"Mantle couldn’t tell whether music was playing when {game} started",
                $"whether music plays is unknown (Spotify: {SpotifyRules.Scrub(SpotifyRules.Text(st, "detail") ?? Reason(st) ?? "Spotify gave no answer", 160)}; media session: {Said(media)})");
        // Quit, restarted or turned off while Spotify was asked.
        if (_starting || _quitting || !Mine || _win!.Pid != pid) return Keep($"Spotify was being started or quit when {game} started");
        _revive.Closing(game);
        var r = await CloseMine(pid, game);
        var took = SpotifyTrim.N(_clock.NowMs - t0);
        if (r.Failed != null)
        {
            _revive.CloseFailed(game, r.Short!);
            Log($"Spotify (pid {pid}) could NOT be closed for {game} ({took} ms): {r.Failed}");
            return Act("failed", game, r.Failed, ok: false);
        }
        _revive.Closed(pid, game, s.Key, _p.DryRun);
        Log($"closed the {(r.Shown ? "showing" : "hidden")} Spotify (pid {pid}) for {game} in {took} ms{(_p.DryRun ? " [dry run]" : "")}: nothing was playing; via {r.Via}; it is started again, hidden and not playing, when the game exits");
        return With(Act("closed", game), ("dryRun", _p.DryRun));
    }

    /// Spotify's own quit, then a close request to that one tree. Never forced.
    async Task<(bool Shown, string Via, string? Failed, string? Short)> CloseMine(int pid, string game)
    {
        var shown = _win?.State == "shown";
        if (_p.DryRun) return (shown, $"dry run: would quit Spotify (its own LifecycleAPI.shutdown, then taskkill /PID {pid} /T without /F)", null, null);
        _quitting = true;
        var ep = _epoch;
        try
        {
            var v = await Page("quit", null, _t.Eval, quiet: true);
            var how = OwnQuit(v);
            if (!Ok(v) || !await Gone(p => p == pid, _t.CloseWait, 150))
            {
                // Turned off while it waited: Windows is not asked any more (Electron still does).
                if (ep != _epoch) return (shown, how, "the Spotify queue was turned off meanwhile, so Mantle left it open", "the Spotify queue was turned off meanwhile");
                var err = await Each(new[] { pid }, _proc.ClosePid);
                how = $"{(Ok(v) ? "Spotify did not quit by itself" : how)}, so Windows asked pid {pid} to close (taskkill /PID /T without /F{err})";
                if (!await Gone(p => p == pid, _t.CloseWait, 150))
                {
                    await LookQuietly();
                    return (shown, how, $"it is still running after {how}, and Mantle does not force it closed",
                        Ok(v) ? "it ignored its own quit and a close request" : "its own quit was unavailable and it ignored a close request");
                }
            }
            ClosedTree($"Spotify was closed for {game}");
            Publish(new Now(false, "notrunning", $"Spotify is not running: Mantle closed it for {game} to save memory"));
            return (shown, how, null, null);
        }
        finally { _quitting = false; }
    }
}
