using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Usage;

// The commands, with Electron Mantle's names and answers ({ok:false, reason} when it cannot).
public sealed partial class UsageFeature
{
    void Commands()
    {
        Add("state", a => Task.FromResult(State()), evenOff: true);
        Add("power.now", _ => PowerNowAsync());
        Add("power.history", a => Task.FromResult(PowerHistoryNow(Text(a, "range"))));
        Add("power.clear", _ => Task.FromResult(ClearPower()));
        Add("screentime.get", _ => Task.FromResult(ScreenNow()));
        Add("screentime.set", SetScreenTime);
        Add("screentime.clear", _ => Task.FromResult(ClearScreenTime()));
        Add("icons", Icons);
        Add("cost", _ => Cost());
        if (!_ctx.Flags.Test) return;
        Add("test.clock", a => { _testNow = Num(a, "now") is { } t ? (long)t : null; return Task.FromResult(Yes()); });
        Add("test.inject", Inject);
        Add("test.sample", async a => {
            if (Prop(a, "sample") is { ValueKind: JsonValueKind.Object } s) _testSamples.Enqueue(s.Clone());
            if (Prop(a, "tick").ValueKind != JsonValueKind.True) return new JsonObject { ["ok"] = true, ["queued"] = _testSamples.Count };
            return new JsonObject { ["ok"] = true, ["said"] = await Tick(Now()) };
        });
        Add("test.housekeep", _ => { Housekeep(); return Task.FromResult(new JsonObject { ["ok"] = true, ["runs"] = _houseRuns, ["armed"] = _house != null, ["everyMs"] = Day }); });
    }

    void Add(string verb, Func<JsonElement, Task<JsonObject>> work, bool evenOff = false) => _ctx.Command(verb, async c => {
        JsonObject reply;
        try { reply = await Run(() => _stopped ? Task.FromResult(No("Mantle is closing")) : !_o.Enabled && !evenOff ? Task.FromResult(WhenOff()) : work(c.Args)).ConfigureAwait(true); }
        catch (Exception e) { reply = No(UsageWords.Scrub("Something went wrong: " + PlatformWords.Why(e))); }
        return CommandResult.Success(FeatureOptions.Parse(reply.ToJsonString()));
    });

    static JsonObject Yes() => new() { ["ok"] = true };
    static JsonObject No(string reason) => new() { ["ok"] = false, ["reason"] = reason };
    static JsonObject WhenOff() => new() { ["ok"] = false, ["off"] = true, ["reason"] = Off };
    static JsonArray Arr(IEnumerable<JsonNode> items) => new(items.ToArray<JsonNode?>());
    static JsonArray Words(IEnumerable<string> lines) => Arr(lines.Select(l => (JsonNode)JsonValue.Create(l)));
    IEnumerable<string> StoreNotes(string about) => _store.Notes.Where(n => n.StartsWith(about, StringComparison.Ordinal));

    JsonObject State()
    {
        var r = new JsonObject { ["ok"] = true, ["on"] = _o.Enabled, ["power"] = _o.Power, ["screentime"] = _o.ScreenTime, ["idleMin"] = _o.IdleMin,
            ["reason"] = !_o.Enabled ? Off : _healthCmds };
        if (!_o.Enabled) r["off"] = true;
        return r;
    }

    JsonObject ScreenNow()
    {
        long now = Now();
        CheckGap(now);
        var v = _st.View(now);
        var notes = StoreNotes("Screen").ToList();
        if (_o.ScreenTime) {
            if ((_ready ? _healthCmds ?? _watchWhy : Restarting) is { } why) notes.Add(why);
            if (_ready && _watchNote != null) notes.Add(_watchNote);
        }
        static JsonObject Of(ScreenDayView d)
        {
            var o = new JsonObject { ["date"] = d.Date, ["totalSec"] = d.TotalSec };
            if (d.Hours != null) o["hours"] = Arr(d.Hours.Select(h => (JsonNode)JsonValue.Create(h)));
            o["apps"] = Arr(d.Apps.Select(a => new JsonObject { ["key"] = a.Key, ["name"] = a.Name, ["icon"] = a.Icon, ["seconds"] = a.Seconds }));
            return o;
        }
        return new JsonObject {
            ["ok"] = true, ["on"] = _o.ScreenTime, ["idleMin"] = _o.IdleMin, ["keptDays"] = v.KeptDays,
            ["today"] = Of(v.Today), ["days"] = Arr(v.Days.Select(Of)), ["since"] = v.Since, ["current"] = Current(v.Current), ["paused"] = v.Paused, ["notes"] = Words(notes),
        };
    }

