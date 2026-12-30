using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Icons;
using Mantle.Core.Features.Run;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>The panel's whole picture, as qs.get answers it (the <c>"qs"</c> event's payload).</summary>
public sealed record QsSnapshot(JsonElement Body);

/// <summary>What a qs.set did: ok (with the part read back) or why not.</summary>
public sealed record QsSetReply(bool Ok, string Part, JsonObject? State, JsonNode? Value, string? Reason, bool DryRun, double Ms)
{
    public JsonObject Json() => new() {
        ["ok"] = Ok, ["part"] = Part, ["value"] = Value?.DeepClone(), ["state"] = State?.DeepClone(),
        ["reason"] = Reason, ["dryRun"] = DryRun, ["ms"] = Math.Round(Ms, 1),
    };
}

public sealed class QsOptions
{
    public required IPlatform Platform { get; init; }
    public required IEvents Events { get; init; }
    public required IHostScheduler Host { get; init; }
    /// A --test run: every qs.set is a dry run (logged, never sent to Windows).
    public required bool Test { get; init; }
    public required Action<string> Log { get; init; }
    /// Mantle's own commands (the timer Focus runs on); null = Focus has no timer and says so.
    public ICommandBus? Commands { get; init; }
    /// The wall clock in Unix milliseconds (Focus's end time outlives a restart, so it is not the host's monotonic clock).
    public Func<long> WallMs { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    /// A --test run's made-up readings (MANTLE_TEST_QS, JSON: any of the six parts, plus <c>sessions</c> the <c>sessionsDevice</c> they play on, or a <c>sessionsError</c>): read in
    /// place of the sidecar, so a UI test or a screenshot pair sees the same panel on every runner. Ignored outside --test.
    public string? Fixture { get; init; }
}

/// <summary>
/// The host-thread half of quick settings (main.js qsLatest/qsStore/qsRead/qs.get/qs.set/qs.watch/qs.audio.sessions):
/// the latest reading of each part, kept from the sidecar's reads, its pushes and every set's read-back; a set's reply
/// IS its read-back. In a --test run a set is a dry run: it is checked exactly as a live one, logged with what it would
/// have sent, never sent, and the part then reads the asked value marked <c>dryRun</c> (so a panel under test moves),
/// while Windows is not touched. Host thread only.
/// </summary>
public sealed partial class QsService
{
    public const string Event = "qs";
    public const int PartMs = 4000, AudioMs = 6000, LeaseMs = 60000, RenewMs = 20000, PollMs = 2000;
    public const string TestRunWords = "a test run, so Windows was not changed";

    readonly QsOptions _o;
    readonly Dictionary<string, JsonObject> _latest = new(StringComparer.Ordinal);
    readonly Dictionary<string, double> _at = new(StringComparer.Ordinal);
    readonly SetLog _setLog;
    readonly JsonObject? _fixture;
    readonly IconResolver _icons;
    IDisposable? _renew, _poll, _flush;
    bool _watching;
    string? _via;

    public QsService(QsOptions o)
    {
        _o = o;
        _setLog = new SetLog(o.Log, (t, a) => o.Host.Delay(t, a));
        _icons = new IconResolver(LauncherService.SidecarOf(o.Platform), () => o.Host.NowMs,
            () => o.Platform.Status.Ready ? null : o.Platform.Status.Reason.Length > 0 ? o.Platform.Status.Reason : "it is not running");
        if (o.Test && !string.IsNullOrWhiteSpace(o.Fixture)) {
            try { _fixture = JsonNode.Parse(o.Fixture!) as JsonObject; } catch (JsonException e) { o.Log($"qs: MANTLE_TEST_QS is not JSON ({PlatformWords.Kind(e)}), so the sidecar is read instead"); }
            if (_fixture != null) {
                foreach (var p in QsParts.All)
                    if (_fixture[p.Key] is JsonObject f) Store(p.Key, QsParts.Normalize(f, p.Label), 0, publish: false);
                o.Log("qs: a --test run with MANTLE_TEST_QS: the panel reads the made-up parts (" + string.Join(", ", _latest.Keys) + "), never the sidecar");
            }
        }
        // a panel that starts listening has the last picture at once; a part never read is left out, so it still says it is reading
        o.Events.Replay(Event, () => new QsSnapshot(El(Known())));
        if (_fixture == null) {
            // the sidecar's own watch pushes {ev:"qs", part, state}; its CoreAudio listener pushes {ev:"volume", level, muted}
            o.Platform.On("qs", e => OnPush(e.Body));
            o.Platform.On("volume", e => OnVolume(e.Body));
            o.Platform.On("btdevices", e => OnBtPush(e.Body));
            // BAR-683: a sidecar that restarted forgot the lease; an open panel takes it again at once
            o.Platform.OnReady(() => { _volumeFault.Worked(); if (_watching) { _o.Log("qs: the sidecar restarted while the panel was open, so the watch is taken again"); _ = LeaseAsync("the sidecar restarted while the panel was open"); } });
        }
    }

