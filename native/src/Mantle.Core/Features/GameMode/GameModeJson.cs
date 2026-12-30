using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.GameMode;

/// <summary>The helper's gamemode.scan reply read into <see cref="GameFg"/> and <see cref="GameProc"/>, and small JSON
/// helpers. Pure: the tests drive it with made-up replies.</summary>
public static class GameModeJson
{
    public static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static bool True(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static bool False(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && !b;
    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        return null;
    }
    public static int Int(JsonNode? n) => Num(n) is double d ? (int)d : 0;
    public static long Long(JsonNode? n) => Num(n) is double d ? (long)d : 0;

    /// fg + its verdict (sidecar GameMode.cs Scan: fg.verdict = {gameStore, quns, ...}).
    public static GameFg? Fg(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        var v = o["verdict"] as JsonObject;
        int? quns = Num(v?["quns"]) is double q ? (int)q : null;
        return new GameFg(Int(o["pid"]), Str(o["exe"]), Str(o["title"]), True(o["self"]), True(o["fullscreen"]), True(v?["gameStore"]), quns);
    }

    public static GameProc Proc(JsonObject o) => new(
        Int(o["pid"]), Str(o["file"]), Int(o["ppid"]), Num(o["session"]) is double s ? (int)s : null, Str(o["path"]),
        o["created"] is JsonValue c ? (c.TryGetValue<string>(out var cs) ? cs : Num(c)?.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
        Str(o["prio"]), True(o["pending"]), True(o["elevated"]), Str(o["why"]), Num(o["cpuMs"]), Long(o["ws"]));

    public static List<GameProc> Procs(JsonNode? n) => n is JsonArray a ? a.OfType<JsonObject>().Select(Proc).ToList() : new List<GameProc>();

    /// One action row of the tile's Details.
    public static JsonObject Act(string key, string label, string status, string text) => new() { ["key"] = key, ["label"] = label, ["status"] = status, ["text"] = text };

    public static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
    public static JsonNode? Node(JsonElement e) => e.ValueKind is JsonValueKind.Undefined ? null : JsonNode.Parse(e.GetRawText());

    /// The sidecar's error text in words for the tile: the exception type names and hex codes are cut, the sentence kept.
    public static string Plain(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return "no reason was given";
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\b[A-Z][A-Za-z0-9]+Exception:?\s*", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*\(0x[0-9A-Fa-f]{8}\)", "");
        s = s.Trim();
        return s.Length == 0 ? "Windows refused without a reason" : s;
    }

    /// gamemode.js plainError: a failed helper call in words (BAR-817). A helper that is down, restarting or silent is
    /// one plain sentence; any other error keeps its words, with "sidecar" said as "background helper".
    public static string PlainHelper(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || System.Text.RegularExpressions.Regex.IsMatch(raw,
            @"not running|not ready|stopped|exited|restart|timed? ?out|timeout|closed|EPIPE|ECONN|^cannot run """, System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "Mantle's background helper did not answer (it restarts by itself)";
        return Plain(System.Text.RegularExpressions.Regex.Replace(raw, @"\bsidecar\b", "background helper", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }
}