    static JsonObject? Current((string Key, string Name)? c) => c is { } x ? new JsonObject { ["key"] = x.Key, ["name"] = x.Name } : null;

    async Task<JsonObject> SetScreenTime(JsonElement a)
    {
        if (Prop(a, "on") is not { ValueKind: JsonValueKind.True or JsonValueKind.False } v) return No("Say whether screen time should be on or off");
        bool on = v.ValueKind == JsonValueKind.True;
        var (wrote, o) = await OnHost(async () => (await _ctx.Settings.SetAsync("screentime", on).ConfigureAwait(true), Read()));
        if (!wrote.Ok) return No(wrote.Reason is { Length: > 0 } why ? why : "The setting was not saved");
        Apply(o);                                                    // Mantle Settings may say so too: applying twice is harmless
        return new JsonObject { ["ok"] = true, ["on"] = on };
    }

    JsonObject ClearScreenTime()
    {
        int n = _st.Clear(Now());
        _iconAsking.Clear();
        var why = _store.ClearScreentime();
        _st.Dirty = why != null;                                     // a file that would not go is written over, empty, at the next beat
        if (why != null) return No(why);
        Say($"screen time history cleared ({n} day{(n == 1 ? "" : "s")})");
        return new JsonObject { ["ok"] = true, ["cleared"] = n };
    }

    async Task<JsonObject> Icons(JsonElement a)
    {
        if (Prop(a, "paths") is not { ValueKind: JsonValueKind.Array } list) return No("No program paths were given");
        var icons = new JsonObject();
        var why = new JsonObject();
        foreach (string p in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Distinct(StringComparer.Ordinal).ToList()) {
            string? no = null, got = null;
            if (p.Length > 1024 || !(p.Length > 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/' || p.StartsWith(@"\\", StringComparison.Ordinal)))
                no = "This is not a program on this PC";
            else if (icons.Count >= IconsMax) no = $"Only {IconsMax} icons are handed over at a time";
            else if (_h.Icon is not { } ask) no = "Windows had no icon for it";
            else {
                try {
                    var r = await OnHost(() => new ValueTask<UsageIcon>(ask(p)));
                    got = r.DataUrl;
                    if (got == null) no = r.Known ? "Windows had no icon for it" : Restarting;
                }
                catch (Exception e) { Say("an icon could not be read: " + PlatformWords.Kind(e)); no = "Windows had no icon for it"; }
            }
            if (icons.Count < IconsMax) icons[p] = got;
            if (no != null) why[p] = no;
        }
        return new JsonObject { ["ok"] = true, ["icons"] = icons, ["why"] = why };
    }

    async Task<JsonObject> Cost()
    {
        double? watch = null;
        if (_ready && _watchSent is { } sent && sent != "off") {
            var r = await Call("usage.watch", new JsonObject { ["op"] = "status" }, 3000);
            if (r.Ok) watch = Num(r.Result, "cpuMs");
        }
        if (_queue is UsageQueue q) _cost.NodeCpuUs = q.BusyUs;
        var c = _cost.Reply(Now(), Environment.ProcessorCount, watch);
        return new JsonObject { ["ok"] = true, ["since"] = c.Since, ["samples"] = c.Samples, ["sampleMsAvg"] = c.SampleMsAvg, ["sidecarCpuMs"] = c.SidecarCpuMs,
            ["nodeCpuMs"] = c.NodeCpuMs, ["watchCpuMs"] = c.WatchCpuMs, ["fgEvents"] = c.FgEvents, ["avgCpuPct"] = c.AvgCpuPct };
    }

    async Task<JsonObject> Inject(JsonElement a)
    {
        int n = 0;
        if (Prop(a, "events") is { ValueKind: JsonValueKind.Array } list)
            foreach (var e in list.EnumerateArray()) {
                if (Num(e, "at") is { } at) _testNow = (long)at;
                await OnEvent(EventOf(e));
                n++;
            }
        var v = _st.View(Now());
        return new JsonObject { ["ok"] = true, ["applied"] = n, ["paused"] = v.Paused, ["current"] = Current(v.Current), ["counting"] = _st.Counting };
    }
}
