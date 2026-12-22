using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>One readout as the bar hears it (the "volume", "net" and "battery" events); <c>Body</c> is undefined while
/// nothing has been read yet.</summary>
public sealed record Readout(JsonElement Body)
{
    /// The reading, or null when there is none yet.
    public JsonObject? Json() => Body.ValueKind == JsonValueKind.Object ? JsonNode.Parse(Body.GetRawText()) as JsonObject : null;
}

public sealed class ReadoutOptions
{
    public required IPlatform Platform { get; init; }
    public required IEvents Events { get; init; }
    public required IHostScheduler Host { get; init; }
    public required QsService Qs { get; init; }
    public required Action<string> Log { get; init; }
    public Func<bool> Quitting { get; init; } = () => false;
}

/// <summary>
/// The status island's three readouts, host thread (main.js volumeStore / netPush / batteryPush and their watches): the
/// newest volume, network and battery reading, each pushed only when something it shows changed and replayed to a page
/// that subscribes. Quick settings' volume part and the speaker's glyph are one value (<see cref="QsService.Stored"/>).
/// The watches are armed on every sidecar start and tried again when refused; a sidecar that goes down takes the
/// readouts' claims with it; a wake reads everything again.
/// </summary>
public sealed class BarReadouts : IDisposable
{
    public const string VolumeEvent = "volume", NetEvent = "net", BatteryEvent = "battery";
    public const int WatchMs = 4000, NetMs = 4000, BatteryMs = 3000, StartWaitMs = 15000, SettleMs = 2500;
    public const string OldNet = "the network state cannot be read: the sidecar exe has no \"net\" command yet, so run npm run build:sidecar";
    public const string OldBattery = "the battery cannot be read: the sidecar exe has no \"battery\" command yet, so run npm run build:sidecar";
    static readonly string[] BatteryShown = { "ok", "present", "percent", "ac", "charging", "saver", "minutesLeft", "reason" };

    readonly ReadoutOptions _o;
    readonly WatchArmer _armer;
    readonly GapReader _gap;
    readonly List<IDisposable> _offs = new();
    readonly bool _netFixed, _batteryFixed, _volumeFixed;
    readonly Dictionary<string, List<TaskCompletionSource<bool>>> _next = new(StringComparer.Ordinal);
    int _readies;

    public JsonObject? Volume { get; private set; }
    public JsonObject? Net { get; private set; }
    public JsonObject? Battery { get; private set; }

    public BarReadouts(ReadoutOptions o)
    {
        _o = o;
        _armer = new WatchArmer(o.Host, o.Log, Blocked);
        _gap = new GapReader(o.Host, (pass, why) => _ = PassAsync(pass, why));
        _offs.Add(o.Events.Replay(VolumeEvent, () => Shown(Volume)));
        _offs.Add(o.Events.Replay(NetEvent, () => Shown(Net)));
        _offs.Add(o.Events.Replay(BatteryEvent, () => Shown(Battery)));

        if (o.Qs.Latest.TryGetValue("volume", out var v)) TakeVolume(v, "the first reading");
        o.Qs.Stored += OnStored;

        _volumeFixed = o.Qs.UsesFixture;
        if (o.Qs.UsesFixture) {
            var net = o.Qs.FixturePart("net") ?? NetFromWifi(o.Qs.FixturePart("wifi"));
            if (net != null) { _netFixed = true; TakeNet(net, "MANTLE_TEST_QS"); }
            if (o.Qs.FixturePart("battery") is JsonObject b) { _batteryFixed = true; TakeBattery(b, "MANTLE_TEST_QS"); }
        }
        if (!_netFixed) {
            _offs.Add(o.Platform.On("net", e => TakeNet(Node(e.Body), $"the network changed ({Via(e.Body)})")));
            o.Qs.WatchChanged += OnQsWatch;
        }
        if (!_batteryFixed) _offs.Add(o.Platform.On("battery", e => OnBattery(e.Body)));
        _offs.Add(o.Platform.OnReady(OnReady));
        _offs.Add(o.Platform.OnStatus(s => { if (s.State == PlatformState.Down) OnDown(s.Reason); }));
        if (o.Platform.Status.State == PlatformState.Ok) OnReady();
    }

