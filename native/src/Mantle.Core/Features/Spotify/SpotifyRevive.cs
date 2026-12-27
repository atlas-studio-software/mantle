using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the card is told about a Spotify that closed, or was closed, for a game.
/// State: idle, waiting, starting, done, skipped, failed, closed, kept, closing, closefailed.</summary>
public sealed record SpotifyReviveView(string State = "idle", int Pid = 0, string Game = "", string Key = "", SpotifyExit? Exit = null,
    double? At = null, string? Why = null, string? ScanError = null, bool Mine = false, bool DryRun = false,
    bool On = true, bool CloseOn = true, string Text = "", string Plan = "")
{
    public JsonObject ToJson() => new()
    {
        ["state"] = State, ["game"] = Game, ["at"] = At, ["why"] = Why, ["scanError"] = ScanError, ["mine"] = Mine, ["dryRun"] = DryRun,
        ["on"] = On, ["closeOn"] = CloseOn, ["text"] = Text, ["plan"] = Plan,
    };
}

/// <summary>What the revive asks of the outside. Games and Running throw when the list cannot be read.</summary>
public sealed class SpotifyReviveIo
{
    public required Func<Task<IReadOnlyList<GameProc>>> Games { get; init; }
    public required Func<Task<IReadOnlyList<int>>> Running { get; init; }
    /// Start Spotify again, hidden and not playing -> ok, the reason when not, dry run.
    public required Func<string, Task<(bool Ok, string? Reason, bool DryRun)>> Relaunch { get; init; }
    public Func<bool> Enabled { get; init; } = () => true;
    public Func<bool> CloseEnabled { get; init; } = () => true;
    public Action<string> Log { get; init; } = _ => { };
    public Action<SpotifyReviveView> Changed { get; init; } = _ => { };
}

/// <summary>
/// A hidden Spotify that closed while a game ran is started again, hidden, once, after the game exits; one
/// Mantle closed for the game always comes back. Electron: _spotify-revive.js. A timer runs only while one is pending.
/// </summary>
public sealed class SpotifyRevive
{
    public const double PollMs = 15_000, SettleMs = 8_000;
    public const string Toggle = "Restart Spotify after games", CloseToggle = "Close Spotify while I game";

    readonly SpotifyReviveIo _io;
    readonly HostClock _clock;
    readonly HashSet<string> _doneFor = new(StringComparer.Ordinal);   // game sessions Spotify was already started again for
    HashSet<int> _session = new();                                     // the pids of the session last decided about
    SpotifyReviveView _v = new();
    IDisposable? _timer;
    int _gen;
    string _lastPollErr = "";

    public SpotifyRevive(SpotifyReviveIo io, HostClock clock) { _io = io; _clock = clock; }

    public bool Pending => _v.State is "waiting" or "starting";

    public SpotifyReviveView View
    {
        get
        {
            var x = _v with { On = _io.Enabled(), CloseOn = _io.CloseEnabled() };
            var (head, plan) = Words(x);
            return x with { Text = head, Plan = plan };
        }
    }

    public string Sig { get { var x = View; return string.Join('\u0001', x.State, x.On, x.CloseOn, x.Text, x.Plan); } }

    /// The log's words for an exit, or "" when it is unknown.
    public static string ExitWords(SpotifyExit? exit)
    {
        if (exit?.Code is not long code) return "";
        var c = unchecked((uint)code);
        var hex = "0x" + c.ToString("X8", CultureInfo.InvariantCulture);
        return c switch
        {
            0 => "it exited normally (exit code 0)",
            >= 0xC0000000 => $"it crashed (exit code {hex})",
            1 => "it was ended from outside (exit code 1, what a forced close leaves)",
            _ => $"exit code {c} ({hex})",
        };
    }

    /// The card's words for an exit: no codes.
    public static string ExitPlain(SpotifyExit? exit)
    {
        if (exit?.Code is not long code) return "";
        return unchecked((uint)code) switch
        {
            0 => "it closed normally",
            >= 0xC0000000 => "it crashed",
            1 => "something outside Spotify ended it",
            _ => "it closed with an error",
        };
    }

