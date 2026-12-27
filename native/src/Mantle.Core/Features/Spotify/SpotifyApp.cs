using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the service is built from. Everything that reaches outside this process is here, so a test passes doubles.</summary>
public sealed class SpotifyAppParts
{
    public required ISpotifyWire Wire { get; init; }
    public required ISpotifyProc Proc { get; init; }
    /// Where the Spotify Mantle can start is installed.
    public required string Exe { get; init; }
    /// A picture's type and bytes. Throws, or answers null, when it did not load.
    public Func<string, Task<(string Type, byte[] Bytes)?>> Art { get; init; } = _ => Task.FromResult<(string, byte[])?>(null);
    public SpotifyTimes Times { get; init; } = new();
    public SpotifyTrimConfig? Watch { get; init; }
    public Action<string> Log { get; init; } = _ => { };
    /// The card's state changed.
    public Action<JsonObject> Status { get; init; } = _ => { };
    public Func<bool> ReviveOn { get; init; } = () => true;
    public Func<bool> CloseOn { get; init; } = () => true;
    public Func<double> TrimAboveMb { get; init; } = () => SpotifyTrim.AboveMb;
    /// Whether Windows says that Spotify plays; null when it cannot be told.
    public Func<bool?> MediaPlaying { get; init; } = () => null;
    /// A test run: says what it would do to Spotify, and does nothing.
    public bool DryRun { get; init; }
}

/// <summary>
/// The Spotify behind the now-playing card (_spotify-app.js): one state, told when it changes; every command answers
/// {ok, state, reason} with a reason in plain words. The raw errors go to the log only. Host thread only; nothing runs
/// at rest except the memory watch of a Spotify that Mantle itself hid.
/// </summary>
public sealed partial class SpotifyApp
{
    /// <summary>The state of the connection. <see cref="State"/>: checking | connected | starting | loading | notrunning |
    /// noport | noinstall | portbusy | internals | error.</summary>
    sealed record Now(bool Ok, string State, string? Reason, string? Via = null, JsonNode? Caps = null, string? Version = null);

    /// <summary>The window of the Spotify Mantle started: hidden | shown | hiding | failed. Null when Mantle holds none
    /// (a Spotify the user opened is never hidden).</summary>
    sealed record Win(string State)
    {
        public string? How { get; init; }
        public string? Reason { get; init; }
        public int Pid { get; init; }
        public string? Created { get; init; }
        public double? Since { get; init; }
        public string? Source { get; init; }
        public double At { get; init; }
        public double SettleUntil { get; init; }
        public bool Own { get; init; }
        public bool GaveUp { get; init; }
        public bool Handover { get; init; }
        public bool TakeOverFailed { get; init; }
        public bool Adopted { get; init; }
        public int Tries { get; init; }
        public double? RetryAt { get; init; }
        public string? RetryWhy { get; init; }
        public bool Trying { get; init; }
        public string? LastReason { get; init; }
        public bool FromStart { get; init; }

        public JsonObject ToJson() => new()
        {
            ["state"] = State, ["how"] = How, ["reason"] = Reason, ["pid"] = Pid, ["created"] = Created, ["since"] = Since, ["source"] = Source,
            ["at"] = At, ["own"] = Own, ["gaveUp"] = GaveUp, ["handover"] = Handover, ["takeOverFailed"] = TakeOverFailed, ["adopted"] = Adopted,
            ["tries"] = Tries, ["retryAt"] = RetryAt, ["retryWhy"] = RetryWhy, ["trying"] = Trying,
        };
    }

    static readonly Regex Control = new("[\u0000-\u001f\u007f]", RegexOptions.CultureInvariant);

    readonly SpotifyAppParts _p;
    readonly ISpotifyProc _proc;
    readonly SpotifyTimes _t;
    readonly HostClock _clock;
    readonly SpotifyLink _link;
    readonly SpotifyTrimWatch _watch;
    readonly SpotifyRevive _revive;