    public bool UsesFixture => _fixture != null;
    /// A made-up part of a --test run (MANTLE_TEST_QS), or null; the bar's readouts take theirs from it too.
    public JsonObject? FixturePart(string key) => _fixture?[key] as JsonObject;
    /// A part's newer reading was kept, whatever read it (host thread).
    public event Action<string, JsonObject>? Stored;
    /// The panel's watch began (true) or ended (false).
    public event Action<bool>? WatchChanged;
    public bool Watching => _watching;
    public IReadOnlyDictionary<string, JsonObject> Latest => _latest;

    /// qs.get: the last whole picture at once when every part has been read (<c>cached: true</c>), else a full read.
    public async ValueTask<JsonObject> GetAsync()
    {
        bool all = true;
        foreach (var p in QsParts.All) if (!_latest.ContainsKey(p.Key)) { all = false; break; }
        if (all || _fixture != null) { var c = QsParts.Compose(_latest); c["cached"] = true; return c; }
        return await ReadAllAsync().ConfigureAwait(true);
    }

    /// qsRead: all six parts at once, never throwing; a read that started before a push is older than the push and
    /// does not overwrite it (qsStore's `at`).
    public async ValueTask<JsonObject> ReadAllAsync()
    {
        if (_fixture != null) return QsParts.Compose(_latest);
        double started = _o.Host.NowMs;
        var tasks = new List<Task<JsonObject>>();
        foreach (var p in QsParts.All) tasks.Add(ReadPartAsync(p).AsTask());
        await Task.WhenAll(tasks).ConfigureAwait(true);
        for (int i = 0; i < QsParts.All.Count; i++) Store(QsParts.All[i].Key, tasks[i].Result, started, publish: false);
        var snap = QsParts.Compose(_latest);
        Publish();
        return snap;
    }

    /// qsPart: one part, a refusal or a timeout as {ok:false, reason}.
    public async ValueTask<JsonObject> ReadPartAsync(QsPart p, JsonObject? args = null)
    {
        var r = await _o.Platform.CallAsync(p.Verb, args ?? new JsonObject(), TimeSpan.FromMilliseconds(PartMs)).ConfigureAwait(true);
        if (!r.Ok) return QsParts.Fail($"{p.Label} cannot be read: " + (ProcessPlatform.IsOldExeError(r.Error)
            ? $"the sidecar exe has no \"{p.Verb}\" command yet: {PlatformWords.Rebuild}" : r.Error ?? r.Outcome.ToString()));
        return QsParts.Normalize(Node(r.Result), p.Label);
    }

