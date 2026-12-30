using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.AppPower;

/// <summary>What one app is set to. The defaults mean "Windows decides", so a set equal to them is no rule at all.</summary>
/// <param name="CpuCap">percent of the whole CPU, 1..99; 0 = no limit</param>
/// <param name="MemCap">bytes, 64 MB..64 GB; 0 = no limit</param>
/// <param name="GpuPref">default, saving or performance: a Windows setting per exe, not something a process is given</param>
public sealed record AppPowerSet(bool Eco = false, string? Priority = null, int CpuCap = 0, bool MemLow = false, long MemCap = 0, bool GpuLow = false, string GpuPref = "default")
{
    public static readonly AppPowerSet Default = new();
    public bool IsDefault => this == Default;
    public bool Capped => CpuCap != 0 || MemCap != 0;

    /// The stored shape: the keys and their order are Electron's, so both builds read one file.
    public JsonObject ToJson()
    {
        var o = ToSidecar();
        o["gpuPref"] = GpuPref;
        return o;
    }

    /// The process settings only: the graphics preference is a registry value and never goes with them.
    public JsonObject ToSidecar() => new()
    {
        ["eco"] = Eco, ["priority"] = Priority, ["cpuCap"] = CpuCap, ["memLow"] = MemLow, ["memCap"] = MemCap, ["gpuLow"] = GpuLow,
    };
}

/// <summary>One app's rule, already checked by <see cref="AppPowerRules.Clean"/>.</summary>
/// <param name="Auto">true for a rule Auto made (phase 2), which never replaces the user's own</param>
public sealed record AppPowerRule(string Key, string Exe, string? Path, string Label, AppPowerSet Set, bool Remember, double At, bool Auto = false)
{
    /// What is written to apppower.rules (lib/features/apppower.js persist: these fields, this order).
    public JsonObject ToStored() => new()
    {
        ["key"] = Key, ["exe"] = Exe, ["path"] = Path, ["label"] = Label, ["set"] = Set.ToJson(), ["at"] = At,
    };
}

/// <summary>What this PC can do, as the helper answered apppower.caps. The start value says nothing is known yet.</summary>
public sealed record AppPowerCaps(int? Gpus = null, bool GpuLow = false, string? GpuLowWhy = null, bool GpuPref = false)
{
    public static AppPowerCaps From(JsonObject? o) => new(AppPowerRules.Int(o?["gpus"]) is long g ? (int)g : null,
        AppPowerRules.True(o?["gpuLow"]), AppPowerRules.Text(o?["gpuLowWhy"]), AppPowerRules.True(o?["gpuPref"]));
}

/// <summary>Processes Windows did not let the helper change: how many, and why (admin, protected, system, game, error, gone).</summary>
public readonly record struct AppPowerDenied(string Access, long N);

/// <summary>One change from the panel, checked: the new whole set, or the reason it was refused.</summary>
public readonly record struct AppPowerChange(AppPowerSet? Set, string? Reason)
{
    public bool Ok => Set != null;
}

/// <summary>
/// The pure half of App power (lib/apppower-core.js): which app a row is, its name, what is never offered, the
/// checks on a change and on a stored rule, and every word the user reads. No Windows call, no state.
/// </summary>
public static partial class AppPowerRules
{
    /// Runtimes many apps share: grouped by exe PATH, not name (sidecar/TopbarStats.cs has the same list).
    public static readonly IReadOnlySet<string> Generic = new HashSet<string>(StringComparer.Ordinal)
        { "electron", "node", "python", "pythonw", "py", "java", "javaw", "dotnet" };

