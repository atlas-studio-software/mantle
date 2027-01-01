using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Usage;

// The readings: one every 5 minutes for the history, two a second apart for what uses the power now.
public sealed partial class UsageFeature
{
    readonly SemaphoreSlim _oneReading = new(1, 1);
    readonly List<double> _rates = [];
    readonly Dictionary<string, string> _livePaths = new(StringComparer.Ordinal);      // in memory only, never on the disk
    readonly Queue<System.Text.Json.JsonElement> _testSamples = new();
    PowerSample? _base, _last;
    long _lastAt;
    bool _slept, _acFlip;
    UsageCost _cost = null!;
    Task<JsonObject>? _nowAsked;

    void NewBase() { _base = null; _rates.Clear(); }

    /// <summary>One reading, never two at once.</summary>
    async Task<(PowerSample? Sample, string? Why)> TakeSample()
    {
        await _oneReading.WaitAsync();
        try {
            if (!_testSamples.TryDequeue(out var raw)) {
                if (!_ready) return (null, Restarting);
                var r = await Call("usage.sample", new JsonObject { ["procs"] = true }, 8000);
                if (!r.Ok) return (null, Refused(r, "usage.sample"));
                Answered("usage.sample");
                raw = r.Result;
            }
            var (cur, why) = UsageReading.Read(raw);
            if (cur == null) { Say("a reading was not usable: " + why); return (null, Unreadable); }
            _cost.Samples++;
            _cost.SampleMs += Num(raw, "ms") ?? 0;
            _cost.SidecarCpuMs += Num(raw, "cpuMs") ?? 0;
            if (!_o.Measures) return (cur, null);                    // switched off meanwhile: nothing of it is remembered
            foreach (var p in cur.Snap.Procs) if (!string.IsNullOrEmpty(p.Path)) _livePaths[UsageApps.ExeKey(p.File, p.Path)] = p.Path;
            _last = cur;
            _lastAt = Now();
            return (cur, null);
        }
        finally { _oneReading.Release(); }
    }

    /// <summary>The 5 minutes since the last reading, kept. Null = kept, or a reason there is none.</summary>
    string? Bucket(PowerSample cur, long now)
    {
        var prev = _base;
        var between = new PowerBetween(_pid, _slept, _acFlip, _o.Counts, _rates.ToArray());
        NewBase();
        _base = cur;
        _slept = _acFlip = false;
        if (prev == null) return "the first reading";
        var (bucket, gap) = PowerHistory.MakeBucket(prev, cur, between);
        return bucket == null ? gap : _store.AppendBucket(bucket, now);
    }

    /// <summary>A battery reading taken in between feeds the next bucket's total.</summary>
    void KeepRate(PowerSample s) { if (_base != null && s.Battery?.Rate is < 0 and { } rate && _rates.Count < 200) _rates.Add(rate); }

    async Task<JsonObject> PowerNowAsync()
    {
        if (!_o.Power) return No(PowerOff);
        if (_nowAsked is { } under) return (JsonObject)(await under).DeepClone();      // one reading for everyone who asks meanwhile
        var mine = ReadNow();
        _nowAsked = mine;
        try { return await mine; }
        finally { if (_nowAsked == mine) _nowAsked = null; }
    }

    async Task<JsonObject> ReadNow()
    {
        var prev = Now() - _lastAt is >= 0 and < NowFresh ? _last : null;
        if (prev == null) {
            (prev, var why) = await TakeSample();
            if (prev == null) return No(why!);
            KeepRate(prev);
        }
        await Wait(NowGap);
        if (_stopped || !_o.Measures) return No(_o.Power ? Off : PowerOff);
        var (cur, no) = await TakeSample();
        if (cur == null) return No(no!);
        KeepRate(cur);
        if (!_o.Measures) return No(_o.Power ? Off : PowerOff);
        var n = PowerShare.Now(prev, cur, _pid);
        return new JsonObject {
            ["ok"] = true, ["at"] = n.At, ["windowMs"] = n.WindowMs, ["source"] = n.Source,
            ["battery"] = new JsonObject { ["percent"] = n.Battery.Percent, ["charging"] = n.Battery.Charging, ["chargeMw"] = n.Battery.ChargeMw,
                ["secondsLeft"] = n.Battery.SecondsLeft, ["why"] = n.Battery.Why },
            ["total"] = new JsonObject { ["mw"] = n.Total.Mw, ["why"] = n.Total.Why },
            ["chip"] = new JsonObject { ["pkgMw"] = n.Chip.PkgMw, ["coresMw"] = n.Chip.CoresMw, ["gfxMw"] = n.Chip.GfxMw, ["why"] = n.Chip.Why },
            ["shareOf"] = n.ShareOf,
            ["rows"] = Arr(n.Rows.Select(r => new JsonObject { ["key"] = r.Key, ["kind"] = r.Kind, ["name"] = r.Name, ["path"] = r.Path,
                ["share"] = r.Share, ["mw"] = r.Mw, ["why"] = r.Why })),
            ["caption"] = n.Caption,
            ["notes"] = Words(n.Notes.Concat(StoreNotes("Power"))),
        };
    }

    JsonObject PowerHistoryNow(string? range)
    {
        if (range is not ("today" or "24h")) return No("Pick a range: today or the last 24 hours");
        long now = Now();
        var v = PowerHistory.View(_store.Buckets(now), range == "today", now, _days, _livePaths);
        var notes = StoreNotes("Power").ToList();
        if (!_o.Power) notes.Add("Power use is off in Mantle Settings, so nothing new is measured");
        return new JsonObject {
            ["ok"] = true, ["range"] = v.Range, ["from"] = v.From, ["to"] = v.To, ["shareOf"] = v.ShareOf,
            ["hours"] = Arr(v.Hours.Select(h => new JsonObject { ["t"] = h.T, ["chipWh"] = h.ChipWh, ["totalWh"] = h.TotalWh, ["power"] = h.Power, ["covered"] = h.Covered })),
            ["perApp"] = v.PerApp, ["perAppWhy"] = v.PerAppWhy,
            ["rows"] = Arr(v.Rows.Select(r => new JsonObject { ["key"] = r.Key, ["kind"] = r.Kind, ["name"] = r.Name, ["path"] = r.Path,
                ["share"] = r.Share, ["wh"] = r.Wh, ["why"] = r.Why })),
            ["totals"] = new JsonObject { ["chipWh"] = v.Totals.ChipWh, ["totalWh"] = v.Totals.TotalWh, ["totalWhy"] = v.Totals.TotalWhy,
                ["coveredMs"] = v.Totals.CoveredMs, ["spanMs"] = v.Totals.SpanMs },
            ["empty"] = v.Empty,
            ["emptyWhy"] = v.Empty && !_o.Power ? "Power use is off in Mantle Settings, so nothing was measured" : v.EmptyWhy,
            ["caption"] = v.Caption, ["notes"] = Words(notes),
        };
    }

    JsonObject ClearPower()
    {
        int n = _store.Buckets(Now()).Count;
        var why = _store.ClearPower();
        NewBase();
        if (why != null) return No(why);
        Say($"power history cleared ({n} reading{(n == 1 ? "" : "s")})");
        return new JsonObject { ["ok"] = true, ["cleared"] = n };
    }
}