    /// <summary>
    /// qs.set {part, value}: checked, sent (or, in a --test run, only logged), and answered with the part READ BACK.
    /// A switch Windows refused comes back as ok:false with Windows' reason, and the part's read-back still lands in the
    /// panel (so a tile springs back). Every call is one line in the log (SetLog; a dragged slider's stream summed).
    /// </summary>
    public async ValueTask<QsSetReply> SetAsync(string part, JsonElement value)
    {
        var sw = Stopwatch.StartNew();
        QsSetReply Done(QsSetReply r)
        {
            r = r with { Ms = sw.Elapsed.TotalMilliseconds };
            _setLog.Record(part, QsParts.Fmt(value), r.Ok, r.Ok ? QsParts.Fmt(r.Value) : null, r.Reason, r.Ms);
            return r;
        }
        if (!QsParts.Writes.TryGetValue(part ?? "", out var w))
            return Done(new(false, part ?? "", null, null, $"qs.set does not know the part \"{part}\" (it does {QsParts.KnownWrites})", false, 0));
        if (w.Check(value) is string bad) return Done(new(false, part!, null, null, bad, false, 0));

        if (_o.Test) {
            _latest.TryGetValue(w.Key, out var before);
            var after = QsParts.DryRun(w, before, value, out var refused);
            string sent = $"{w.Verb} {w.Args(value).ToJsonString()}";
            if (after == null) {
                _o.Log($"qs: dry run (--test): {part}={QsParts.Fmt(value)} refused before anything was sent: {refused}");
                return Done(new(false, part!, before, null, refused, true, 0));
            }
            _o.Log($"qs: dry run (--test): {part}={QsParts.Fmt(value)} would ask the sidecar {sent}; nothing was sent, Windows was not changed");
            Store(w.Key, after, _o.Host.NowMs, publish: true);
            return Done(new(true, part!, after, w.Read(after), null, true, 0));
        }

        var r = await _o.Platform.CallAsync(w.Verb, w.Args(value), TimeSpan.FromMilliseconds(PartMs)).ConfigureAwait(true);
        if (!r.Ok) return Done(new(false, part!, null, null, $"{w.Label} could not be changed: {r.Error ?? r.Outcome.ToString()}", false, 0));
        var set = Node(r.Result) as JsonObject;
        bool refusedBy = set != null && QsParts.IsFalse(set["ok"]);
        JsonObject now;
        if (!refusedBy) now = QsParts.Normalize(set, w.Label);
        else if (set!["read"] is JsonObject read) now = QsParts.Normalize(read, w.Label);
        else now = await ReadPartAsync(QsParts.Find(w.Key)!).ConfigureAwait(true);
        Store(w.Key, now, _o.Host.NowMs, publish: true);
        bool ok = !refusedBy && QsParts.IsOk(now);
        string? reason = refusedBy ? (QsParts.Str(set!["reason"]) ?? $"{w.Label} was not changed, and the sidecar gave no reason")
            : ok ? null : QsParts.Str(now["reason"]);
        return Done(new(ok, part!, now, QsParts.IsOk(now) ? w.Read(now) : null, reason, false, 0));
    }

    /// <summary>
    /// qs.watch {on}: while the panel is open the sidecar's own watch pushes each part as it changes, on a lease this
    /// renews every 20 s (a host that dies costs the sidecar at most 60 s of reads); a sidecar that cannot watch gets
    /// the full re-read every 2 s instead. A --test run with made-up parts has nothing to watch and says so.
    /// </summary>
    /// Holders (BAR-678/679): the bar's panel (<c>who</c> absent: "panel", held until it lets go) and other pages
    /// (Mantle Settings: <c>who:"settings"</c>, which must re-assert within 90 s); the watch stops only when nobody holds it.
    public async ValueTask<JsonObject> WatchAsync(bool on, string why, string who = "panel")
    {
        PruneHolders();
        if (!on) {
            _holders.Remove(who);
            if (_holders.Count > 0 && _watching) return WatchReply(false, $"still watching: {string.Join(" and ", _holders.Keys)} holds it");
            _holders.Clear();
            return Unwatch(why);
        }
        _holders[who] = who == "panel" ? double.PositiveInfinity : _o.Host.NowMs + HoldMs;
        bool was = _watching;
        string? again = was ? "the quick-settings watch was already running, so nothing was started twice" : null;
        if (_fixture != null) { _watching = true; _via = "fixture"; return WatchReply(!was, again ?? "the parts are MANTLE_TEST_QS's, so there is nothing to watch"); }
        _watching = true;
        if (!was) WatchChanged?.Invoke(true);
        if (!was) await LeaseAsync(why).ConfigureAwait(true);
        return WatchReply(!was, again);
    }

    public const int HoldMs = 90000;
    readonly Dictionary<string, double> _holders = new(StringComparer.Ordinal);
    public IReadOnlyCollection<string> Holders => _holders.Keys;

    void PruneHolders()
    {
        double t = _o.Host.NowMs;
        foreach (var k in new List<string>(_holders.Keys)) if (_holders[k] <= t) _holders.Remove(k);
    }

    JsonObject WatchReply(bool started, string? reason) => new() { ["ok"] = true, ["watching"] = _watching, ["started"] = started, ["via"] = _via, ["reason"] = reason };

    async ValueTask LeaseAsync(string why)
    {
        if (!_watching) return;
        PruneHolders();
        if (_holders.Count == 0) { Unwatch("every page that asked for it has gone"); return; }
        _renew?.Dispose();
        _renew = _o.Host.Delay(TimeSpan.FromMilliseconds(RenewMs), () => { _renew = null; _ = LeaseAsync("the lease is renewed"); });
        var r = await _o.Platform.CallAsync("qswatch", new JsonObject { ["on"] = true, ["leaseMs"] = LeaseMs }, TimeSpan.FromMilliseconds(4000)).ConfigureAwait(true);
        if (!_watching) return;
        if (r.Ok) {
            if (_via != "push") _o.Log($"qs: the sidecar pushes each change ({why})");
            _via = "push";
            _poll?.Dispose(); _poll = null;
        } else {
            if (_via != "poll") _o.Log($"qs: the sidecar's quick-settings watch did not start ({r.Error ?? r.Outcome.ToString()}), so the panel re-reads every {PollMs / 1000} s instead");
            _via = "poll";
            if (_poll == null) Poll();
        }
    }