    /// Never offered, whatever happens: Windows itself, security, the shell Mantle sits on, and Mantle.
    /// sidecar/AppPower.cs refuses the same names again. Lower case, no ".exe".
    public static readonly IReadOnlySet<string> Protected = new HashSet<string>(StringComparer.Ordinal)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
        "svchost", "dwm", "fontdrvhost", "audiodg", "msmpeng", "nissrv", "mpdefendercoreservice",
        "securityhealthservice", "securityhealthsystray", "sgrmbroker", "memory compression", "memcompression",
        "secure system", "system interrupts", "interrupts", "explorer", "sihost", "ctfmon", "logonui",
        "wudfhost", "dllhost", "taskhostw", "conhost", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "searchhost", "searchindexer", "lockapp", "userinit", "spoolsv", "mantle.sidecar",
    };

    public const string ProtectedWords = "Windows protects this process";
    public const string MantleWords = "This is Mantle";
    public const string GameWords = "Mantle never changes games or anti-cheat";
    public const string UnknownAppWords = "Mantle can’t tell which app this is, so it leaves it alone";
    const string NotUnderstood = "Mantle didn’t understand that change";

    /// The names people know. Anything else shows as Windows names it (the exe without ".exe").
    static readonly Dictionary<string, string> Friendly = new(StringComparer.Ordinal)
    {
        ["svchost"] = "Service Host", ["msmpeng"] = "Microsoft Defender", ["mpdefendercoreservice"] = "Microsoft Defender",
        ["nissrv"] = "Microsoft Defender", ["system"] = "System", ["dwm"] = "Desktop Window Manager", ["explorer"] = "File Explorer",
        ["memory compression"] = "Memory compression", ["memcompression"] = "Memory compression", ["audiodg"] = "Windows audio",
        ["csrss"] = "Windows client runtime", ["lsass"] = "Windows sign-in", ["searchhost"] = "Windows Search", ["searchindexer"] = "Windows Search indexer",
        ["msedge"] = "Microsoft Edge", ["msedgewebview2"] = "Edge WebView", ["chrome"] = "Google Chrome", ["firefox"] = "Firefox", ["opera"] = "Opera",
        ["code"] = "Visual Studio Code", ["windowsterminal"] = "Terminal", ["openconsole"] = "Terminal", ["powershell"] = "PowerShell",
        ["pwsh"] = "PowerShell", ["cmd"] = "Command Prompt", ["node"] = "Node.js", ["python"] = "Python", ["pythonw"] = "Python", ["py"] = "Python",
        ["java"] = "Java", ["javaw"] = "Java", ["dotnet"] = ".NET", ["claude"] = "Claude Code", ["quartz"] = "Quartz", ["helm"] = "Helm",
        ["spotify"] = "Spotify", ["discord"] = "Discord", ["taskmgr"] = "Task Manager", ["runtimebroker"] = "Runtime Broker",
        ["phoneexperiencehost"] = "Phone Link", ["onedrive"] = "OneDrive", ["teams"] = "Microsoft Teams", ["ms-teams"] = "Microsoft Teams",
        ["steam"] = "Steam", ["steamwebhelper"] = "Steam", ["obs64"] = "OBS Studio", ["winword"] = "Word", ["excel"] = "Excel", ["powerpnt"] = "PowerPoint",
        ["outlook"] = "Outlook", ["olk"] = "Outlook", ["notepad"] = "Notepad", ["mspaint"] = "Paint", ["vlc"] = "VLC",
    };

    public static readonly IReadOnlyList<string> Priorities = new[] { "low", "belownormal", "normal", "abovenormal" };
    public static readonly IReadOnlyList<string> GpuPrefs = new[] { "default", "saving", "performance" };
    /// What the panel offers; any whole number 1..99 is accepted.
    public static readonly IReadOnlyList<int> CpuCaps = new[] { 0, 75, 50, 25, 10 };
    public const long MB = 1024 * 1024;
    public const long MemCapMin = 64 * MB, MemCapMax = 64 * 1024 * MB;

    // The old Mantle's own electron (live, a worktree, a test copy): main.js MANTLE_ELECTRON_RE
    [GeneratedRegex(@"[\\/]mantle(?:-[^\\/]*)?[\\/]node_modules[\\/]electron[\\/]dist[\\/]electron\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MantleElectronRe();
    [GeneratedRegex(@"[\\/]mantle-wt[\\/][^\\/]+[\\/]node_modules[\\/]electron[\\/]dist[\\/]electron\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MantleWorktreeRe();
    [GeneratedRegex(@"\s+\(\d+\)\z", RegexOptions.CultureInvariant)] private static partial Regex CountTailRe();
    [GeneratedRegex(@"\((\d{1,9})\)\z", RegexOptions.CultureInvariant)] private static partial Regex CountRe();
    [GeneratedRegex(@"^(?:[a-z]:\\|\\\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex RootedRe();

    // ------------------------------------------------------------------ which app a row is
    /// "electron (13)" -> "electron"; an exe field "Quartz.exe" -> "Quartz".
    public static string ExeOf(string? exe, string? name = null) =>
        NoExe(!string.IsNullOrEmpty(exe) ? exe : CountTailRe().Replace(name ?? "", ""));

    /// How many processes a row stands for: its own count, else the "(13)" in the name, else 1.
    public static long CountOf(long? n, string? name) =>
        n > 0 ? n.Value : CountRe().Match(name ?? "") is { Success: true } m ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 1;

    static string NoExe(string s) => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    static string Low(string? exe) => NoExe(exe ?? "").ToLowerInvariant();
    static string NormPath(string? p) => string.IsNullOrEmpty(p) ? "" : p.Replace('/', '\\').ToLowerInvariant();

    /// <summary>The app a row is: its image name, and for a shared runtime also its exe path. Null when a runtime came
    /// without a path: it could be any app, Mantle included, so it is never offered.</summary>
    public static string? KeyFor(string? exe, string? path)
    {
        var x = Low(exe);
        if (x.Length == 0) return null;
        if (!Generic.Contains(x)) return x;
        var p = NormPath(path);
        return p.Length > 0 ? x + "|" + p : null;
    }

    public static bool IsMantle(string? exe, string? path, string? ownExe)
    {
        if (Low(exe) is "mantle.sidecar" or "mantle" or "mantlenative") return true;   // any copy of it, this one or not
        if (string.IsNullOrEmpty(path)) return false;
        if (MantleElectronRe().IsMatch(path) || MantleWorktreeRe().IsMatch(path)) return true;
        return !string.IsNullOrEmpty(ownExe) && NormPath(path) == NormPath(ownExe);
    }

    /// The folder an Electron app lives in: ...\{app}\node_modules\electron\dist\electron.exe -> {app}.
    static string? AppFolder(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        int nm = Array.FindLastIndex(parts, p => p.Equals("node_modules", StringComparison.OrdinalIgnoreCase));
        return nm > 0 ? parts[nm - 1] : null;
    }

    public static string FriendlyName(string? exe, string? path, string? ownExe = null)
    {
        var x = Low(exe);
        if (IsMantle(x, path, ownExe)) return "Mantle";
        if (x == "electron" && !string.IsNullOrEmpty(path) && AppFolder(path) is { } folder)
        {
            var dir = folder.ToLowerInvariant();
            if (dir == "browser") return "Quartz";
            if (dir == "helm" || dir.StartsWith("helm-", StringComparison.Ordinal)) return "Helm";
            return folder + " (Electron)";
        }
        if (Friendly.TryGetValue(x, out var known)) return known;
        var own = NoExe(exe ?? "");
        return own.Length > 0 ? own : "This app";
    }

    /// <summary>A meter row's name in people's words, "Google Chrome (12)", from the row as the meters send it: the same
    /// words before App power has answered, and while it is off, as after (TOP-103).</summary>
    public static string RowName(string? name, string? exe, string? path, long? n, string? ownExe = null)
    {
        var x = ExeOf(exe, name);
        if (x.Length == 0) return name ?? "";
        long count = CountOf(n, name);
        return FriendlyName(x, path, ownExe) + (count > 1 ? $" ({count.ToString(CultureInfo.InvariantCulture)})" : "");
    }

    /// <summary>Why a row gets no controls, or null when it may be changed.</summary>
    public static string? ProtectedWhy(string? exe, string? path, string? access, string label, string? ownExe)
    {
        var x = Low(exe);
        if (IsMantle(x, path, ownExe)) return MantleWords;
        if (Protected.Contains(x) || access is "protected" or "system") return ProtectedWords;
        if (access == "game") return GameWords;
        if (access == "admin") return $"Windows doesn’t let Mantle change {label}: it runs as administrator";
        return Generic.Contains(x) && string.IsNullOrEmpty(path) ? UnknownAppWords : null;
    }

    // ------------------------------------------------------------------ one app's settings
    /// Junk becomes the default; a "normal" priority is no priority.
    public static AppPowerSet Normalize(JsonNode? n)
    {
        if (n is not JsonObject o) return AppPowerSet.Default;
        var priority = Text(o["priority"]);
        var pref = Text(o["gpuPref"]);
        return new(True(o["eco"]),
            priority != "normal" && priority != null && Priorities.Contains(priority) ? priority : null,
            Int(o["cpuCap"]) is long c and >= 1 and <= 99 ? (int)c : 0,
            True(o["memLow"]),
            Int(o["memCap"]) is long m and >= MemCapMin and <= MemCapMax ? m : 0,
            True(o["gpuLow"]),
            pref != null && GpuPrefs.Contains(pref) ? pref : "default");
    }

    /// <summary>One change from the panel (<c>{ eco: true }</c>), checked against what this PC can do.</summary>
    public static AppPowerChange Apply(AppPowerSet? current, JsonObject? change, AppPowerCaps? caps)
    {
        static AppPowerChange No(string why) => new(null, why);
        if (change is not { Count: 1 }) return No(NotUnderstood);
        var (k, v) = change.First();
        var set = current ?? AppPowerSet.Default;
        switch (k)
        {
            case "eco": case "memLow": case "gpuLow":
                if (Bool(v) is not bool on) return No(NotUnderstood);
                if (k == "eco") return new(set with { Eco = on }, null);
                if (k == "memLow") return new(set with { MemLow = on }, null);
                if (on && caps is { GpuLow: false }) return No(caps.GpuLowWhy is { Length: > 0 } why ? why : "Windows doesn’t let Mantle change graphics priority here");
                return new(set with { GpuLow = on }, null);
            case "priority":
                var p = Text(v);
                if (v != null && (p == null || !Priorities.Contains(p)))
                    return No(p != null && (p.Contains("high", StringComparison.OrdinalIgnoreCase) || p.Contains("realtime", StringComparison.OrdinalIgnoreCase))
                        ? "Mantle never raises an app above “Above normal”: it could freeze the PC" : "Mantle didn’t understand that priority");
                return new(set with { Priority = p == "normal" ? null : p }, null);
            case "cpuCap":
                return Int(v) is long c and >= 0 and <= 99 ? new(set with { CpuCap = (int)c }, null) : No("A CPU limit is between 1% and 99%");
            case "memCap":
                return Int(v) is long m && (m == 0 || m is >= MemCapMin and <= MemCapMax) ? new(set with { MemCap = m }, null) : No("A memory limit is between 64 MB and 64 GB");
            case "gpuPref":
                if (Text(v) is not { } pref || !GpuPrefs.Contains(pref)) return No("Mantle didn’t understand that graphics preference");
                if (pref != "default" && caps is not { GpuPref: true }) return No("This PC has one graphics processor, so there is nothing to choose between");
                return new(set with { GpuPref = pref }, null);
            default: return No(NotUnderstood);
        }
    }

    // ------------------------------------------------------------------ words
    public static string Bytes(double b)
    {
        if (!(b > 0)) return "0 MB";
        if (b < 1024 * MB) return Math.Max(1, Math.Floor(b / MB + 0.5)).ToString("0", CultureInfo.InvariantCulture) + " MB";
        var g = b / (1024 * MB);
        return (g >= 10 || g == Math.Floor(g) ? Math.Floor(g + 0.5).ToString("0", CultureInfo.InvariantCulture) : g.ToString("F1", CultureInfo.InvariantCulture)) + " GB";
    }

    /// "Efficiency mode, CPU limit 25%": the line in Mantle Settings' list.
    public static string Summary(AppPowerSet s)
    {
        var o = new List<string>();
        if (s.Eco) o.Add("Efficiency mode");
        if (s.Priority is { } p) o.Add(p switch { "low" => "Low priority", "belownormal" => "Below normal priority", _ => "Above normal priority" });
        if (s.CpuCap != 0) o.Add($"CPU limit {s.CpuCap}%");
        if (s.MemLow) o.Add("Lower memory priority");
        if (s.MemCap != 0) o.Add($"Memory limit {Bytes(s.MemCap)}");
        if (s.GpuLow) o.Add("Lower graphics priority");
        if (s.GpuPref == "saving") o.Add("Graphics: power saving");
        if (s.GpuPref == "performance") o.Add("Graphics: high performance");
        return o.Count > 0 ? string.Join(", ", o) : "Normal";
    }

    /// <summary>A refusal from Windows in the user's words; null when nothing worth saying was refused.</summary>
    /// <param name="applied">processes that were changed</param>
    public static string? DenyWords(string label, long applied, IEnumerable<AppPowerDenied>? denied)
    {
        long admin = 0, prot = 0, err = 0, game = 0;
        foreach (var d in denied ?? Enumerable.Empty<AppPowerDenied>())
        {
            if (d.N <= 0) continue;
            switch (d.Access) { case "admin": admin += d.N; break; case "system": case "protected": prot += d.N; break; case "error": err += d.N; break; case "game": game += d.N; break; }
        }
        bool some = applied > 0;
        if (game > 0 && !some) return GameWords;
        if (admin > 0)
            return some ? $"Windows didn’t let Mantle change {Some(admin)} of {label}’s processes: {(admin == 1 ? "it runs" : "they run")} as administrator"
                        : $"Windows didn’t let Mantle change {label}: it runs as administrator";
        if (prot > 0)
            return some ? $"Windows protects {Some(prot)} of {label}’s processes, so {(prot == 1 ? "it was" : "they were")} left alone" : ProtectedWords;
        if (err > 0)
            return some ? $"Windows didn’t let Mantle change {Some(err)} of {label}’s processes" : $"Windows didn’t let Mantle change {label}. Try again in a moment";
        return null;
        static string Some(long n) => n == 1 ? "one" : n.ToString(CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ stored rules and the table
    /// <summary>A stored rule, checked: a hand-edited or old settings file never reaches the helper as it is. Null when it is not usable.</summary>
    public static AppPowerRule? Clean(JsonNode? n)
    {
        if (n is not JsonObject r) return null;
        var exe = ExeOf(Loose(r["exe"]));
        var path = Loose(r["path"]) is { Length: > 0 } p ? p : null;
        if (path != null && (path.Length > 1024 || !RootedRe().IsMatch(path.Replace('/', '\\')))) return null;
        var key = KeyFor(exe, path);
        if (key == null || (Loose(r["key"]) is { Length: > 0 } saved && saved != key)) return null;
        if (Protected.Contains(Low(exe)) || IsMantle(exe, path, null)) return null;
        var set = Normalize(r["set"]);
        if (set.IsDefault) return null;
        var label = Text(r["label"])?.Trim();
        label = string.IsNullOrEmpty(label) ? FriendlyName(exe, path) : label.Length > 80 ? label[..80] : label;
        return new(key, exe, path, label, set, Bool(r["remember"]) != false, Num(r["at"]) ?? 0);
    }

    /// <summary>The table the helper enforces: the user's rules, then Auto's for the apps the user has not set (phase 2).</summary>
    public static List<AppPowerRule> Merge(IEnumerable<AppPowerRule> user, IEnumerable<JsonNode?>? auto)
    {
        var table = new List<AppPowerRule>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in user) if (seen.Add(r.Key)) table.Add(r);
        foreach (var n in auto ?? Enumerable.Empty<JsonNode?>())
            if (Clean(n) is { } c && seen.Add(c.Key)) table.Add(c with { Remember = false, Auto = true });
        return table;
    }

    /// What apppower.rules gets.
    public static JsonArray ForSidecar(IEnumerable<AppPowerRule> table) => new(table.Select(r => (JsonNode?)new JsonObject
    {
        ["key"] = r.Key, ["label"] = r.Label, ["match"] = Match(r.Exe, r.Path), ["set"] = r.Set.ToSidecar(),
    }).ToArray());

    public static JsonObject Match(string exe, string? path) => new() { ["exe"] = exe, ["path"] = path };

    // ------------------------------------------------------------------ JSON the way the old build read it
    internal static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    internal static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    internal static bool True(JsonNode? n) => Bool(n) == true;
    internal static double? Num(JsonNode? n) => n is not JsonValue v ? null
        : v.TryGetValue<double>(out var d) ? (double.IsFinite(d) ? d : null) : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : null;
    /// A whole number, written as 25 or 25.0.
    internal static long? Int(JsonNode? n) => Num(n) is double d && d == Math.Floor(d) && Math.Abs(d) < 9e15 ? (long)d : null;
    /// A field that must be text to mean anything: null for a missing one, and a number or an object never makes a name.
    static string? Loose(JsonNode? n) => Text(n);
}
