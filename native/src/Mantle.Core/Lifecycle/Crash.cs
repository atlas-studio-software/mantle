using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mantle.Core.Platform;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// main.js's crash road (SAFE-018, SAFE-019, CORE-038): crashPlan (3 restarts in 10 minutes, the 4th
/// stays down), crashWhat (the first line, at most 160 chars, no stack), recoveryLine (the tray line for
/// an hour), the crash.json record, and the once-per-message unhandled-rejection log.
/// </summary>
public static class Crash
{
    public const string FileName = "crash.json";
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    public const int MaxRestarts = 3;

    public sealed record Plan(bool Restart, IReadOnlyList<long> History, int Recent, string Why);

    /// crashPlan(history, now): times are Unix milliseconds.
    public static Plan Decide(IEnumerable<long>? history, long now)
    {
        var recent = (history ?? Array.Empty<long>()).Where(t => t <= now && now - t < Window.TotalMilliseconds).ToList();
        recent.Add(now);
        var keep = recent.Skip(Math.Max(0, recent.Count - 10)).ToList();
        if (recent.Count > MaxRestarts)
            return new Plan(false, keep, recent.Count, $"stopped with an error {recent.Count} times in 10 minutes, so it was not started again");
        return new Plan(true, keep, recent.Count, recent.Count == 1 ? "stopped with an error, so it is starting again" : $"stopped with an error ({recent.Count} times in 10 minutes), so it is starting again");
    }

    /// crashWhat(err): the message's first line, whitespace folded, at most 160 chars.
    public static string What(string? message)
    {
        string line = Regex.Replace((message ?? "").Split('\n')[0], @"\s+", " ").Trim();
        return line.Length > 160 ? line[..159] + "…" : (line.Length > 0 ? line : "no message");
    }

    /// How long the tray and the report carry the line.
    public const int LineMs = 60 * 60 * 1000;

    /// recoveryLine(rec, now): null unless the last crash is under an hour old. <paramref name="told"/>: this start also said it in the
    /// pop-up, and the line then uses that one's word (supervisor.js noticeFor's tray text).
    public static string? RecoveryLine(long? at, bool restarted, long now, Func<long, string> fmtTime, bool told = false)
    {
        if (at is not { } t || t > now || now - t > LineMs) return null;
        return restarted ? $"Restarted by itself after {(told ? "a crash" : "an error")} at {fmtTime(t)}" : $"Stopped after repeated {(told ? "crashes" : "errors")} at {fmtTime(t)}";
    }

    /// The pop-up on the next start (supervisor.js noticeFor): a crash from the last 10 minutes that nobody has been told
    /// about. null = nothing to say. <paramref name="words"/> = why it stopped, as crash.json has it (SC-110). No code and
    /// nothing from the error itself (that is in the log).
    public static (string Title, string Words)? Notice(long? at, bool restarted, long told, long now, Func<long, string> fmtTime, string? words = null)
    {
        string why = string.IsNullOrWhiteSpace(words) ? Unexpected : words.Trim();
        if (at is not { } t || t <= told || t > now + 5000 || now - t >= Window.TotalMilliseconds) return null;
        return restarted
            ? ("Mantle restarted after a crash", $"{char.ToUpperInvariant(why[0])}{why[1..]} at {fmtTime(t)}. It was started again. Nothing you need to do.")
            : ("Mantle had stopped after repeated crashes", $"It stopped several times, the last time at {fmtTime(t)}, so it was not started again until now. The last time: {why}.");
    }

    /// supervisor.js exitWords and Supervisor.cs ExitWords, for a record without words: an exit nobody knows, and an error Mantle caught itself.
    public const string Unexpected = "it stopped unexpectedly", OwnCode = "an error in Mantle's own code";

    /// The record as main.js writes it: {history:[...], last:{at, what, restarted}}.
    public static string Json(Plan plan, long now, string what)
    {
        var buf = new MemoryStream();
        using (var w = new Utf8JsonWriter(buf)) {
            w.WriteStartObject();
            w.WriteStartArray("history");
            foreach (var t in plan.History) w.WriteNumberValue(t);
            w.WriteEndArray();
            w.WriteStartObject("last");
            w.WriteNumber("at", now);
            w.WriteString("what", what);
            w.WriteBoolean("restarted", plan.Restart);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buf.ToArray());
    }