    public void Dispose()
    {
        _o.Qs.Stored -= OnStored;
        _o.Qs.WatchChanged -= OnQsWatch;
        foreach (var d in _offs) d.Dispose();
        _offs.Clear();
    }

    static Readout Shown(JsonObject? r) => new(r == null ? default : QsService.El(r));

    string? Blocked() => _o.Quitting() ? "Mantle is quitting"
        : _o.Platform.Status.State != PlatformState.Ok ? "the sidecar is " + _o.Platform.Status.State.ToString().ToLowerInvariant() : null;

    // ---- the three stores

    void OnStored(string key, JsonObject state) { if (key == "volume") TakeVolume(state, "read"); }

    void TakeVolume(JsonObject part, string why)
    {
        if (QsParts.IsTrue(part["pending"])) return;
        var r = VolumeView.Reading(part);
        bool same = Volume != null && Key(Volume, "ok", "level", "muted", "reason") == Key(r, "ok", "level", "muted", "reason");
        Volume = r;
        if (!same) {
            if (QsParts.IsFalse(r["ok"])) _o.Log($"mantle: volume: {QsParts.Str(r["reason"])} ({why})");
            _o.Events.Publish(VolumeEvent, Shown(r));
        }
        Arrived(VolumeEvent);
    }

    /// The network readout as it is drawn: the signal counts in quarters, so a step inside one pushes nothing.
    public static string NetKey(JsonObject? r)
    {
        if (r == null) return "none";
        var w = r["wifi"] as JsonObject ?? new JsonObject();
        double signal = QsParts.Num(w["signal"]) ?? 0;
        return Key(r, "ok", "state", "kind", "internet", "adapter") + "|" + Key(w, "on", "connected", "ssid") + "|"
            + (signal > 0 ? Math.Min(4, (int)Math.Ceiling(signal / 25)) : 0) + "|" + QsParts.Fmt(r["reason"]);
    }

    void TakeNet(JsonObject? r, string why)
    {
        if (r == null) return;
        bool same = NetKey(r) == NetKey(Net);
        Net = r;
        if (!same) {
            if (QsParts.IsFalse(r["ok"])) _o.Log($"mantle: network readout: {QsParts.Str(r["reason"]) ?? "the reading failed without a reason"} ({why})");
            _o.Events.Publish(NetEvent, Shown(r));
        }
        Arrived(NetEvent);
    }

    void OnBattery(JsonElement body)
    {
        if (Node(body) is not JsonObject r) return;
        if (Via(body) == "recheck" && Battery != null) {
            var moved = new List<string>();
            foreach (var f in BatteryShown)
                if (f is not ("minutesLeft" or "reason") && QsParts.Fmt(r[f]) != QsParts.Fmt(Battery[f])) moved.Add($"{f} {QsParts.Fmt(Battery[f])} -> {QsParts.Fmt(r[f])}");
            if (moved.Count > 0) _o.Log("mantle: battery: the 30 s re-check found a change Windows did not announce: " + string.Join(", ", moved));
        }
        TakeBattery(r, $"the battery changed ({Via(body)})");
    }

    void TakeBattery(JsonObject r, string why)
    {
        bool same = Battery != null && Key(Battery, BatteryShown) == Key(r, BatteryShown);
        Battery = r;
        if (!same) {
            if (QsParts.IsFalse(r["ok"])) _o.Log($"mantle: battery: {QsParts.Str(r["reason"]) ?? "the reading failed without a reason"} ({why})");
            _o.Events.Publish(BatteryEvent, Shown(r));
        }
        Arrived(BatteryEvent);
    }

    static string Key(JsonObject r, params string[] fields)
    {
        var s = new System.Text.StringBuilder();
        foreach (var f in fields) s.Append(QsParts.Fmt(r[f])).Append('|');
        return s.ToString();
    }

    // ---- the watches

