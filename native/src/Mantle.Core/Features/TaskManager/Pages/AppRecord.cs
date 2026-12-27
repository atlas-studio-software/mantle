using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One app in Mantle's own record.</summary>
public sealed record RecordedApp(string Name, double CpuSec, string? Path);

/// <summary>
/// Mantle's own app history: how much CPU time each app has used since the record began. Windows' own needs an
/// administrator. Port of Electron's lib/features/_taskmgr-history.js.
/// <list type="bullet">
/// <item>A process seen at both samples adds what it used between them; one that started since the last sample adds all of
/// its time; one that was already running at the very first sample adds only what it uses from then on.</item>
/// <item>Nothing here is kept between two samples: it is read, added to and saved each time. So the page and the feature's
/// own timer (<see cref="TaskMgrFeature"/>) can both write it, and neither counts a second twice.</item>
/// </list>
/// </summary>
public sealed partial class AppRecord
{
    public const string SaveKey = "appHistory";
    public const int MaxApps = 2000;
    /// Samples come no closer together than this.
    public const double EveryMs = 60_000;
    public const string Damaged = "the saved app history was damaged, so it starts again from now";

    private const int Version = 1;
    private readonly Dictionary<string, RecordedApp> _apps = new(StringComparer.Ordinal);
    private Dictionary<string, long> _seen = new(StringComparer.Ordinal);

    /// Unix time in milliseconds.
    public double Since { get; private set; }
    public double? LastAt { get; private set; }
    /// Why the record had to start again, for a day after it did.
    public string? Trouble { get; private set; }
    public IReadOnlyDictionary<string, RecordedApp> Apps => _apps;

    private AppRecord(double now) { Since = now; }

    [GeneratedRegex(@"^\d+\|\d*$", RegexOptions.CultureInvariant)] private static partial Regex SeenKey();
    [GeneratedRegex(@"\\(windowsapps|systemapps)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Packaged();

    /// The app came as a package (the Store, or Windows' own): where its file is says so.
    public static bool IsPackaged(string? path) => path is not null && Packaged().IsMatch(path);
    public static bool IsPath(string? s) => s is { Length: > 2 } && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] == '\\';

    /// A process's birth (Windows' own clock, in 100 ns) as Unix time in milliseconds.
    public static double? BornAt(string? created) =>
        double.TryParse(created, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n / 10000 - 11644473600000 : null;

    // ------------------------------------------------------------------ saved and read again

    /// <param name="saved">What was saved, or null when nothing was yet.</param>
    public static AppRecord Read(JsonNode? saved, double now)
    {
        if (saved is null) return new AppRecord(now);
        if (saved is not JsonObject o || Num(o["v"]) != Version || Num(o["since"]) is not { } since || since > now + 60_000)
            return new AppRecord(now) { Trouble = Damaged };
        var r = new AppRecord(since) { LastAt = Num(o["lastAt"]) };
        if (now - since < 86_400_000 && Text(o["trouble"]) is { Length: > 0 and < 300 } trouble) r.Trouble = trouble;
        // only what this class writes, in the shape it writes it: the file can be edited by hand
        if (o["apps"] is JsonObject apps)
            foreach (var (id, v) in apps)
            {
                if (id.Length is 0 or > 1024 || v is not JsonObject a || Num(a["cpuSec"]) is not ({ } cpu and >= 0)) continue;
                var name = Text(a["name"]) is { Length: > 0 } n ? n : id;
                r._apps[id] = new RecordedApp(name.Length > 260 ? name[..260] : name, cpu, Text(a["path"]) is { Length: <= 1024 } p && IsPath(p) ? p : null);
            }
        if (o["seen"] is JsonObject seen)
            foreach (var (k, v) in seen)
                if (SeenKey().IsMatch(k) && Num(v) is { } cpu and >= 0 and < 9e18) r._seen[k] = (long)cpu;
        return r;
    }

    public JsonObject Write()
    {
        var apps = new JsonObject();
        foreach (var (id, a) in _apps) apps[id] = new JsonObject { ["name"] = a.Name, ["cpuSec"] = a.CpuSec, ["path"] = a.Path };
        var seen = new JsonObject();
        foreach (var (k, cpu) in _seen) seen[k] = cpu;
        return new JsonObject { ["v"] = Version, ["since"] = Since, ["lastAt"] = LastAt, ["trouble"] = Trouble, ["apps"] = apps, ["seen"] = seen };
    }

    private static double? Num(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d
        : n is JsonValue w && w.TryGetValue<long>(out var l) ? l : n is JsonValue x && x.TryGetValue<int>(out var i) ? i : null;
    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // ------------------------------------------------------------------ one sample

    /// A clock set back must not stop the record, so a last sample in the future counts as due.
    public bool Due(double now) => LastAt is not { } last || now - last >= EveryMs || last > now + EveryMs;

    /// The CPU time each program used since the last sample. Windows' own session (0) is never counted.
    public void Add(IEnumerable<TaskProc> procs, double now)
    {
        var seen = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var p in procs)
        {
            if (p.Pid <= 0 || p.Session == 0 || p.Cpu < 0) continue;
            seen[p.Key] = p.Cpu;
            var used = _seen.TryGetValue(p.Key, out var before) ? p.Cpu - before : LastAt is { } last && BornAt(p.Created) >= last ? p.Cpu : 0;
            if (used <= 0) continue;
            var id = TaskMgrCore.IdentityOf(p);
            var had = _apps.GetValueOrDefault(id);
            _apps[id] = new RecordedApp(TaskMgrCore.NameOf(p), (had?.CpuSec ?? 0) + used / 1e7, p.Path is { Length: > 0 } path ? path : had?.Path);
        }
        _seen = seen;
        LastAt = now;
        if (_apps.Count > MaxApps)
            foreach (var id in _apps.OrderBy(a => a.Value.CpuSec).Take(_apps.Count - MaxApps).Select(a => a.Key).ToArray()) _apps.Remove(id);
    }

    /// Delete usage history: it starts again now, and what runs now counts only from here.
    public void Clear(double now) { _apps.Clear(); Since = now; LastAt = now; Trouble = null; }
}