    /// Read crash.json: (history, last at, last restarted, why in plain words); anything unreadable is an empty history. The crash
    /// watcher writes the words; a record without them is <see cref="Record"/>'s, which only an error in Mantle's own code makes.
    public static (List<long> History, long? At, bool Restarted, string? Words) Read(string file)
    {
        try {
            using var d = JsonDocument.Parse(File.ReadAllText(file));
            var h = new List<long>();
            if (d.RootElement.TryGetProperty("history", out var ha) && ha.ValueKind == JsonValueKind.Array)
                foreach (var x in ha.EnumerateArray()) if (x.TryGetInt64(out long v)) h.Add(v);
            long? at = null; bool restarted = false; string? words = null;
            if (d.RootElement.TryGetProperty("last", out var l) && l.ValueKind == JsonValueKind.Object) {
                if (l.TryGetProperty("at", out var a) && a.TryGetInt64(out long av)) at = av;
                restarted = l.TryGetProperty("restarted", out var r) && r.ValueKind == JsonValueKind.True;
                words = Text(l, "words") ?? (Text(l, "what") != null ? OwnCode : null);
            }
            return (h, at, restarted, words);
        } catch (Exception) { return (new List<long>(), null, false, null); }

        static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    }

    /// <summary>The whole uncaught-exception step: read, plan, write through the ONE write gate (SafeFile).</summary>
    /// <returns>The plan; a failed write (or a refused one) never restarts, as in main.js.</returns>
    public static Plan Record(string dataRoot, Mantle.Core.Data.SafeFile files, string? message, long now)
    {
        string file = Path.Combine(dataRoot, FileName);
        try {
            var prev = Read(file);
            var plan = Decide(prev.History, now);
            string? refused = files.Gate.Refusal(file);
            if (refused != null) return plan with { Restart = false, Why = $"stopped with an error, and the crash could not be written down ({refused}), so it was not started again" };
            string? failed = files.WriteAtomic(file, System.Text.Encoding.UTF8.GetBytes(Json(plan, now, What(message))), file + ".tmp");
            if (failed != null) return plan with { Restart = false, Why = $"stopped with an error, and the crash could not be written down ({failed}), so it was not started again" };
            return plan;
        } catch (Exception e) {
            return new Plan(false, Array.Empty<long>(), 0, $"stopped with an error, and the crash could not be written down ({PlatformWords.Why(e)}), so it was not started again");
        }
    }
}

/// <summary>main.js makeRejectionLog: once per distinct error (its kind and place), then at the 10th, 100th, 1000th repeat; never fatal.</summary>
public sealed class RejectionLog
{
    readonly Action<string> _write;
    readonly int _maxKeys;
    readonly LinkedList<string> _order = new();
    readonly Dictionary<string, (int N, LinkedListNode<string> Node)> _seen = new(StringComparer.Ordinal);

    public RejectionLog(Action<string> write, int maxKeys = 100) { _write = write; _maxKeys = maxKeys; }

    public int Note(Exception e) => Note(PlatformWords.Trace(e, 2), PlatformWords.Trace(e, 14));

    public int Note(string message, string full)
    {
        string key = Crash.What(message);
        int n = 1;
        if (_seen.Remove(key, out var prev)) { n = prev.N + 1; _order.Remove(prev.Node); }
        _seen[key] = (n, _order.AddLast(key));
        while (_seen.Count > _maxKeys) { var f = _order.First!; _order.RemoveFirst(); _seen.Remove(f.Value); }
        if (n == 1) _write("mantle: unhandled promise rejection: " + full);
        else if (Regex.IsMatch(n.ToString(System.Globalization.CultureInfo.InvariantCulture), "^10+$")) _write($"mantle: the same unhandled promise rejection has now happened {n} times: {key}");
        return n;
    }
}