    void OnReady()
    {
        _readies++;
        if (!_volumeFixed) _ = _armer.ArmAsync("volume", ArmVolumeAsync);
        if (!_netFixed) _ = _armer.ArmAsync("network", ArmNetAsync);
        if (!_batteryFixed) _ = _armer.ArmAsync("battery", ArmBatteryAsync);
        bool first = _readies == 1;
        // the panel's first open finds a whole picture (the sidecar's own start-up read lands at 1.5 s)
        _o.Host.Delay(TimeSpan.FromMilliseconds(SettleMs), () => {
            if (_o.Quitting()) return;
            if (first) _ = _o.Qs.ReadAllAsync().AsTask();
            else _ = ReadAgainAsync("the sidecar started again");
        });
    }

    async Task<ArmTry> ArmVolumeAsync()
    {
        var r = await CallAsync("volwatch", new JsonObject { ["on"] = true }, WatchMs).ConfigureAwait(true);
        if (r.Ok) return Node(r.Result) is JsonObject o && QsParts.IsFalse(o["ok"]) ? ArmTry.Refused(QsParts.Str(o["reason"]) ?? "refused without a reason") : ArmTry.Armed;
        if (!ProcessPlatform.IsOldExeError(r.Error)) return ArmTry.Refused(Err(r));
        _o.Log("mantle: volume watch not armed (the sidecar exe has no volwatch yet, run npm run build:sidecar); the glyph updates when the panel opens");
        return ArmTry.Never;
    }

    async Task<ArmTry> ArmNetAsync()
    {
        var r = await CallAsync("net", new JsonObject { ["op"] = "watch", ["on"] = true, ["fast"] = _o.Qs.Watching }, WatchMs).ConfigureAwait(true);
        if (r.Ok) return ArmTry.Armed;
        bool old = ProcessPlatform.IsOldExeError(r.Error);
        if (Blocked() == null) TakeNet(NetFailure(r, "the network readout is not being watched"), "the watch could not be armed");
        return old ? ArmTry.Never : ArmTry.Refused(Err(r));
    }

    async Task<ArmTry> ArmBatteryAsync()
    {
        var r = await CallAsync("battery", new JsonObject { ["watch"] = true }, WatchMs).ConfigureAwait(true);
        if (r.Ok) {
            if (Node(r.Result) is JsonObject o) {
                if (QsParts.Str(o["watchReason"]) is { Length: > 0 } w) _o.Log("mantle: battery watch: " + w);
                TakeBattery(o, "the sidecar is ready");
            }
            return ArmTry.Armed;
        }
        bool old = ProcessPlatform.IsOldExeError(r.Error);
        if (Blocked() == null) TakeBattery(BatteryFailure(r, "the battery watch could not start"), "the watch could not be armed");
        return old ? ArmTry.Never : ArmTry.Refused(Err(r));
    }

    /// The quick-settings watch began or ended: the network is re-checked every second while somebody looks at it.
    void OnQsWatch(bool on)
    {
        if (Blocked() == null) _ = _armer.ArmAsync("network", ArmNetAsync);
    }

    static JsonObject NetFailure(PlatformReply r, string what) => new() {
        ["ok"] = false, ["state"] = "unknown", ["reason"] = ProcessPlatform.IsOldExeError(r.Error) ? OldNet : $"{what}: {Err(r)}",
    };

    static JsonObject BatteryFailure(PlatformReply r, string what) => new() {
        ["ok"] = false, ["reason"] = ProcessPlatform.IsOldExeError(r.Error) ? OldBattery : $"{what}: {Err(r)}",
    };

    // ---- gaps