    Now _last = new(true, "checking", "checking Spotify…");
    Win? _win;
    bool _starting, _playing, _quitting, _taking;
    int _epoch;
    string _lastSig = "", _lastLogSig = "", _lastDetail = "";
    IDisposable? _hideTimer;

    public SpotifyApp(SpotifyAppParts parts, HostClock clock)
    {
        _p = parts;
        _proc = parts.Proc;
        _t = parts.Times;
        _clock = clock;
        _link = new SpotifyLink(parts.Wire, clock)
        {
            Lost = () =>
            {
                // It quit or reloaded: the watch finds out which soon, not at its next slow look.
                if (_win?.State == "hidden" && !_quitting && !_starting) _clock.Later(TimeSpan.FromMilliseconds(1500), () => Go(_watch!.TickNow(), "the Spotify memory watch"));
            },
        };
        _watch = new SpotifyTrimWatch(new SpotifyTrimIo
        {
            Read = (root, created) => _proc.Mem(root, created),
            Audio = () => _proc.Audio(),
            Trim = (root, created, skip) => _proc.TrimTree(root, created, skip),
            AboveMb = parts.TrimAboveMb,
            Log = parts.Log,
            Changed = _ => Publish(_last),
            Shown = () => ShownWhileHidden("the memory watch"),
            Exited = WatchedExit,
        }, clock, parts.Watch);
        _revive = new SpotifyRevive(new SpotifyReviveIo
        {
            Games = () => _proc.Games(),
            Running = () => _proc.Running(),
            Relaunch = RelaunchHidden,
            Enabled = parts.ReviveOn,
            CloseEnabled = parts.CloseOn,
            Log = parts.Log,
            Changed = _ => Publish(_last),
        }, clock);
    }

    // ---- small things
    double Wall => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    void Log(string text) => _p.Log(text);
    public string State => _last.State;

    /// Work nobody waits for: whatever it throws is said in the log.
    async void Go(Task work, string what)
    {
        try { await work; } catch (Exception e) { Log($"{what} threw: {PlatformWords.Trace(e)}"); }
    }

    Task Delay(double ms)
    {
        var done = new TaskCompletionSource();
        _clock.Later(TimeSpan.FromMilliseconds(ms), () => done.TrySetResult());
        return done.Task;
    }

    static JsonObject With(JsonObject o, params (string Key, JsonNode? Value)[] more)
    {
        foreach (var (k, v) in more) o[k] = v;
        return o;
    }
    static JsonObject No(string state, string? reason) => new() { ["ok"] = false, ["state"] = state, ["reason"] = reason };
    static bool Ok(JsonNode? v) => SpotifyRules.Bool(v, "ok");
    static string? Reason(JsonNode? v) => SpotifyRules.Text(v, "reason");
    static string Code(JsonNode? v) => SpotifyRules.Str(v, "code", 20);
    static JsonNode? Copy(JsonNode? v) => v?.DeepClone();
    static string KindOf(string uri) { var p = uri.Split(':'); return p.Length > 1 ? p[1] : ""; }
    static string Clean(string? q) => Control.Replace(q ?? "", " ").Trim();

    /// The raw words of a failure: the log only, and once while they stay the same.
    void Detail(string what, string? text)
    {
        var line = $"{what}: {SpotifyRules.Scrub(text)}";
        if (line == _lastDetail) return;
        _lastDetail = line;
        Log(line);
    }

    // ---- the state the card shows
    JsonObject? WinView()
    {
        if (_win is not { } w) return null;
        var o = w.ToJson();
        o["watch"] = _watch.View.ToJson();
        return o;
    }

