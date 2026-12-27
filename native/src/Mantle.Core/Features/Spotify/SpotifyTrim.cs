using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>One process of the hidden Spotify and what it holds, in MB.</summary>
public sealed record SpotifyPart(int Pid, double Mb);

/// <summary>How a watched Spotify ended: its exit code and when (ms since 1970), where the helper knows them.</summary>
public sealed record SpotifyExit(long? Code, double? AtMs);

/// <summary>The helper's reading of the hidden Spotify's process tree (spotify.mem).</summary>
public sealed record SpotifyMem(bool Running, string? Why = null, string? Created = null, int Visible = 0, double Mb = 0,
    IReadOnlyList<SpotifyPart>? Procs = null, SpotifyExit? Exit = null);

/// <summary>The processes with an active audio session. <see cref="Pids"/> null = unknown, with the reason.</summary>
public sealed record SpotifyAudio(IReadOnlyList<int>? Pids, string? Reason = null);

/// <summary>What a trim did (spotify.trim).</summary>
public sealed record SpotifyTrimmed(int Count, double BeforeMb = 0, double AfterMb = 0, IReadOnlyList<(int Pid, string Why)>? Refused = null);

/// <summary>A failed Spotify call with the short code Electron gives it ("old" = the helper has no such verb).</summary>
public sealed class SpotifyException : Exception, ISaid
{
    public SpotifyException(string message, string? code = null) : base(message) { Code = code; }
    public string? Code { get; }
}

/// <summary>The trim's numbers. Electron's, _spotify-trim.js.</summary>
public sealed record SpotifyTrimConfig(double AboveMb = SpotifyTrim.AboveMb, double TickMs = 30_000, double FirstDelayMs = 8000,
    double MinGapMs = 120_000, double MaxGapMs = 600_000, double RefillMs = 60_000, int FastInARow = 2, double CalmMs = 600_000,
    double MinGainMb = 20);

public sealed record SpotifyTrimState(double GapMs, double? LastTrimAt = null, bool Pending = false, int Fast = 0,
    double? CalmSince = null, int Trims = 0);

/// <summary>One reading. <see cref="AudioPids"/> null = who plays the audio is unknown.</summary>
public sealed record SpotifyReading(double Mb, IReadOnlyList<SpotifyPart> Procs, IReadOnlyList<int>? AudioPids, int Root = 0);

/// <summary><see cref="Why"/>: under, gap, audio, nothing or over (over = trim now).</summary>
public sealed record SpotifyTrimStep(SpotifyTrimState State, bool Trim, IReadOnlyList<int> Skip, string Why, double GainMb,
    IReadOnlyList<string> Notes);

/// <summary>
/// When the hidden Spotify's memory is handed back to Windows. Pure: one reading in, one decision out.
/// The main process and whatever plays the audio are never trimmed.
/// </summary>
public static class SpotifyTrim
{
    public const double AboveMb = 400;

    public static SpotifyTrimState Fresh(SpotifyTrimConfig cfg) => new(cfg.MinGapMs);

    public static SpotifyTrimState AfterTrim(SpotifyTrimState s, double now) => s with { LastTrimAt = now, Pending = true, Trims = s.Trims + 1 };