    /// The sidecar is gone: nothing may go on vouching for its last word. A quit is not news.
    void OnDown(string reason)
    {
        if (_o.Quitting()) return;
        const string why = "the sidecar is down";
        if (!_volumeFixed && Volume != null && !QsParts.IsFalse(Volume["ok"])) TakeVolume(QsParts.Fail("the volume is not being read: " + reason), why);
        if (!_netFixed && Net != null && !QsParts.IsFalse(Net["ok"]))
            TakeNet(new JsonObject { ["ok"] = false, ["state"] = "unknown", ["reason"] = "the network is not being read: " + reason }, why);
        if (!_batteryFixed && Battery != null && !QsParts.IsFalse(Battery["ok"]) && !QsParts.IsFalse(Battery["present"]))
            TakeBattery(new JsonObject { ["ok"] = false, ["present"] = Battery["present"]?.DeepClone(), ["reason"] = "the battery is not being read: " + reason }, why);
    }

    /// The PC woke or was unlocked (App.OnWake).
    public void Gap(string why) => _gap.Trigger(why);

    async Task PassAsync(int pass, string why)
    {
        if (Blocked() != null) return;
        if (pass == 0) await _armer.RearmAllAsync().ConfigureAwait(true);
        await ReadAgainAsync(why).ConfigureAwait(true);
    }

    async Task ReadAgainAsync(string why)
    {
        if (Blocked() != null) return;
        _o.Log("mantle: reading the bar's readouts again: " + why);
        var qs = _o.Qs.ReadAllAsync().AsTask();
        var net = _netFixed ? Task.CompletedTask : ReadNetAsync();
        var bat = _batteryFixed ? Task.CompletedTask : ReadBatteryAsync();
        await Task.WhenAll(qs, net, bat).ConfigureAwait(true);
    }

    async Task ReadNetAsync()
    {
        var r = await CallAsync("net", new JsonObject { ["op"] = "get" }, NetMs).ConfigureAwait(true);
        TakeNet(r.Ok ? Node(r.Result) : NetFailure(r, "the network state cannot be read"), "asked for");
    }

    async Task ReadBatteryAsync()
    {
        var r = await CallAsync("battery", new JsonObject(), BatteryMs).ConfigureAwait(true);
        if (!r.Ok) TakeBattery(BatteryFailure(r, "the battery cannot be read"), "asked for");
        else if (Node(r.Result) is JsonObject o) TakeBattery(o, "asked for");
    }

    // ---- volume.get / volume.set / net.get / battery.get

    /// The newest reading of a readout; while the sidecar is still starting, its first push (at most 15 s).
    async Task<bool> FirstPushAsync(string ev)
    {
        if (_o.Platform.Status.State != PlatformState.Starting) return false;
        var tcs = new TaskCompletionSource<bool>();
        if (!_next.TryGetValue(ev, out var l)) _next[ev] = l = new();
        l.Add(tcs);
        using var t = _o.Host.Delay(TimeSpan.FromMilliseconds(StartWaitMs), () => { l.Remove(tcs); tcs.TrySetResult(false); });
        return await tcs.Task.ConfigureAwait(true);
    }

    void Arrived(string ev)
    {
        if (!_next.Remove(ev, out var l)) return;
        foreach (var t in l) t.TrySetResult(true);
    }

    public async ValueTask<JsonObject> VolumeGetAsync()
    {
        if (Volume == null || QsParts.IsFalse(Volume["ok"])) {
            bool came = Volume == null && await FirstPushAsync(VolumeEvent).ConfigureAwait(true);
            if (!came && !_volumeFixed) await _o.Qs.ReadVolumeAsync().ConfigureAwait(true);
        }
        return Volume ?? VolumeView.Reading(new JsonObject());
    }