    /// The whole state, as the card gets it.
    public JsonObject View() => new()
    {
        ["port"] = SpotifyRules.Port, ["ok"] = _last.Ok, ["state"] = _last.State, ["reason"] = _last.Reason, ["via"] = _last.Via,
        ["caps"] = Copy(_last.Caps), ["version"] = _last.Version, ["window"] = WinView(), ["revive"] = _revive.View.ToJson(),
    };

    void Publish(Now st)
    {
        var fresh = st.State == "connected" && _last.State != "connected";
        _last = st;
        if (fresh)
        {
            _revive.Seen();
            // Spotify came up on the port and Mantle holds no window for it: it may be the hidden one an earlier Mantle started.
            if ((_win == null || _win.TakeOverFailed) && !_starting && !_taking) Go(TakeOver("Spotify came up on the port"), "the Spotify takeover");
        }
        var logSig = string.Join('\u0001', _last.State, _last.Reason, _win?.State, _win?.Reason);
        var sig = string.Join('\u0001', logSig, _win == null ? "" : _watch.Sig, _revive.Sig,
            _win?.State == "hiding" ? string.Join(',', _win.Tries, _win.RetryAt, _win.Trying, _win.RetryWhy) : "", _last.Version, _last.Caps?.ToJsonString());
        if (logSig != _lastLogSig)
        {
            _lastLogSig = logSig;
            Log($"status {_last.State}{(string.IsNullOrEmpty(_last.Reason) ? "" : ": " + _last.Reason)}");
        }
        if (sig == _lastSig) return;
        _lastSig = sig;
        _p.Status(View());
    }

    void WatchedExit(int root, string why, SpotifyExit? exit)
    {
        if (_quitting || _starting) return;               // Mantle itself is closing or restarting it
        if (_win is not { State: "hidden" } w || (root != 0 && w.Pid != 0 && root != w.Pid)) return;
        _win = null;
        _link.Drop("the hidden Spotify exited");
        Publish(new Now(false, "notrunning", "Spotify is not running: it closed without being asked"));
        Go(Revive(w.Pid, exit), "the Spotify exit handler");
    }

    async Task Revive(int pid, SpotifyExit? exit)
    {
        await _revive.Died(pid, exit);
        var v = _revive.View;
        if (_last.State == "notrunning" && !string.IsNullOrEmpty(v.Text)) Publish(_last with { Reason = $"{v.Text} {v.Plan}".Trim() });
    }

