using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.AppPower;

/// <summary>
/// App power (lib/features/apppower.js): CPU, memory and graphics limits per app, set from the top bar's meters.
/// One rule per app; the remembered ones are in features\apppower.json, in Electron's shape. The WHOLE table goes to
/// the helper (sidecar/AppPower.cs) on every change and each time the helper starts; it applies the rules, also to
/// processes started later, and gives an app back to Windows when its rule is gone. Turning the feature off sends an
/// empty table. Quitting Mantle leaves apps as they are; the next start takes them over again.
/// <para>Commands: <c>apppower.set {key, change, remember}</c>, <c>remember {key, on}</c>, <c>trim {key}</c>,
/// <c>reset {key}</c>, <c>rules</c>, <c>forget {key}</c>, <c>resetAll</c>, <c>restoreRules {rules}</c>. Each answers
/// {ok, reason, ...}, the first four with the app's new <c>row</c> (<see cref="AppPowerLive"/>).</para>
/// <para>Only a --live run changes an app. Any other run sends dryRun, so the helper checks everything and writes
/// nothing; the replies and rows say so. The one exception is a --test run's own throwaway app,
/// MANTLE_APPPOWER_TEST_EXE.</para>
/// </summary>
[Feature("apppower", "App power (CPU, memory and graphics limits)", true)]
public sealed partial class AppPowerFeature : IFeature
{
    public const string Off = "App power is turned off in Mantle’s tray menu";
    public const string NoAnswer = "Windows didn’t answer in time. Try again in a moment";
    public const string Gone = "That app has closed or left the list. Open the meter again";
    public const string TestOnly = "This test copy of Mantle only changes its own test app, so it left this one alone";
    public const string NotDone = "Mantle’s helper couldn’t make that change. Try again in a moment";
    public const string HelperStarting = "Mantle’s helper is starting. Try again in a moment";
    public const string NotSaved = "Mantle couldn’t save this for next time";
    const string NotPutBack = "Windows didn’t take back every app limit yet. Mantle keeps trying";
    const string NotApplied = "Your saved app limits aren’t on yet. Mantle keeps trying";
    const int KeyMax = 1200, RestoreMax = 200, RetryTries = 3;
    static readonly TimeSpan CallTime = TimeSpan.FromSeconds(5), TrimTime = TimeSpan.FromSeconds(8), CapsTime = TimeSpan.FromSeconds(6), RetryIn = TimeSpan.FromSeconds(5);

