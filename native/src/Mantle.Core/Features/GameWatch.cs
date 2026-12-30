using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features;

/// <summary>What game mode knows about games now. Unchangeable, so any thread may read it.</summary>
/// <param name="Known">Game mode looks for games; false while it is off or its helper is down.</param>
/// <param name="Open">The names of the listed games that are open.</param>
/// <param name="Front">The one in front, by name, or null.</param>
/// <param name="HoldPopups">Mantle's own pop-ups wait while it is in front (the user asked for it).</param>
/// <param name="List">The games that count.</param>
public sealed record GameNow(bool Known, IReadOnlyList<string> Open, string? Front, bool HoldPopups, IReadOnlyList<GameEntry> List)
{
    public static readonly GameNow None = new(false, Array.Empty<string>(), null, false, GameList.Builtin);

    /// "Rocket League runs" while it is in front, else null.
    public string? PlayingWhy => Front is null ? null : Front + " runs";

    /// Is this program a listed game?
    public bool IsGame(string? exe, string? title) => GameList.Match(List, GameModePlan.BaseName(exe), title) is not null;

    public bool Same(GameNow o) => Known == o.Known && Front == o.Front && HoldPopups == o.HoldPopups && Open.SequenceEqual(o.Open) && List.SequenceEqual(o.List);
}

/// <summary>What <see cref="GameWatch.Whole"/> keeps between replies: the list as of generation <see cref="Gen"/>.</summary>
public sealed class GameWatchMemory
{
    public long? Gen { get; internal set; }
    internal OrderedDictionary<long, JsonObject>? Rows;
    public int? Count => Rows?.Count;
}

/// <summary>Where game mode says which game is open and in front, for the bar, the timer, Mantle's pop-ups and Task manager. One
/// per host (FeatureHost.GameWatch); a feature reaches it through IFeatureHostServices. It only tells: nobody is stopped,
/// hidden or slowed by it.</summary>
public sealed class GameWatch
{
    static readonly string[] Slim = { "pid", "ppid", "file", "session" };
    readonly List<Action<GameNow>> _heard = new();
    volatile GameNow _now = GameNow.None;

    /// Any thread.
    public GameNow Now => _now;

    /// <summary>Host thread. A listener that throws never stops the rest.</summary>
    public void Say(GameNow now)
    {
        if (now.Same(_now)) return;
        _now = now;
        foreach (var h in _heard.ToArray()) { try { h(now); } catch (Exception) { /* its own feature says what went wrong */ } }
    }

    /// <summary>After each change; host thread.</summary>
    public IDisposable OnChange(Action<GameNow> handler)
    {
        _heard.Add(handler);
        return new Off(() => _heard.Remove(handler));
    }

    /// <summary>
    /// Turn a diff-only scan reply ({came, gone, procsSince, procsGen}) into a whole one ({procs}) against the
    /// list <paramref name="mem"/> holds. Null means "ask again for the whole list" (changes against a list
    /// Mantle does not hold are never applied). A whole reply is passed through and kept; an old sidecar's
    /// reply (no procsGen) is passed through and nothing is kept. Only pid, ppid, file and session are kept.
    /// </summary>
    public static JsonObject? Whole(GameWatchMemory mem, JsonObject? r)
    {
        if (r == null) return null;
        if (r["procs"] is JsonArray procs)
        {
            if (Number(r["procsGen"]) is { } gen && !Truthy(r["procsReason"]))
            {
                mem.Gen = gen;
                mem.Rows = new OrderedDictionary<long, JsonObject>();
                foreach (var p in procs.OfType<JsonObject>()) if (Number(p["pid"]) is { } pid) { mem.Rows.Remove(pid); mem.Rows.Add(pid, SlimOf(p)); }
            }
            else { mem.Gen = null; mem.Rows = null; }
            return r;
        }
        if (r["came"] is JsonArray came && r["gone"] is JsonArray gone)
        {
            var g = Number(r["procsGen"]);
            if (mem.Rows == null || Number(r["procsSince"]) != mem.Gen || g == null) { mem.Gen = null; mem.Rows = null; return null; }
            foreach (var x in gone) if (Number(x) is { } pid) mem.Rows.Remove(pid);
            foreach (var p in came.OfType<JsonObject>())
                if (Number(p["pid"]) is { } pid) { mem.Rows.Remove(pid); mem.Rows.Add(pid, SlimOf(p)); }   // a reused pid moves to the end, as a new process does
            mem.Gen = g;
            var out_ = new JsonObject();
            foreach (var kv in r)
                if (kv.Key is not ("came" or "gone" or "procsSince")) out_[kv.Key] = kv.Value?.DeepClone();
            out_["procs"] = new JsonArray(mem.Rows.Values.Select(v => (JsonNode)v.DeepClone()).ToArray());
            return out_;
        }
        return r;
    }

    static JsonObject SlimOf(JsonObject p)
    {
        var o = new JsonObject();
        foreach (var k in Slim) if (p.TryGetPropertyValue(k, out var v)) o[k] = v?.DeepClone();
        return o;
    }

    static long? Number(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d) && Math.Abs(d % 1) < double.Epsilon) return (long)d;
        return null;
    }

    static bool Truthy(JsonNode? n)
    {
        if (n == null) return false;
        if (n is not JsonValue v) return true;
        if (v.TryGetValue<bool>(out var b)) return b;
        if (v.TryGetValue<string>(out var s)) return s.Length > 0;
        if (v.TryGetValue<double>(out var d)) return d != 0 && !double.IsNaN(d);
        return true;
    }

    sealed class Off(Action a) : IDisposable
    {
        Action? _a = a;
        public void Dispose() { var x = _a; _a = null; x?.Invoke(); }
    }
}
