using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>The world as a settings page sees it, made of answers a test wrote. Everything asked is in <see cref="Calls"/>
/// as <c>name {args}</c>; a thing nobody wrote an answer for fails with that as its reason.</summary>
public sealed class FakeRoad : ISettingsRoad
{
    readonly Dictionary<string, Func<JsonObject?, Task<Reading>>> _answers = new();
    readonly Dictionary<string, List<Action<Reading>>> _subs = new();
    readonly Dictionary<string, JsonObject> _prefs = new();
    public List<string> Calls { get; } = new();
    public bool Test { get; set; }
    public int QsHeld { get; private set; }
    public int Subscriptions => _subs.Values.Sum(l => l.Count);

    /// What a verb, command or administrator action answers from now on.
    public FakeRoad Answer(string name, string json) => Answer(name, _ => json);
    public FakeRoad Answer(string name, Func<JsonObject?, string> json) { _answers[name] = a => Task.FromResult(Read(json(a))); return this; }
    /// It does not answer until the test says so.
    public Late Hold(string name)
    {
        var late = new Late();
        _answers[name] = _ => { var t = new TaskCompletionSource<Reading>(); late.Waiting.Enqueue(t); return t.Task; };
        return late;
    }
    public sealed class Late
    {
        internal readonly Queue<TaskCompletionSource<Reading>> Waiting = new();
        public int Count => Waiting.Count;
        public void Reply(string json) => Waiting.Dequeue().SetResult(Read(json));
    }
    public static Reading Read(string json) { using var d = JsonDocument.Parse(json); return Reading.Of(d.RootElement); }

    /// A sidecar event or a Mantle push.
    public void Push(string ev, string json = "{}") { foreach (var f in _subs.GetValueOrDefault(ev)?.ToArray() ?? Array.Empty<Action<Reading>>()) f(Read(json)); }
    public int Count(string name) => Calls.Count(c => c.Split(' ')[0] == name);
    /// The last call of a name, with its arguments.
    public string? Last(string name) => Calls.LastOrDefault(c => c.Split(' ')[0] == name);

    Task<Reading> Ask(string name, JsonObject? args)
    {
        Calls.Add(name + " " + (args?.ToJsonString() ?? "{}"));
        return _answers.TryGetValue(name, out var f) ? f(args) : Task.FromResult(Reading.Fail("the test wrote no answer for " + name));
    }
    /// How long the page gave each verb, in milliseconds.
    public Dictionary<string, int> Waits { get; } = new();
    public Task<Reading> VerbAsync(string verb, JsonObject? args, int timeoutMs) { Waits[verb] = timeoutMs; return Ask(verb, args); }
    public Task<Reading> ChangeAsync(string verb, JsonObject args, int timeoutMs) { Waits[verb] = timeoutMs; return Ask(verb, args); }
    public Task<Reading> CommandAsync(string command, JsonObject? args) => Ask(command, args);
    public Task<Reading> ElevateAsync(string action, JsonObject args, string section) => Ask(action, args);
    public Reading Prefs(string section) => Read((_prefs.GetValueOrDefault(section) ?? new JsonObject()).ToJsonString());
    public Task<Answer> SetPrefAsync(string section, string key, Val value)
    {
        if (!_prefs.TryGetValue(section, out var o)) _prefs[section] = o = new JsonObject();
        o[key] = value.Node;
        return Task.FromResult(Mantle.Core.Features.Settings.Kit.Answer.Done);
    }
    public IDisposable On(string ev, Action<Reading> push)
    {
        if (!_subs.TryGetValue(ev, out var l)) _subs[ev] = l = new();
        l.Add(push);
        return new End(() => l.Remove(push));
    }
    public IDisposable HoldQs() { QsHeld++; return new End(() => QsHeld--); }
    sealed class End(Action a) : IDisposable { Action? _a = a; public void Dispose() { _a?.Invoke(); _a = null; } }
}

/// <summary>A page, open, with a hand-moved clock: <c>using var t = PageTest.Open("system", PowerPage.Page, road);</c>
/// then <c>t["system.power.sleep"].Value</c>, <c>t.Page.Change(...)</c>, <c>t.AdvanceMs(10_000)</c>.</summary>
public sealed class PageTest : IDisposable
{
    public required PageSession Page { get; init; }
    public required FakeRoad Road { get; init; }
    public ManualTime Time { get; private init; } = null!;
    public required List<Place> Went { get; init; }
    public required List<string> Logged { get; init; }
    public int Drawn { get; private set; }

    public static PageTest Open(string section, PageDef page, FakeRoad road, bool show = true, ISettingsRoad? through = null)
    {
        SynchronizationContext.SetSynchronizationContext(null);   // xunit's own would put a late answer off to another thread
        var time = new ManualTime();
        var went = new List<Place>(); var logged = new List<string>();
        var t = new PageTest { Road = road, Time = time, Went = went, Logged = logged, Page = new PageSession(page, section, through ?? road, HostClock.Inline(time), went.Add, logged.Add) };
        t.Page.Changed += () => t.Drawn++;
        if (show) t.Page.Show();
        return t;
    }

    /// The row as it is drawn. A row that is not drawn throws; ask <see cref="Has"/>.
    public RowView this[string id] => Page.View.Row(id) ?? throw new KeyNotFoundException($"no row {id} is drawn; there are: {string.Join(", ", Page.View.Rows.Select(r => r.Id))}");
    public bool Has(string id) => Page.View.Row(id) != null;
    public ItemView ItemOf(string row, string key) => this[row].Items.First(i => i.Item.Key == key);
    public void AdvanceMs(double ms) => Time.AdvanceMs(ms);
    public void Dispose() => Page.Dispose();
}