    void Poll()
    {
        _poll = _o.Host.Delay(TimeSpan.FromMilliseconds(PollMs), async () => {
            if (!_watching || _via != "poll") { _poll = null; return; }
            await ReadAllAsync().ConfigureAwait(true);
            if (_watching && _via == "poll") Poll();
        });
    }

    JsonObject Unwatch(string why)
    {
        bool was = _watching;
        _watching = false;
        _renew?.Dispose(); _renew = null;
        _poll?.Dispose(); _poll = null;
        if (was && _fixture == null) {
            _ = _o.Platform.CallAsync("qswatch", new JsonObject { ["on"] = false }, TimeSpan.FromMilliseconds(1500));
            _o.Log($"qs: the watch stopped ({why})");
        }
        _via = null;
        if (was) WatchChanged?.Invoke(false);
        return WatchReply(false, null);
    }

    /// <summary>
    /// qs.audio.sessions: every app playing sound (the sidecar's <c>audio {op:"sessions"}</c>), the sidecar's own
    /// ok/reason winning, with each app's exe icon added (kept per path; none: <c>iconReason</c> says why). A made-up
    /// reading keeps the icons it was given and asks nothing.
    /// </summary>
    public async ValueTask<JsonObject> AudioSessionsAsync()
    {
        JsonObject o;
        if (_fixture != null) {
            if (QsParts.Str(_fixture["sessionsError"]) is { } no) return new JsonObject { ["ok"] = false, ["reason"] = no };
            o = _fixture["sessions"] is JsonArray a ? new JsonObject { ["ok"] = true, ["reason"] = null, ["sessions"] = a.DeepClone() }
                : new JsonObject { ["ok"] = true, ["reason"] = null, ["sessions"] = new JsonArray() };
            if (QsParts.Str(_fixture["sessionsDevice"]) is { } dev) o["device"] = new JsonObject { ["name"] = dev };
        } else {
            var r = await _o.Platform.CallAsync("audio", new JsonObject { ["op"] = "sessions" }, TimeSpan.FromMilliseconds(AudioMs)).ConfigureAwait(true);
            if (!r.Ok) return new JsonObject { ["ok"] = false, ["reason"] = $"the apps playing sound cannot be read: {r.Error ?? r.Outcome.ToString()}" };
            o = new JsonObject { ["ok"] = true, ["reason"] = null };
            if (Node(r.Result) is JsonObject got) foreach (var kv in got) o[kv.Key] = kv.Value?.DeepClone();
        }
        if (o["sessions"] is JsonArray rows) {
            var bare = rows.OfType<JsonObject>().Where(s => !s.ContainsKey("icon")).ToList();
            // side by side, but one ask per program: a second row of the same exe reads what the first one kept
            var first = bare.DistinctBy(s => QsParts.Str(s["path"]) ?? "", StringComparer.OrdinalIgnoreCase).ToList();
            await Task.WhenAll(first.Select(IconAsync).ToArray()).ConfigureAwait(true);
            foreach (var s in bare.Except(first)) await IconAsync(s).ConfigureAwait(true);
        }
        return o;
    }

    async Task IconAsync(JsonObject s)
    {
        string? path = QsParts.Str(s["path"]);
        (string? icon, string? reason) = QsParts.IsTrue(s["system"]) ? (null, (string?)null)
            : string.IsNullOrEmpty(path) ? (null, "no icon: Windows gave no program path for this app")
            : _fixture != null ? (null, "no icon: this made-up app was given none")
            : await _icons.ForAsync(new[] { path }).ConfigureAwait(true);
        s["icon"] = icon;
        s["iconReason"] = reason;
    }