    // ---- asking Spotify's page
    /// <summary>One operation in Spotify's page. The answer is the page's own object, or {ok:false, state, code, reason}
    /// with "env" when Spotify could not be reached and "transport" when it went quiet. <paramref name="quiet"/> publishes nothing.</summary>
    async Task<JsonObject> Page(string op, JsonObject? arg = null, double? ms = null, bool quiet = false)
    {
        JsonObject Env(string state, string? reason) => With(No(state, reason), ("env", true));
        JsonObject Fail(string state, string reason)
        {
            if (!quiet) Publish(new Now(false, state, reason));
            return Env(state, reason);
        }
        if (_starting && !quiet) return Env("starting", string.IsNullOrEmpty(_last.Reason) ? "Spotify is starting" : _last.Reason);
        var ep = _epoch;
        var t = await _link.Find();
        // Stopped while the address was being read: open nothing.
        if (ep != _epoch) return With(Env("off", SpotifyRules.TurnedOff), ("stopped", true));
        if (t.Closed != null)
        {
            if (quiet) return Env("noport", t.Closed);
            await StatusFromClosed();
            return Env(_last.State, _last.Reason);
        }
        if (t.Busy != null) { Detail("the port is taken", t.Busy); return Fail("portbusy", SpotifyRules.Busy); }
        try { await _link.Open(t.Url!); }
        catch (SpotifyException e) { Detail("the connection failed", e.Message); return Fail("error", SpotifyRules.Connect); }
        // A connection that was idle may be dead without knowing it (the PC slept): one cheap question first.
        if (_link.IsOpen && _link.IdleMs > _t.IdleCheck)
        {
            try { await _link.Send("Runtime.evaluate", new JsonObject { ["expression"] = "1", ["returnByValue"] = true }, _t.Ping); }
            catch (SpotifyException e)
            {
                Detail("an idle connection to Spotify did not answer; reconnecting", e.Message);
                try { await _link.Open(t.Url!); }
                catch (SpotifyException e2) { Detail("the connection failed", e2.Message); return Fail("error", SpotifyRules.Connect); }
            }
        }
        var wait = ms ?? _t.Eval;
        JsonObject v;
        try { v = await _link.Evaluate(SpotifyPage.Expression(op, arg), wait); }
        catch (SpotifyException e)
        {
            Detail($"{op} got no answer", e.Message);
            if (e.Code == "ECDP") return With(No("error", SpotifyRules.PlainOf("threw", "do that")), ("code", "threw"));
            var hung = e.Code == "ETIMEDOUT";
            return With(No("error", hung ? SpotifyRules.Slow((int)Math.Round(wait / 1000)) : SpotifyRules.ClosedWords), ("transport", true), ("code", hung ? "hung" : "closed"));
        }
        var code = Code(v);
        if (code == "internals" && SpotifyRules.Bool(v, "loading"))
        {
            Detail("Spotify’s page is loading", Reason(v));
            return With(Fail("loading", SpotifyRules.Loading), ("loading", true));
        }
        if (code == "internals")
        {
            var version = SpotifyRules.Str(v, "version", 40);
            Detail("Spotify’s internals were not found", Reason(v) + (version == "" ? "" : $" ({version})"));
            return Fail("internals", SpotifyRules.Internals(version.StartsWith("Spotify/", StringComparison.Ordinal) ? version[8..] : version));
        }
        if (!Ok(v))
        {
            Detail($"Spotify refused “{op}” ({(code == "" ? "no code" : code)})", Reason(v));
            var said = SpotifyRules.Str(v, "reason", 300);
            return With(v, ("ok", false), ("state", "error"), ("code", code == "" ? "refused" : code), ("reason", SpotifyRules.PlainOf(code, "do that")), ("detail", said));
        }
        if (!quiet && _last.State != "connected") Publish(Connected(v));
        return v;
    }

    Now Connected(JsonNode v) => new(true, "connected", null, SpotifyRules.Text(v, "via") ?? _last.Via,
        SpotifyRules.At(v, "caps") is JsonObject c ? c.DeepClone() : _last.Caps, SpotifyRules.Text(v, "version") ?? _last.Version);

    /// A failure in words about the action; a Spotify that could not be reached keeps its own words.
    static JsonObject Plain(JsonNode? v, string what) =>
        SpotifyRules.Bool(v, "env") || SpotifyRules.Bool(v, "transport")
            ? No(SpotifyRules.Text(v, "state") ?? "error", Reason(v))
            : No("error", SpotifyRules.PlainOf(Code(v), what));

    async Task StatusFromClosed()
    {
        if (!_proc.Exists(_p.Exe)) { Publish(new Now(false, "noinstall", SpotifyRules.NoInstall)); return; }
        IReadOnlyList<int> pids;
        try { pids = await _proc.Running(); }
        catch (Exception e) { Detail("the process list failed", PlatformWords.Kind(e)); Publish(new Now(false, "error", SpotifyRules.Unsure)); return; }
        Publish(pids.Count == 0 ? new Now(false, "notrunning", SpotifyRules.NotRunning) : new Now(false, "noport", SpotifyRules.NoPort));
    }

    /// Look now, and answer the whole state.
    public async Task<JsonObject> Status()
    {
        await Look();
        return View();
    }

    async Task Look()
    {
        if (_starting) return;
        var v = await Page("probe");
        if (Ok(v)) Publish(Connected(v));
        else if (!SpotifyRules.Bool(v, "env")) Publish(new Now(false, "error", Reason(Plain(v, "answer Mantle"))));
    }