    public static SpotifyTrimStep Step(SpotifyTrimState s, SpotifyReading r, double now, SpotifyTrimConfig c)
    {
        var notes = new List<string>();
        var over = r.Mb > c.AboveMb;

        // How fast did the last trim refill? Decided by the first reading that tells.
        if (s.Pending)
        {
            var since = now - (s.LastTrimAt ?? now);
            if (over && since <= c.RefillMs)
            {
                s = s with { Pending = false, Fast = s.Fast + 1 };
                if (s.Fast >= c.FastInARow)
                {
                    var gap = Math.Min(s.GapMs * 2, c.MaxGapMs);
                    if (gap != s.GapMs)
                        notes.Add($"back-off: Spotify was back over {N(c.AboveMb)} MB within {N(Math.Round(c.RefillMs / 1000))} s of {c.FastInARow} trims in a row, so trims now wait at least {Mins(gap)} (was {Mins(s.GapMs)})");
                    s = s with { Fast = 0, GapMs = gap };
                }
            }
            else if (since > c.RefillMs) s = s with { Pending = false, Fast = 0 };
        }

        if (!over)
        {
            var calm = s.CalmSince ?? now;
            s = s with { CalmSince = calm };
            if (s.GapMs > c.MinGapMs && now - calm >= c.CalmMs)
            {
                notes.Add($"back-off reset: under {N(c.AboveMb)} MB for {Mins(c.CalmMs)}, so trims may run every {Mins(c.MinGapMs)} again (was {Mins(s.GapMs)})");
                s = s with { GapMs = c.MinGapMs, Fast = 0 };
            }
            return new(s, false, Array.Empty<int>(), "under", 0, notes);
        }
        s = s with { CalmSince = null };
        if (s.LastTrimAt is double last && now - last < s.GapMs) return new(s, false, Array.Empty<int>(), "gap", 0, notes);
        if (r.AudioPids == null) return new(s, false, Array.Empty<int>(), "audio", 0, notes);
        var skip = r.Procs.Where(p => r.AudioPids.Contains(p.Pid) || (r.Root != 0 && p.Pid == r.Root)).Select(p => p.Pid).ToList();
        var gain = r.Procs.Where(p => !skip.Contains(p.Pid)).Sum(p => p.Mb);
        return gain < c.MinGainMb ? new(s, false, skip, "nothing", gain, notes) : new(s, true, skip, "over", gain, notes);
    }

    internal static string N(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
    internal static string Mins(double ms) => (ms / 60000).ToString("0.#", CultureInfo.InvariantCulture) + " min";
}

/// <summary>The last trim, for the card. <see cref="Text"/> is the sentence it shows.</summary>
public sealed record SpotifyLastTrim(double At, bool Ok, string Text, double BeforeMb, double? AfterMb = null);

/// <summary>What the memory watch says. State: off, watching, stopped, unavailable.</summary>
public sealed record SpotifyTrimView(string State = "off", string? Reason = null, int Root = 0, double? Mb = null, double? At = null,
    double? AboveMb = null, double GapMs = 120_000, int Trims = 0, SpotifyLastTrim? LastTrim = null, string? Note = null, string? Error = null)
{
    public JsonObject ToJson() => new()
    {
        ["state"] = State, ["reason"] = Reason, ["root"] = Root, ["mb"] = Mb, ["at"] = At, ["aboveMB"] = AboveMb, ["gapMs"] = GapMs,
        ["trims"] = Trims, ["note"] = Note, ["error"] = Error,
        ["lastTrim"] = LastTrim == null ? null : new JsonObject
        {
            ["at"] = LastTrim.At, ["ok"] = LastTrim.Ok, ["text"] = LastTrim.Text, ["beforeMB"] = LastTrim.BeforeMb, ["afterMB"] = LastTrim.AfterMb,
        },
    };
}

/// <summary>What the watch asks of the outside. Read, Audio and Trim may throw <see cref="SpotifyException"/>.</summary>
public sealed class SpotifyTrimIo
{
    public required Func<int, string?, Task<SpotifyMem>> Read { get; init; }
    public required Func<Task<SpotifyAudio>> Audio { get; init; }
    public required Func<int, string?, IReadOnlyList<int>, Task<SpotifyTrimmed>> Trim { get; init; }
    /// The feature setting, asked at every tick.
    public Func<double> AboveMb { get; init; } = () => SpotifyTrim.AboveMb;
    public Action<string> Log { get; init; } = _ => { };
    public Action<SpotifyTrimView> Changed { get; init; } = _ => { };
    public Action Shown { get; init; } = () => { };
    public Action<string> Unavailable { get; init; } = _ => { };
    /// The watched Spotify EXITED (pid, the helper's words, how it ended).
    public Action<int, string, SpotifyExit?> Exited { get; init; } = (_, _, _) => { };
}

/// <summary>Watches ONE hidden Spotify: a reading every 30 s, only while it is hidden. Nothing runs otherwise.</summary>
public sealed class SpotifyTrimWatch
{
    readonly SpotifyTrimIo _io;
    readonly HostClock _clock;
    readonly SpotifyTrimConfig _cfg;
    SpotifyTrimState _s;
    IDisposable? _timer;
    string? _created;
    bool _busy;
    int _gen;
    string _lastErr = "", _lastAudioErr = "";