    [GeneratedRegex("passive", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PassiveRe();
    [GeneratedRegex("time|answer|not running|exited|restart|gone|closed", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NoAnswerRe();

    readonly AppPowerLive _live;
    readonly string? _burnerAsked;
    readonly SemaphoreSlim _one = new(1, 1);     // one change at a time: each rolls back to what it found
    Task _sending = Task.CompletedTask;
    HostClock? _clock;
    IFeatureContext _ctx = null!;
    IDisposable? _retry;
    string _burner = "";
    int _tries;
    bool _writes, _up, _stopped, _unhealthy;

    public AppPowerFeature() : this(AppPowerLive.Shared, null, Environment.GetEnvironmentVariable("MANTLE_APPPOWER_TEST_EXE")) { }
    /// For the tests: their own state, a clock on manual time, and the throwaway app's name.
    public AppPowerFeature(AppPowerLive live, HostClock? clock, string? burner = null) { _live = live; _clock = clock; _burnerAsked = burner; }

    readonly record struct Got(JsonObject? Result, string? Reason) { public bool Ok => Result != null; }

    bool Dry(string exe) => !_writes && !(_burner.Length > 0 && exe.Equals(_burner, StringComparison.OrdinalIgnoreCase));
    static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _clock ??= new HostClock(null, SynchronizationContext.Current);
        _writes = ctx.Flags.Live && !ctx.Flags.Test;
        _burner = ctx.Flags.Test ? AppPowerRules.ExeOf(_burnerAsked) : "";
        _live.Running = false;
        _live.Test = !_writes;
        _live.Rules.Clear();
        _live.Status.Clear();
        LoadRules();
        _live.OnChange = () => _ = Send();

        Verb("set", SetAsync);
        Verb("remember", RememberAsync);
        Verb("trim", TrimAsync, alone: false);
        Verb("reset", ResetAsync);
        Verb("rules", _ => Task.FromResult(new JsonObject { ["ok"] = true, ["on"] = ctx.Enabled, ["rules"] = ListRules(), ["test"] = _live.Test }), alone: false, whenOff: true);
        Verb("forget", ForgetAsync);
        Verb("resetAll", ResetAllAsync);
        Verb("restoreRules", RestoreRulesAsync);

        ctx.Platform.On("apppower", e => OnHelper(JsonNode.Parse(e.Body.GetRawText()) as JsonObject));
        ctx.Platform.OnReady(() => { _tries = 0; _ = Start(); });
        ctx.OnEnabled(on =>
        {
            _live.Running = on && _up;
            _tries = 0;
            _ = Apply();     // off: an empty table hands every app back to Windows; on: the rules again
        });
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        _retry?.Dispose();
        _live.Running = false;
        _live.OnChange = null;
        return ValueTask.CompletedTask;
    }

    void Verb(string name, Func<JsonObject, Task<JsonObject>> work, bool alone = true, bool whenOff = false) => _ctx.Command(name, async call =>
    {
        var args = call.Args.ValueKind == JsonValueKind.Object ? JsonNode.Parse(call.Args.GetRawText()) as JsonObject ?? new() : new();
        if (alone) await _one.WaitAsync().ConfigureAwait(true);
        try { return CommandResult.Success(Json(whenOff || _ctx.Enabled ? await work(args).ConfigureAwait(true) : No(Off))); }
        finally { if (alone) _one.Release(); }
    });

    static JsonElement Json(JsonObject o) { using var d = JsonDocument.Parse(o.ToJsonString()); return d.RootElement.Clone(); }
    static JsonObject No(string? reason, JsonObject? row = null)
    {
        var o = new JsonObject { ["ok"] = false, ["reason"] = reason };
        if (row != null) o["row"] = row;
        return o;
    }

    // ------------------------------------------------------------------ the saved rules
    void LoadRules()
    {
        int dropped = 0;
        if (_ctx.Settings.TryGet("rules", out var saved) && saved.ValueKind == JsonValueKind.Array)
            foreach (var x in saved.EnumerateArray())
            {
                if (AppPowerRules.Clean(JsonNode.Parse(x.GetRawText())) is { } r) _live.Rules[r.Key] = r with { Remember = true };
                else dropped++;
            }
        if (dropped > 0) _ctx.Log($"app power: {dropped} saved rule(s) were not valid and were skipped");
    }

    async Task<string?> Save()
    {
        var w = await _ctx.Settings.SetAsync("rules", new JsonArray(_live.Rules.Values.Where(r => r.Remember).Select(r => (JsonNode?)r.ToStored()).ToArray())).ConfigureAwait(true);
        if (w.Ok) return null;
        _ctx.Log($"app power: saving the rules failed: {w.Reason}");
        return NotSaved;
    }

    void PutBack(KeyValuePair<string, AppPowerRule>[] rules)
    {
        _live.Rules.Clear();
        foreach (var (k, v) in rules) _live.Rules[k] = v;
    }

    // ------------------------------------------------------------------ the helper
    async Task<Got> Ask(string verb, JsonObject args, TimeSpan? time = null)
    {
        var r = await _ctx.Platform.CallAsync(verb, args, time ?? CallTime).ConfigureAwait(true);
        var o = r.Ok && r.Result.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Result.GetRawText()) as JsonObject : null;
        if (o != null && AppPowerRules.Bool(o["ok"]) != false) return new(o, null);
        var why = AppPowerRules.Text(o?["reason"]) is { Length: > 0 } w ? PlainWords.Plain(w) : null;
        var err = r.Error ?? AppPowerRules.Text(o?["error"]) ?? "";
        _ctx.Log($"app power: {verb} failed: {(err.Length > 0 ? err : why ?? "no reason")}");
        return new(null, !string.IsNullOrEmpty(why) ? why : PassiveRe().IsMatch(err) ? TestOnly
            : r.Outcome is not (PlatformOutcome.Ok or PlatformOutcome.Failed) || err.Length == 0 || NoAnswerRe().IsMatch(err) ? NoAnswer : NotDone);
    }

    static JsonObject WithDry(JsonObject args, bool dry) { if (dry) args["dryRun"] = true; return args; }
    Task<Got> AskPref(string path, string exe, string pref) => Ask("apppower.gpupref", WithDry(new() { ["path"] = path, ["pref"] = pref }, Dry(exe)));

    /// The table, one send at a time: each reads the rules when its turn comes, so the last one sent is the latest.
    Task<string?> Send()
    {
        var mine = After(_sending);
        _sending = mine;
        return mine;

        async Task<string?> After(Task before)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            if (!_up) return HelperStarting;
            var table = _ctx.Enabled ? _live.Table() : new List<AppPowerRule>();
            if (!_writes && _burner.Length > 0)      // a test's own throwaway app is changed for real
            {
                var own = await Ask("apppower.rules", new() { ["rules"] = AppPowerRules.ForSidecar(table.Where(r => !Dry(r.Exe))) }).ConfigureAwait(true);
                if (!own.Ok) return own.Reason;
            }
            var got = await Ask("apppower.rules", WithDry(new() { ["rules"] = AppPowerRules.ForSidecar(table) }, !_writes)).ConfigureAwait(true);
            if (!got.Ok) return got.Reason;
            _live.Status.Clear();
            TakeStatus(got.Result!["status"]);
            Healthy();
            return null;
        }
    }

    void TakeStatus(JsonNode? list)
    {
        foreach (var s in (list as JsonArray ?? new()).OfType<JsonObject>())
            if (AppPowerRules.Text(s["key"]) is { } key)
                _live.Status[key] = new(AppPowerRules.Int(s["applied"]) ?? 0, Denied(s["denied"]), AppPowerRules.Bool(s["shared"]));
    }

    static List<AppPowerDenied> Denied(JsonNode? list) => (list as JsonArray ?? new()).OfType<JsonObject>()
        .Select(d => new AppPowerDenied(AppPowerRules.Text(d["access"]) ?? "", AppPowerRules.Int(d["n"]) ?? 0)).ToList();

    void OnHelper(JsonObject? e)
    {
        if (_stopped || e == null) return;
        if (e["status"] is JsonArray status) { if (_writes) TakeStatus(status); }
        else if (AppPowerRules.Text(e["reason"]) is { Length: > 0 } why) _ctx.Log($"app power: {why}");     // one pass of its watcher failed; it goes on
    }

    /// The helper has just started, the first time or again.
    async Task Start()
    {
        _up = true;
        var caps = await Ask("apppower.caps", new(), CapsTime).ConfigureAwait(true);
        if (_stopped) return;
        if (caps.Ok)
        {
            var c = AppPowerCaps.From(caps.Result);
            _live.Caps = c with { GpuLowWhy = c.GpuLowWhy is { Length: > 0 } w ? PlainWords.Plain(w) : null };
            if (AppPowerRules.Text(caps.Result!["gpuLowCode"]) is { Length: > 0 } code) _ctx.Log($"app power: graphics priority is not available here (Windows status {code})");
        }
        else _ctx.Log("app power: the graphics checks did not answer; graphics controls stay hidden");
        _live.Running = _ctx.Enabled;
        await Apply().ConfigureAwait(true);
    }

    /// Send the table with nobody waiting for the answer: a failure is shown on the feature and tried again.
    async Task Apply()
    {
        _retry?.Dispose();
        _retry = null;
        var why = await Send().ConfigureAwait(true);
        if (_stopped || !_up || why == null) return;
        if (_live.Rules.Count == 0 || !_writes) { Healthy(); return; }     // no app is held to anything; `Ask` has logged why
        _ctx.Log($"app power: the table was not taken (try {_tries + 1}, on {_ctx.Enabled}, {_live.Rules.Count} rule(s)): {why}");
        bool again = ++_tries <= RetryTries;
        _unhealthy = true;
        _ctx.Health(false, again ? _ctx.Enabled ? NotApplied : NotPutBack : _ctx.Enabled ? $"Your saved app limits aren’t on: {why}" : $"Some apps still have their limits: {why}");
        if (again) { _retry?.Dispose(); _retry = _clock!.Later(RetryIn, () => { if (!_stopped) _ = _live.Caps.Gpus == null ? Start() : Apply(); }); }
    }

    void Healthy()
    {
        _tries = 0;
        _retry?.Dispose();
        _retry = null;
        if (_stopped || !_unhealthy) return;
        _unhealthy = false;
        _ctx.Health(true);
        _ctx.Log("app power: the table is applied again");
    }

    // ------------------------------------------------------------------ the panel
    (string Key, AppPowerKnown Info)? Named(JsonObject a) =>
        AppPowerRules.Text(a["key"]) is { Length: > 0 and <= KeyMax } key && _live.Find(key) is { } info ? (key, info) : null;

    async Task<JsonObject> SetAsync(JsonObject a)
    {
        if (Named(a) is not var (key, info)) return No(Gone);
        var cur = _live.Rules.TryGetValue(key, out var r) ? r : null;
        var label = cur?.Label ?? info.Label;
        if (AppPowerRules.ProtectedWhy(info.Exe, info.Path, info.Access, label, _live.OwnExe) is { } why) return No(why);
        var change = AppPowerRules.Apply(cur?.Set, a["change"] as JsonObject, _live.Caps);
        if (change.Set is not { } set) return No(change.Reason, _live.Row(key));
        var pref = cur?.Set.GpuPref ?? "default";
        bool prefChange = a["change"]!.AsObject().ContainsKey("gpuPref");
        if (prefChange)
        {
            if (info.Path == null) return No("Mantle couldn’t find where this app lives, so it can’t set its graphics preference", _live.Row(key));
            var g = await AskPref(info.Path, info.Exe, set.GpuPref).ConfigureAwait(true);
            if (!g.Ok) return No(g.Reason, _live.Row(key));
        }
        if (set.IsDefault) _live.Rules.Remove(key);
        else _live.Rules[key] = new(key, info.Exe, info.Path, label, set, AppPowerRules.Bool(a["remember"]) != false, Now);
        if (await Send().ConfigureAwait(true) is { } failed)     // not taken: the old rule again, so what is shown stays true
        {
            if (cur != null) _live.Rules[key] = cur; else _live.Rules.Remove(key);
            if (prefChange && pref != set.GpuPref) await AskPref(info.Path!, info.Exe, pref).ConfigureAwait(true);
            return No(failed, _live.Row(key));
        }
        var saved = await Save().ConfigureAwait(true);
        var o = new JsonObject { ["ok"] = true, ["row"] = _live.Row(key), ["reason"] = saved };
        return WithDry(o, Dry(info.Exe));
    }

    async Task<JsonObject> RememberAsync(JsonObject a)
    {
        if (Named(a) is not var (key, _) || !_live.Rules.TryGetValue(key, out var r)) return No("There is nothing set for this app to remember");
        _live.Rules[key] = r with { Remember = AppPowerRules.True(a["on"]) };
        if (await Save().ConfigureAwait(true) is not { } why) return new() { ["ok"] = true, ["row"] = _live.Row(key) };
        _live.Rules[key] = r;
        return No(why, _live.Row(key));
    }

    async Task<JsonObject> TrimAsync(JsonObject a)
    {
        if (Named(a) is not var (_, info)) return No(Gone);
        if (AppPowerRules.ProtectedWhy(info.Exe, info.Path, info.Access, info.Label, _live.OwnExe) is { } why) return No(why);
        var r = await Ask("apppower.trim", WithDry(new() { ["match"] = AppPowerRules.Match(info.Exe, info.Path) }, Dry(info.Exe)), TrimTime).ConfigureAwait(true);
        if (r.Result is not { } x) return No(r.Reason);
        long n = AppPowerRules.Int(x["n"]) ?? 0;
        var deny = AppPowerRules.DenyWords(info.Label, n, Denied(x["denied"]));
        if (n == 0 && deny != null) return No(deny);
        if (AppPowerRules.True(x["dryRun"])) return new() { ["ok"] = true, ["freed"] = 0, ["dryRun"] = true, ["text"] = "Test run: nothing was freed" };
        long freed = Math.Max(0, (AppPowerRules.Int(x["before"]) ?? 0) - (AppPowerRules.Int(x["after"]) ?? 0));
        return new() { ["ok"] = true, ["freed"] = freed, ["text"] = freed >= AppPowerRules.MB ? "Freed " + AppPowerRules.Bytes(freed) : "Nothing more to free right now", ["reason"] = deny };
    }

    async Task<JsonObject> ResetAsync(JsonObject a)
    {
        if (Named(a) is not var (key, info)) return No(Gone);
        return await BackToNormal(new[] { key }).ConfigureAwait(true) is { } why ? No(why, _live.Row(key)) : WithDry(new() { ["ok"] = true, ["row"] = _live.Row(key) }, Dry(info.Exe));
    }

    /// Change the rules as <paramref name="edit"/> says and make Windows match. All of it, or none: a refusal puts the
    /// graphics preferences already written and every rule back. Null when done, else the reason.
    async Task<string?> Change(Action edit)
    {
        var before = _live.Rules.ToArray();
        edit();
        var was = before.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        var prefs = was.Keys.Union(_live.Rules.Keys).Select(k => (Old: was.GetValueOrDefault(k), New: _live.Rules.GetValueOrDefault(k)))
            .Select(x => (Rule: x.New ?? x.Old!, From: x.Old?.Set.GpuPref ?? "default", To: x.New?.Set.GpuPref ?? "default"))
            .Where(x => x.From != x.To && x.Rule.Path != null).ToList();
        string? why = null;
        int done = 0;
        foreach (var p in prefs)
        {
            why = (await AskPref(p.Rule.Path!, p.Rule.Exe, p.To).ConfigureAwait(true)).Reason;
            if (why != null) break;
            done++;
        }
        why ??= await Send().ConfigureAwait(true);
        if (why == null) return null;
        foreach (var p in prefs.Take(done)) await AskPref(p.Rule.Path!, p.Rule.Exe, p.From).ConfigureAwait(true);
        PutBack(before);
        return why;
    }

    async Task<string?> BackToNormal(IEnumerable<string> keys) =>
        await Change(() => { foreach (var k in keys) _live.Rules.Remove(k); }).ConfigureAwait(true) ?? await Save().ConfigureAwait(true);

    // ------------------------------------------------------------------ Mantle Settings' list
    static JsonObject Listed(AppPowerRule r) => new() { ["key"] = r.Key, ["exe"] = r.Exe, ["path"] = r.Path, ["label"] = r.Label, ["set"] = r.Set.ToJson() };

    JsonArray ListRules() => new(_live.Rules.Values.OrderBy(r => r.Label, StringComparer.Create(CultureInfo.CurrentCulture, true)).Select(r =>
    {
        var o = Listed(r);
        o["summary"] = AppPowerRules.Summary(r.Set);
        o["remembered"] = r.Remember;
        return (JsonNode?)o;
    }).ToArray());

    JsonObject Rules(JsonObject o) { o["rules"] = ListRules(); return WithDry(o, !_writes); }

    async Task<JsonObject> ForgetAsync(JsonObject a)
    {
        var key = AppPowerRules.Text(a["key"]) ?? "";
        if (!_live.Rules.ContainsKey(key)) return No("That rule is already gone");
        return await BackToNormal(new[] { key }).ConfigureAwait(true) is { } why ? No(why) : Rules(new() { ["ok"] = true });
    }

    async Task<JsonObject> ResetAllAsync(JsonObject _)
    {
        var removed = new JsonArray(_live.Rules.Values.Select(r => { var o = Listed(r); o["remember"] = r.Remember; return (JsonNode?)o; }).ToArray());
        return await BackToNormal(_live.Rules.Keys.ToArray()).ConfigureAwait(true) is { } why ? No(why) : Rules(new() { ["ok"] = true, ["removed"] = removed });
    }

    /// Undo for Remove and Reset all: the rules those returned, as they were.
    async Task<JsonObject> RestoreRulesAsync(JsonObject a)
    {
        var back = (a["rules"] as JsonArray ?? new()).Take(RestoreMax)
            .Select(x => AppPowerRules.Clean(x) is { } r ? r with { At = Now, Remember = r.Remember && AppPowerRules.Bool(x!["remembered"]) != false } : null)
            .OfType<AppPowerRule>().ToList();
        if (back.Count == 0) return No("There was nothing to put back");
        if (await Change(() => { foreach (var r in back) _live.Rules[r.Key] = r; }).ConfigureAwait(true) is { } why) return No(why);
        var saved = await Save().ConfigureAwait(true);
        return Rules(new() { ["ok"] = true, ["restored"] = back.Count, ["reason"] = saved });
    }
}