    /// Look, then say why the last action failed on top of what Spotify is doing now.
    async Task<JsonObject> StatusAfter(string reason)
    {
        try { await Look(); } catch (Exception e) { Detail("the status check failed", PlatformWords.Kind(e)); }
        if (_last.State != "connected")
            Publish(_last with { Reason = reason + (string.IsNullOrEmpty(_last.Reason) || _last.Reason == reason ? "" : $" (now: {_last.Reason})") });
        return No(_last.State, reason);
    }

    // ---- artwork: as data: only, from Spotify's own image hosts only
    sealed class Picture { public Task<Picture>? Loading; public string? Data, Why; public double At; }
    readonly Dictionary<string, Picture> _art = new(StringComparer.Ordinal);
    readonly List<string> _artOrder = new();

    Task<Picture> ArtOf(string? u)
    {
        if (SpotifyRules.ArtUrl(u) is not { } url)
            return Task.FromResult(new Picture { Why = string.IsNullOrEmpty(u) ? "Spotify has no artwork for it" : "This artwork isn’t from Spotify, so Mantle didn’t load it" });
        if (_art.TryGetValue(url, out var had))
        {
            if (had.Loading != null) return had.Loading;
            // A failure is remembered for a minute only, so the artwork comes back once the network does.
            if (had.Data != null || Wall - had.At < _t.ArtRetry) return Task.FromResult(had);
            _artOrder.Remove(url);
        }
        var entry = new Picture();
        _art[url] = entry;
        _artOrder.Add(url);
        if (_artOrder.Count > SpotifyRules.ArtCacheMax) { _art.Remove(_artOrder[0]); _artOrder.RemoveAt(0); }
        var load = LoadArt(url, entry);
        if (!load.IsCompleted) entry.Loading = load;
        return load;
    }

    async Task<Picture> LoadArt(string url, Picture entry)
    {
        try
        {
            if (await _p.Art(url) is { } got && got.Type.StartsWith("image/", StringComparison.Ordinal) && got.Bytes.Length <= SpotifyRules.ArtMaxBytes)
                entry.Data = $"data:{got.Type};base64,{Convert.ToBase64String(got.Bytes)}";
        }
        catch (Exception e) { Detail("artwork did not load", PlatformWords.Kind(e)); }
        if (entry.Data == null) { entry.Why = "The artwork didn’t load"; entry.At = Wall; }
        entry.Loading = null;
        return entry;
    }

    /// Swap every row's picture address for the picture itself, or for the reason there is none.
    Task WithArt(IEnumerable<JsonObject> rows) => Task.WhenAll(rows.Select(async r =>
    {
        var a = await ArtOf(SpotifyRules.Text(r, "image"));
        r["image"] = a.Data;
        if (a.Data == null) r["imageReason"] = a.Why;
    }).ToList());

    // ---- the feature went off, and on again
    /// Let go of everything: no connection, no timer, no watch. Spotify itself is left as it is.
    public void Stop(string? why = null)
    {
        _epoch++;
        _link.Drop("Mantle stopped the Spotify queue");
        _art.Clear();
        _artOrder.Clear();
        ClearHideRetry();
        _watch.Stop(why ?? "the Spotify feature stopped");
        _revive.Stop();
    }

    public void Resume()
    {
        if (_win is { State: "hiding" } h) { _win = h with { Trying = false }; ArmHide(h.Pid, 2000); }
        else if (_win is { State: "hidden" } w) _watch.Start(w.Pid, "the Spotify feature is on again", w.Created);
        else if (_win == null || _win.TakeOverFailed) Go(TakeOver("the Spotify feature is on again"), "the Spotify takeover");
    }

    /// The options that decide what happens after a game changed: the card's words follow.
    public void Toggled() { _revive.Toggled(); Publish(_last); }
    public bool RevivePending => _revive.Pending;
}