    public SpotifyTrimWatch(SpotifyTrimIo io, HostClock clock, SpotifyTrimConfig? cfg = null)
    {
        _io = io;
        _clock = clock;
        _cfg = cfg ?? new SpotifyTrimConfig();
        _s = SpotifyTrim.Fresh(_cfg);
    }

    public int Root { get; private set; }
    public string? Created => _created;
    public SpotifyTrimView View { get; private set; } = new();

    /// What the card needs pushed: everything but the number that moves every 30 s.
    public string Sig => string.Join('\u0001', View.State, View.Reason, View.Trims, View.LastTrim?.At, View.GapMs, View.Note, View.Error, View.AboveMb);

    double Now => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    SpotifyTrimConfig Cfg
    {
        get
        {
            var n = _io.AboveMb();
            return _cfg with { AboveMb = double.IsFinite(n) && n >= 50 ? Math.Round(n) : SpotifyTrim.AboveMb };
        }
    }

    void Set(SpotifyTrimView v, bool changed) { View = v; if (changed) _io.Changed(v); }

    void Schedule(double ms, int g)
    {
        _timer?.Dispose();
        _timer = _clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timer = null; if (g == _gen) _ = Guarded(g); });
    }

    async Task Guarded(int g)
    {
        try { await Tick(g); }
        catch (Exception e) { _io.Log($"the memory watch threw: {PlatformWords.Trace(e)}"); if (g == _gen) Schedule(_cfg.TickMs, g); }
    }

    /// <summary>Watch this Spotify. <paramref name="created"/> is its start time as the helper writes it, when known;
    /// otherwise the first reading supplies it. Every call passes it on, so a reused pid is refused.</summary>
    public bool Start(int pid, string? why = null, string? created = null)
    {
        if (pid <= 0) return false;
        if (View.State == "watching" && Root == pid) return true;
        _gen++;
        Root = pid;
        _created = string.IsNullOrEmpty(created) ? null : created;
        var c = Cfg;
        _s = SpotifyTrim.Fresh(c);
        _lastErr = _lastAudioErr = "";
        Set(new SpotifyTrimView("watching", Root: pid, AboveMb: c.AboveMb, GapMs: _s.GapMs), true);
        _io.Log($"watching the hidden Spotify’s memory (pid {pid}{(string.IsNullOrEmpty(why) ? "" : $", {why}")}): trimmed when over {SpotifyTrim.N(c.AboveMb)} MB, checked every {SpotifyTrim.N(Math.Round(c.TickMs / 1000))} s, at most once per {SpotifyTrim.Mins(c.MinGapMs)}");
        Schedule(c.FirstDelayMs, _gen);
        return true;
    }

    public void Stop(string? why = null)
    {
        _gen++;
        _timer?.Dispose();
        _timer = null;
        if (View.State != "watching") return;
        _io.Log($"stopped watching the hidden Spotify’s memory: {why ?? "asked to"}");
        Set(View with { State = "stopped", Reason = why }, true);
    }

    public Task TickNow() => View.State == "watching" ? Tick(_gen) : Task.CompletedTask;

    async Task Tick(int g)
    {
        if (g != _gen) return;
        // An older watch's read still hangs (Stop, then Start, within its time-out): this check is put off, never dropped,
        // else the card says "watching" with no timer left. Electron drops it (_spotify-trim.js#tick).
        if (_busy) { Schedule(_cfg.TickMs, g); return; }
        _busy = true;
        try
        {
            SpotifyMem r;
            try { r = await _io.Read(Root, _created); }
            catch (Exception e)
            {
                if (g != _gen) return;
                if (e is SpotifyException { Code: "old" })
                {
                    const string old = "Mantle’s helper is older than this Mantle, so Spotify’s memory isn’t watched. Restart Mantle to update it";
                    _io.Log($"{old} ({PlatformWords.Kind(e)})");
                    _gen++;
                    Set(View with { State = "unavailable", Reason = old }, true);
                    _io.Unavailable(old);
                    return;
                }
                var msg = $"could not read the hidden Spotify’s memory: {PlatformWords.Why(e)}";
                if (msg != _lastErr) { _lastErr = msg; _io.Log(msg); }
                Set(View with { Error = "Mantle couldn’t read Spotify’s memory just now; it tries again in 30 s" }, true);
                Schedule(_cfg.TickMs, g);
                return;
            }
            if (g != _gen) return;
            if (_lastErr.Length > 0) { _lastErr = ""; Set(View with { Error = null }, true); }
            if (!r.Running) { Gone(r); return; }
            _created ??= string.IsNullOrEmpty(r.Created) ? null : r.Created;
            if (r.Visible > 0) { Stop("Spotify’s window is showing"); _io.Shown(); return; }

            // Who plays the audio is only asked when a trim could follow: a quiet tick is ONE helper call.
            var c = Cfg;
            var au = new SpotifyAudio(Array.Empty<int>());
            if (r.Mb > c.AboveMb)
            {
                try { au = await _io.Audio(); } catch (Exception e) { au = new SpotifyAudio(null, PlatformWords.Why(e)); }
                if (g != _gen) return;
            }
            var now = Now;
            var d = SpotifyTrim.Step(_s, new SpotifyReading(r.Mb, r.Procs ?? Array.Empty<SpotifyPart>(), au.Pids, Root), now, c);
            _s = d.State;
            foreach (var n in d.Notes) _io.Log(n);
            var above = SpotifyTrim.N(c.AboveMb);
            string? note = null;
            if (d.Why == "audio")
            {
                note = $"over {above} MB but not trimmed: Mantle couldn’t tell which part of Spotify plays the audio";
                var line = $"{note} ({au.Reason ?? "no answer"})";
                if (line != _lastAudioErr) { _lastAudioErr = line; _io.Log(line); }
            }
            else _lastAudioErr = "";
            if (d.Why == "nothing") note = $"over {above} MB, but {SpotifyTrim.N(r.Mb - d.GainMb)} MB of it is the process playing the audio, which is never trimmed while music plays";
            Set(View with { Mb = r.Mb, At = now, AboveMb = c.AboveMb, GapMs = _s.GapMs, Note = note },
                d.Notes.Count > 0 || note != View.Note || c.AboveMb != View.AboveMb);

            if (d.Trim)
            {
                await TrimOnce(g, r, d, now);
                if (g != _gen) return;
            }
            Schedule(_cfg.TickMs, g);
        }
        finally { _busy = false; }
    }

    void Gone(SpotifyMem r)
    {
        var was = Root;
        // The helper's words name the pid: they go to the log, the card gets the plain ones.
        if (!string.IsNullOrEmpty(r.Why)) _io.Log($"the memory read says: {r.Why}");
        var exited = r.Why != null && r.Why.Contains("has exited", StringComparison.Ordinal);
        Stop(exited ? "Spotify closed" : "Spotify isn’t running");
        if (exited) _io.Exited(was, r.Why!, r.Exit);
    }

    async Task TrimOnce(int g, SpotifyMem r, SpotifyTrimStep d, double now)
    {
        _s = SpotifyTrim.AfterTrim(_s, now);
        SpotifyTrimmed? t = null;
        string? err = null;
        try { t = await _io.Trim(Root, _created, d.Skip); } catch (Exception e) { err = PlatformWords.Why(e); }
        if (g != _gen) return;
        if (err != null || t == null || t.Count == 0)
        {
            var why = err ?? (t?.Refused is { Count: > 0 } no ? string.Join(", ", no.Select(x => $"{x.Pid} ({x.Why})")) : "nothing was trimmed");
            _io.Log($"the memory trim failed at {SpotifyTrim.N(r.Mb)} MB: {why}");
            Set(View with { Trims = _s.Trims, LastTrim = new(now, false, "The memory trim didn’t work this time; Windows may have refused it", r.Mb) }, true);
            return;
        }
        var sizes = $"rimmed the hidden Spotify: {SpotifyTrim.N(t.BeforeMb)} MB → {SpotifyTrim.N(t.AfterMb)} MB of RAM";
        var left = d.Skip.Count > 0 ? $"; left alone: pid {string.Join(", ", d.Skip)} (Spotify's main process and whatever plays the audio)" : "";
        _io.Log($"t{sizes} ({t.Count} process{(t.Count == 1 ? "" : "es")}{left})");
        Set(View with
        {
            Trims = _s.Trims, Mb = t.AfterMb,
            LastTrim = new(now, true, $"T{sizes}{(d.Skip.Count > 0 ? "; the part playing the audio was left alone" : "")}", t.BeforeMb, t.AfterMb),
        }, true);
    }
}