    /// volume.set {level?, muted?}: through qs.set, so a --test run's is a dry run and the glyph hears the read-back.
    public async ValueTask<JsonObject> VolumeSetAsync(JsonElement level, JsonElement muted)
    {
        bool hasLevel = level.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null), hasMute = muted.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        if (!hasLevel && !hasMute) return QsParts.Fail("volume.set needs a level or a muted flag");
        if (hasLevel) {
            var r = await _o.Qs.SetAsync("volume", level).ConfigureAwait(true);
            if (!r.Ok) return QsParts.Fail(r.Reason ?? "the volume was not changed, and no reason was given");
        }
        if (hasMute) {
            var r = await _o.Qs.SetAsync("mute", muted).ConfigureAwait(true);
            if (!r.Ok) return QsParts.Fail(r.Reason ?? "mute was not changed, and no reason was given");
        }
        return Volume ?? VolumeView.Reading(new JsonObject());
    }

    public async ValueTask<JsonObject> NetGetAsync()
    {
        if (Net == null && !await FirstPushAsync(NetEvent).ConfigureAwait(true)) await ReadNetAsync().ConfigureAwait(true);
        return Net ?? new JsonObject { ["ok"] = false, ["state"] = "unknown", ["reason"] = NetView.NoReason };
    }

    public async ValueTask<JsonObject> BatteryGetAsync()
    {
        if (Battery == null && !await FirstPushAsync(BatteryEvent).ConfigureAwait(true)) await ReadBatteryAsync().ConfigureAwait(true);
        return Battery ?? QsParts.Fail("the battery cannot be read: the sidecar answered with nothing");
    }

    // ---- helpers

    /// A --test run's network, from its made-up Wi-Fi part, so the button and the tile never disagree.
    static JsonObject? NetFromWifi(JsonObject? w)
    {
        if (w == null) return null;
        bool on = QsParts.IsTrue(w["on"]), up = on && QsParts.IsTrue(w["connected"]);
        return new JsonObject {
            ["ok"] = true, ["state"] = up ? "connected" : on ? "disconnected" : "wifi-off", ["kind"] = up || !on ? "wifi" : "none",
            ["internet"] = up, ["adapter"] = null, ["wifi"] = w.DeepClone(), ["reason"] = null,
        };
    }

    async ValueTask<PlatformReply> CallAsync(string verb, JsonObject args, int ms)
        => await _o.Platform.CallAsync(verb, args, TimeSpan.FromMilliseconds(ms)).ConfigureAwait(true);

    static string Err(PlatformReply r) => r.Error ?? r.Outcome.ToString();

    static string Via(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("via", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "no reason given";

    static JsonObject? Node(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var o = JsonNode.Parse(e.GetRawText()) as JsonObject;
        o?.Remove("ev");
        o?.Remove("id");
        return o;
    }
}

/// <summary>volume.get, volume.set, net.get and battery.get (main.js COMMANDS), on the readouts.</summary>
public sealed class ReadoutCommands
{
    readonly BarReadouts _r;
    public ReadoutCommands(BarReadouts r) { _r = r; }

    public static IDisposable Register(ICommandBus bus, ReadoutCommands owner) => Mantle.Generated.CommandCatalog.RegisterCommands(bus, owner);

    static JsonElement Prop(JsonElement a, string name) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) ? v : default;

    /// volume.get: {ok, level 0-100 or null, muted, reason}.
    [Command("volume.get")]
    public async ValueTask<CommandResult> VolumeGet(CommandCall call)
        => CommandResult.Success(QsService.El(await _r.VolumeGetAsync().ConfigureAwait(true)));

    /// volume.set {level?, muted?}: the reading after it; a --test run's is a dry run.
    [Command("volume.set")]
    public async ValueTask<CommandResult> VolumeSet(CommandCall call)
    {
        var o = await _r.VolumeSetAsync(Prop(call.Args, "level"), Prop(call.Args, "muted")).ConfigureAwait(true);
        return QsParts.IsOk(o) ? CommandResult.Success(QsService.El(o)) : CommandResult.Fail(QsParts.Str(o["reason"]) ?? VolumeView.NoLevel);
    }

    /// net.get: the last network reading ({ok:false, reason} when it could not be read).
    [Command("net.get")]
    public async ValueTask<CommandResult> NetGet(CommandCall call)
        => CommandResult.Success(QsService.El(await _r.NetGetAsync().ConfigureAwait(true)));

    /// battery.get: the last battery reading ({ok:false, reason} when it could not be read).
    [Command("battery.get")]
    public async ValueTask<CommandResult> BatteryGet(CommandCall call)
        => CommandResult.Success(QsService.El(await _r.BatteryGetAsync().ConfigureAwait(true)));
}
