using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.UiTests.Settings;

/// <summary>One press of a machine file's "presses". <paramref name="Do"/>: turn (a switch), choose, slide, type (a line of
/// text, then Save), more (the + of a number), press (a button), act (a list item's button: <paramref name="Value"/> is the
/// action, <paramref name="Item"/> which item, from 0). <paramref name="Asked"/>: the line the machine must have been asked,
/// word for word. <paramref name="Says"/>: words the row (or the item) must say after it. <paramref name="Shows"/>: what the
/// row's value is after it; without it, the value that was pressed when nothing refused it.</summary>
public sealed record MadeUpPress(string Page, string Row, string Do, JsonNode? Value, int Item, string Asked, string? Says, string? Shows)
{
    public Val To => Value is JsonValue v ? Val.Of(JsonSerializer.SerializeToElement(v)) : default;
    public override string ToString() => $"{Page}/{Row} {Do} {Value?.ToJsonString()}";
}

/// <summary>A section's REAL pages as plain words, over the made-up PC of Settings/Machines/&lt;section&gt;.json, with nothing
/// drawn. Compiled into two test projects: the Core tests hold the pages themselves with it, and the UI tests
/// (<see cref="PageWalk"/>) compare the window with it. Time stands still but for <see cref="Wait"/>.</summary>
public sealed class MadeUpPc
{
    public string Section { get; }
    public string Json { get; }
    public IReadOnlyList<MadeUpPress> Presses { get; }
    /// Every change that was asked for, "name {args}".
    public List<string> Asked { get; } = new();
    /// Every question to the helper with the time it was given, "verb ms".
    public HashSet<string> Waits { get; } = new();
    public MapSection Def { get; }
    readonly HandTime _time = new();
    readonly SettingsTestMachine _road;
    readonly HostClock _clock;

    public MadeUpPc(string section)
    {
        Section = section;
        Json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Settings", "Machines", section + ".json"));
        using var d = JsonDocument.Parse(Json);
        string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.GetString() : null;
        Presses = d.RootElement.GetProperty("presses").EnumerateArray().Select(e => new MadeUpPress(S(e, "page")!, S(e, "row")!, S(e, "do")!,
            e.TryGetProperty("value", out var v) ? JsonNode.Parse(v.GetRawText()) : null, e.TryGetProperty("item", out var i) ? i.GetInt32() : 0, S(e, "asked") ?? "", S(e, "says"), S(e, "shows"))).ToList();
        Def = new SettingsMap(SettingsMap.Real).Section(section) ?? throw new ArgumentException("no section " + section);
        _road = new SettingsTestMachine(Json, null, Asked.Add, (verb, ms) => Waits.Add($"{verb} {ms}"));
        _clock = HostClock.Inline(_time);
    }

    public IEnumerable<string> Pages => Def.Pages.Select(p => p.Def.Id);

    public PageSession Open(string page)
    {
        var s = new PageSession(Def.Pages.Single(p => p.Def.Id == page).Def, Section, _road, _clock);
        s.Show();
        return s;
    }

    /// What a person does, to a page that is open here.
    public void Do(PageSession s, MadeUpPress p)
    {
        switch (p.Do)
        {
            case "press": s.Press(p.Row); break;
            case "act": s.Press(p.Row, p.To.Text, s.View.Row(p.Row)!.Items[p.Item].Item.Key); break;
            case "turn" or "choose" or "slide" or "type" or "more": s.Change(p.Row, p.To); break;
            default: throw new ArgumentException("no such press: " + p.Do);
        }
        Wait(1500);
    }

    public void Wait(int ms) => _time.Move(ms);

    sealed class HandTime : TimeProvider
    {
        readonly DateTimeOffset _from = DateTimeOffset.UtcNow;
        readonly List<Due> _due = new();
        long _ms;
        public override DateTimeOffset GetUtcNow() => _from.AddMilliseconds(_ms);
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => 100_000 + _ms;
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period) { var t = new Due(this, cb, state); t.Change(due, period); return t; }
        public void Move(int ms)
        {
            long end = _ms + ms;
            while (_due.Where(d => d.At <= end).MinBy(d => d.At) is { } t) { _ms = Math.Max(_ms, t.At); _due.Remove(t); t.Fire(); }
            _ms = end;
        }
        sealed class Due(HandTime time, TimerCallback cb, object? state) : ITimer
        {
            public long At;
            public void Fire() => cb(state);
            public bool Change(TimeSpan due, TimeSpan period)
            {
                time._due.Remove(this);
                if (due >= TimeSpan.Zero) { At = time._ms + (long)due.TotalMilliseconds; time._due.Add(this); }
                return true;
            }
            public void Dispose() => time._due.Remove(this);
            public System.Threading.Tasks.ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }
}
