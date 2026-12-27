using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Data;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>The real road: the sidecar, the command bus, Mantle's events and Mantle Settings' own file. One for the whole
/// window, made by <see cref="SettingsFeature.Road"/> and used on the host thread only.</summary>
public sealed class SettingsRoad : ISettingsRoad
{
    /// The words when a test run's answer does not say it was a dry run: it is not trusted.
    public const string NotDry = "this is a test run, and the answer does not say that nothing was changed";
    const int QsRenewMs = 30_000;   // the lease on qs.watch runs out after 90 s (QsService)

    readonly IPlatform _platform;
    readonly ICommandBus _bus;
    readonly IEvents _events;
    readonly IStore _store;
    readonly HostClock _clock;
    readonly Action<string> _log;
    readonly Func<string?>? _owner;
    int _qs;
    IDisposable? _renew;

    /// <param name="owner">The Settings window as a decimal HWND, so the administrator prompt comes up over it.</param>
    public SettingsRoad(IPlatform platform, ICommandBus bus, IEvents events, IStore store, HostClock clock, bool test, Action<string> log, Func<string?>? owner = null)
    { _platform = platform; _bus = bus; _events = events; _store = store; _clock = clock; Test = test; _log = log; _owner = owner; }

    public bool Test { get; }

    public async Task<Reading> VerbAsync(string verb, JsonObject? args, int timeoutMs)
    {
        try
        {
            var r = await _platform.CallAsync(verb, args, TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(true);
            return r.Ok ? Reading.Of(r.Result) : Reading.Fail(r.Error ?? "");
        }
        catch (Exception e) { return Broke(verb, e); }
    }

    public async Task<Reading> ChangeAsync(string verb, JsonObject args, int timeoutMs)
    {
        if (!Test) return await VerbAsync(verb, args, timeoutMs).ConfigureAwait(true);
        var dry = (JsonObject)args.DeepClone();
        dry["dryRun"] = true;
        var r = await VerbAsync(verb, dry, timeoutMs).ConfigureAwait(true);
        if (!r.Ok || r.Yes("dryRun")) return r;
        _log($"{verb} did not answer a dry run as one");
        return Reading.Fail(NotDry);
    }

    public async Task<Reading> CommandAsync(string command, JsonObject? args)
    {
        try
        {
            var r = await _bus.CallAsync(command, args, "settings").ConfigureAwait(true);
            return r.Ok ? Reading.Of(r.Result) : Reading.Fail(r.Error ?? "");
        }
        catch (Exception e) { return Broke(command, e); }
    }

    public async Task<Reading> ElevateAsync(string action, JsonObject args, string section)
    {
        if (Elevation.BadName(action) is { } bad) return Reading.Fail(bad);
        if (Test) return Body(new JsonObject { ["ok"] = true, ["dryRun"] = true, ["reason"] = Words.TestRun });
        string? owner = null;
        try { owner = _owner?.Invoke(); } catch (Exception e) { _log($"the Settings window did not say which it is ({e.GetType().Name})"); }
        var r = await Elevation.AskAsync(_platform, action, args, "settings." + section, _clock, _log, owner).ConfigureAwait(true);
        return r.Ok ? Reading.Good(r.Result)
            : r.Kind == "cancelled" ? Body(new JsonObject { ["ok"] = false, ["cancelled"] = true, ["reason"] = r.Reason })
            : Reading.Fail(r.Reason ?? "");
    }

    // ---- the section's own choices: { "sections.<id>": { key: value } }, as Electron writes them ----

    JsonObject Saved(string section)
        => _store.TryGet("sections." + section, out var e) && e.ValueKind == JsonValueKind.Object ? (JsonObject)JsonNode.Parse(e.GetRawText())! : new JsonObject();

    public Reading Prefs(string section)
    {
        try { return Reading.Good(El(Saved(section))); }
        catch (Exception e) { return Broke("the saved choices", e); }
    }

    public async Task<Answer> SetPrefAsync(string section, string key, Val value)
    {
        try
        {
            var all = Saved(section);
            all[key] = value.Node;
            var w = await _store.SetAsync("sections." + section, all).ConfigureAwait(true);
            return w.Ok ? Answer.Done : Answer.No(w.Reason ?? "");
        }
        catch (Exception e) { return Answer.No(Broke("the saved choices", e).Reason!); }
    }

    // ---- pushes ----

    public IDisposable On(string ev, Action<Reading> push)
    {
        bool live = false;   // what the hub repeats for a newcomer is not a push: a page reads when it opens
        void Give(JsonElement body) { if (live) push(Reading.Good(body)); }
        var side = _platform.On(ev, e => Give(e.Body));
        // three of Mantle's events are records of their own; every other one is JSON
        var own = ev switch
        {
            QsService.Event => _events.Subscribe<QsSnapshot>(ev, s => Give(s.Body)),
            "look" or "theme" => _events.Subscribe<object>(ev, _ => Give(default)),
            _ => _events.Subscribe<JsonElement>(ev, Give),
        };
        live = true;
        return new End(() => { live = false; side.Dispose(); own.Dispose(); });
    }

    public IDisposable HoldQs()
    {
        // counted: the next page takes hold before the last one lets go
        if (_qs++ == 0) Lease();
        return new End(() =>
        {
            if (--_qs > 0) return;
            _renew?.Dispose(); _renew = null;
            _ = Watch(false);
        });
    }

    void Lease()
    {
        _ = Watch(true);
        _renew = _clock.Later(TimeSpan.FromMilliseconds(QsRenewMs), () => { if (_qs > 0) Lease(); });
    }

    async Task Watch(bool on)
    {
        var r = await CommandAsync("qs.watch", new JsonObject { ["on"] = on, ["who"] = "settings" }).ConfigureAwait(true);
        if (!r.Ok) _log($"the quick settings watch did not {(on ? "start" : "stop")}: {r.Reason}");
    }

    Reading Broke(string what, Exception e)
    {
        _log($"{what} broke ({e.GetType().Name})");
        return Reading.Fail(PlainWords.Broken);
    }

    static JsonElement El(JsonObject o) { using var d = JsonDocument.Parse(o.ToJsonString()); return d.RootElement.Clone(); }
    static Reading Body(JsonObject o) => Reading.Of(El(o));

    sealed class End(Action a) : IDisposable { Action? _a = a; public void Dispose() { var a = _a; _a = null; a?.Invoke(); } }
}