    /// qs.audio.session {key, level?, muted?} (main.js): one app's volume or mute. A --test run logs what it would send
    /// and answers dryRun without sending it (the sidecar's audio verb is not refused by a passive sidecar).
    public async ValueTask<JsonObject> AudioSessionAsync(JsonElement a)
    {
        string? key = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
        if (string.IsNullOrEmpty(key)) return QsParts.Fail("qs.audio.session needs key: a row's key from qs.audio.sessions");
        var args = new JsonObject { ["op"] = "session", ["key"] = key };
        if (a.TryGetProperty("level", out var lv)) args["level"] = QsParts.Number(lv);
        if (a.TryGetProperty("muted", out var mu)) args["muted"] = JsonNode.Parse(mu.GetRawText());
        if (_o.Test) {
            _o.Log($"qs: dry run (--test): an app's volume would ask the sidecar audio {args.ToJsonString()}; nothing was sent");
            return new JsonObject { ["ok"] = true, ["dryRun"] = true, ["reason"] = TestRunWords, ["key"] = key };
        }
        var r = await _o.Platform.CallAsync("audio", args, TimeSpan.FromMilliseconds(AudioMs)).ConfigureAwait(true);
        if (!r.Ok) return QsParts.Fail($"that app's volume could not be changed: {r.Error ?? r.Outcome.ToString()}");
        var o = new JsonObject { ["ok"] = true, ["reason"] = null };
        if (Node(r.Result) is JsonObject got) foreach (var kv in got) o[kv.Key] = kv.Value?.DeepClone();
        return o;
    }

    // ---- the store (main.js qsStore): a part's newest reading; `at` is when it was ASKED FOR

    readonly Mantle.Core.Logging.SaidOnce _volumeFault = new();

    /// The CoreAudio listener's push. A push that says the listener failed is not a volume: it is logged, and the volume is
    /// read the ordinary way (BAR-701). Without a playback device the sidecar looks again every 30 s and says the same thing
    /// each time: that is said once, and the volume is read again only while a level can be read without the listener.
    /// A device that is there again is a good push of its own, at once.
    void OnVolume(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return;
        var part = Detach(body, "ev");
        if (QsParts.IsFalse(part["ok"])) {
            string why = QsParts.Str(part["reason"]) ?? "failed without a reason";
            bool news = _volumeFault.News(why);
            if (news) _o.Log($"mantle: volume watch: {why}; the glyph updates when the panel opens");
            if (news || (_latest.TryGetValue("volume", out var had) && QsParts.IsOk(had))) _ = ReadVolumeAsync();
            return;
        }
        _volumeFault.Worked();
        Store("volume", QsParts.Normalize(part, "the volume"), _o.Host.NowMs, publish: true);
    }

    /// One ordinary read of the volume part, kept like any other.
    public async Task ReadVolumeAsync()
    {
        double at = _o.Host.NowMs;
        Store("volume", await ReadPartAsync(QsParts.Find("volume")!).ConfigureAwait(true), at, publish: true);
    }

    void OnPush(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return;
        string? key = body.TryGetProperty("part", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
        if (key == null) {
            // the watch stopped in the sidecar: the panel reads for itself until a renewed lease pushes again
            string why = body.TryGetProperty("reason", out var rr) && rr.ValueKind == JsonValueKind.String ? rr.GetString()! : "the sidecar's watch stopped without a reason";
            _o.Log($"qs: {why}" + (_watching ? $"; the panel re-reads every {PollMs / 1000} s instead" : ""));
            if (!_watching) return;
            _via = "poll";
            if (_poll == null) Poll();
            return;
        }
        var p = QsParts.Find(key);
        if (p == null || !body.TryGetProperty("state", out var st)) return;
        Store(key, QsParts.Normalize(Node(st), p.Label), _o.Host.NowMs, publish: true);
    }

    bool Store(string key, JsonObject state, double at, bool publish)
    {
        if (_at.TryGetValue(key, out var held) && at < held) return false;
        _at[key] = at;
        _latest[key] = state;
        if (publish) PublishSoon();
        Stored?.Invoke(key, state);
        return true;
    }

    /// The open panel hears a burst in one go (main.js broadcasts 8 ms after the first store).
    void PublishSoon()
    {
        if (_flush != null) return;
        _flush = _o.Host.Delay(TimeSpan.FromMilliseconds(8), () => { _flush = null; Publish(); });
    }

    JsonObject Known()
    {
        var c = QsParts.Compose(_latest);
        foreach (var p in QsParts.All) if (!_latest.ContainsKey(p.Key)) c.Remove(p.Key);
        return c;
    }

    void Publish() => _o.Events.Publish(Event, new QsSnapshot(El(QsParts.Compose(_latest))));

    public void FlushLog() => _setLog.FlushAll();

    // ---- JSON helpers

    public static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();

    static JsonNode? Node(JsonElement e) => e.ValueKind is JsonValueKind.Undefined ? null : JsonNode.Parse(e.GetRawText());

    static JsonObject Detach(JsonElement e, string drop)
    {
        var o = JsonNode.Parse(e.GetRawText()) as JsonObject ?? new JsonObject();
        o.Remove(drop);
        return o;
    }
}