    public static (string Head, string Plan) Words(SpotifyReviveView v)
    {
        if (v.State == "idle") return ("", "");
        var g = v.Game.Length > 0 ? v.Game : "the game";
        if (v.State == "kept") return ($"Kept open: {v.Why}.", "");
        if (v.State == "closing") return ($"Closing Spotify for {g} to save memory…", "");
        if (v.State == "closefailed") return ($"Mantle could not close Spotify for {g}: {v.Why}.", "It stays open.");
        if (v.Mine)
        {
            var dry = v.DryRun ? " (dry run: nothing was closed)" : "";
            if (v.State == "waiting") return ($"Closed for {g} to save memory; it comes back when the game exits{dry}.", "It comes back hidden and not playing: press play then.");
            var mine = $"Mantle closed Spotify for {g} to save memory{dry}.";
            if (After(v, g) is string said) return (mine, said);
        }
        var ex = ExitPlain(v.Exit);
        var head = v.Game.Length > 0 ? $"Spotify closed while {g} was running{(ex.Length > 0 ? $": {ex}" : "")}."
            : !string.IsNullOrEmpty(v.ScanError) ? $"Spotify closed without being asked{(ex.Length > 0 ? $": {ex}" : "")}. Mantle couldn’t tell whether a game was running."
            : $"Spotify closed without being asked{(ex.Length > 0 ? $": {ex}," : ",")} and no game was running.";
        var plan = v.State switch
        {
            "waiting" => v.On ? $"Mantle starts it again, hidden, when {g} exits. Press play then." : $"“{Toggle}” is off, so it stays closed.",
            "closed" => "Mantle only starts it again on its own after a game. Start it from here.",
            _ => After(v, g) ?? "",
        };
        return (head, plan);
    }

    static string? After(SpotifyReviveView v, string g) => v.State switch
    {
        "starting" => $"{g} exited: starting Spotify again, hidden…",
        "done" => $"Mantle started it again, hidden, after {g} exited. Press play to carry on.",
        "skipped" => $"Not started again: {v.Why}.",
        "failed" => $"Mantle could not start it again: {v.Why}.",
        _ => null,
    };

    double Now => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    void Set(SpotifyReviveView v) { _v = v; _io.Changed(View); }
    void ClearTimer() { _timer?.Dispose(); _timer = null; }

    void Later(double ms, int g, Func<int, Task> fn)
    {
        ClearTimer();
        _timer = _clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timer = null; if (g == _gen) _ = Guarded(g, fn); });
    }

    async Task Guarded(int g, Func<int, Task> fn)
    {
        try { await fn(g); } catch (Exception e) { _io.Log($"the restart after the game threw: {PlatformWords.Trace(e)}"); }
    }

    static string KeyOf(IEnumerable<GameProc> list) => string.Join(",", list.Select(x => x.Pid).OrderBy(x => x));

    /// <summary>The watched hidden Spotify has exited.</summary>
    public async Task<SpotifyReviveView> Died(int pid, SpotifyExit? exit)
    {
        var g = ++_gen;
        ClearTimer();
        if (exit?.Code == null) exit = null;
        IReadOnlyList<GameProc> list = Array.Empty<GameProc>();
        string? scanError = null;
        try { list = await _io.Games(); } catch (Exception e) { scanError = PlatformWords.Why(e); }
        if (g != _gen) return View;
        var game = list.Count > 0 ? GameModePlan.GameLabel(list.Select(x => x.File)) : "";
        var ex = ExitWords(exit);
        var how = (exit?.AtMs is double at ? $" at {DateTimeOffset.FromUnixTimeMilliseconds((long)at).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)}" : "")
            + (ex.Length > 0 ? $"; {ex}" : "; no exit code was recorded");
        if (list.Count > 0)
        {
            Set(new SpotifyReviveView("waiting", pid, game, KeyOf(list), exit, Now));
            _io.Log($"the hidden Spotify (pid {pid}) closed while {game} was running{how}; {(_io.Enabled() ? "it is started again, hidden and not playing, when the game exits" : $"“{Toggle}” is off, so it stays closed")}");
            Later(PollMs, g, Poll);
        }
        else
        {
            Set(new SpotifyReviveView("closed", pid, Exit: exit, At: Now, ScanError: scanError));
            _io.Log($"the hidden Spotify (pid {pid}) closed without being asked{how}; {(scanError != null ? $"Mantle could not tell whether a game was running ({scanError})" : "no game was running")}, so it is not started again on its own");
        }
        return View;
    }

    async Task Poll(int g)
    {
        IReadOnlyList<GameProc> games;
        try { games = await _io.Games(); }
        catch (Exception e)
        {
            if (g != _gen) return;
            var msg = $"could not tell whether {_v.Game} still runs ({PlatformWords.Why(e)}); asking again in {PollMs / 1000:0} s";
            if (msg != _lastPollErr) { _lastPollErr = msg; _io.Log(msg); }
            Later(PollMs, g, Poll);
            return;
        }
        if (g != _gen) return;
        _lastPollErr = "";
        if (games.Count > 0) Later(PollMs, g, Poll); else Later(SettleMs, g, Finish);
    }

    async Task Finish(int g)
    {
        var game = _v.Game.Length > 0 ? _v.Game : "the game";
        var mine = _v.Mine;
        void Skip(string why) { Set(_v with { State = "skipped", Why = why }); _io.Log($"Spotify was not started again after {game} exited: {why}"); }

        // A game back within the settle time (a launcher handing over) is the same wait, not an exit.
        IReadOnlyList<GameProc> again = Array.Empty<GameProc>();
        try { again = await _io.Games(); } catch (Exception e) { _io.Log($"could not ask again whether {game} runs ({PlatformWords.Kind(e)}); the last answer was no"); }
        if (g != _gen) return;
        if (again.Count > 0) { Later(PollMs, g, Poll); return; }
        if (!mine && !_io.Enabled()) { Skip($"“{Toggle}” is off"); return; }
        if (_doneFor.Contains(_v.Key)) { Skip($"it was already started again once for this {game} session"); return; }
        IReadOnlyList<int> pids;
        try { pids = await _io.Running(); }
        catch (Exception e)
        {
            _io.Log($"the process list failed after {game}: {PlatformWords.Kind(e)}");
            if (g == _gen) Skip("Mantle couldn’t tell whether Spotify was already running");
            return;
        }
        if (g != _gen) return;
        if (pids.Count > 0) { Skip("Spotify is already running"); return; }
        _doneFor.Add(_v.Key);
        Set(_v with { State = "starting" });
        (bool Ok, string? Reason, bool DryRun) r;
        try { r = await _io.Relaunch($"after {game} exited"); } catch (Exception e) { r = (false, PlatformWords.Why(e), false); }
        if (g != _gen) return;
        if (r.Ok)
        {
            Set(_v with { State = "done", At = Now, Why = null });
            _io.Log($"started the hidden Spotify again after {game} exited ({(mine ? "Mantle closed it for the game" : "it closed during the game")}){(r.DryRun ? " [dry run]" : "")}; it is not playing until you press play");
        }
        else
        {
            var why = string.IsNullOrEmpty(r.Reason) ? "no reason given" : r.Reason;
            Set(_v with { State = "failed", Why = why });
            _io.Log($"Spotify could not be started again after {game} exited: {why}");
        }
    }

    /// The user started or quit Spotify, or it came back some other way: no restart is pending.
    public void Cancel(string why)
    {
        _gen++;
        ClearTimer();
        if (_v.State is "waiting" or "closed") _io.Log($"no restart after the game is pending any more: {why}");
        if (_v.State != "idle") Set(_v with { State = "idle", Mine = false, DryRun = false });
    }

    /// <summary>First: no pid of it was in the session last decided about (a second game joining is the same session).</summary>
    public (bool First, string Game, string Key) Session(IReadOnlyList<GameProc> list)
    {
        var first = !list.Any(x => _session.Contains(x.Pid));
        if (first) _session = new HashSet<int>();
        foreach (var x in list) _session.Add(x.Pid);
        return (first, GameModePlan.GameLabel(list.Select(x => x.File)), KeyOf(list));
    }

    /// Not closed; <paramref name="why"/> is the card's words after "Kept open: " (never a track name).
    public void Kept(string game, string why)
    {
        if (Pending) return;   // a death's reopen is pending: its words stay
        Restate(new SpotifyReviveView("kept", Game: game, Why: why));
    }

    public void Closing(string game) => Restate(new SpotifyReviveView("closing", Game: game));
    public void CloseFailed(string game, string why) => Restate(new SpotifyReviveView("closefailed", Game: game, Why: why));

    /// Mantle closed its Spotify for the game: the same wait as a death, whatever the restart toggle says.
    public void Closed(int pid, string game, string key, bool dryRun = false)
    {
        Restate(new SpotifyReviveView("waiting", pid, game, key, Mine: true, DryRun: dryRun));
        Later(PollMs, _gen, Poll);
    }

    void Restate(SpotifyReviveView v) { _gen++; ClearTimer(); Set(v with { At = Now }); }

    /// Game mode woke Mantle (the last game exited): a pending reopen asks now; stale words go.
    public void GameOver()
    {
        if (_v.State == "waiting") Later(0, _gen, Poll);
        else if (_v.State is "kept" or "closefailed") Set(_v with { State = "idle", Mine = false, DryRun = false });
    }

    /// Spotify is connected again: the words about its death have done their job ("done" stays).
    public void Seen() { if (_v.State is "closed" or "skipped" or "failed") Set(_v with { State = "idle" }); }

    public void Stop() { _gen++; ClearTimer(); }

    /// A toggle changed: the card's words follow it at once.
    public void Toggled() => Set(_v);
}
