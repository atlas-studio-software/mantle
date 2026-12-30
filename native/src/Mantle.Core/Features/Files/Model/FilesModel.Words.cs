using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Files.Model;

public sealed record FileColumn(string Id, string Label, string Sort, double Width, double Min, bool Right = false);
public readonly record struct FileCol(string Id, double Width);
public readonly record struct OpResult(string? Src, string? Dst, bool Ok, string? Why = null, int Hr = 0);

public static partial class FilesModel
{
    /* ---- numbers and dates ---- */
    static double Round(double v) => Math.Floor(v + 0.5);
    public static string FmtCount(double n) => Round(n).ToString("#,##0", CultureInfo.InvariantCulture);
    public static string FmtBytes(double b) => FmtCount(b) + " bytes";
    static readonly string[] Units = { "KB", "MB", "GB", "TB", "PB" };
    public static string FmtSize(double? bytes)
    {
        if (bytes is not { } b || !double.IsFinite(b)) return "";
        if (b < 1024) return b == 1 ? "1 byte" : FmtBytes(b);
        double v = b / 1024;
        int i = 0;
        while (v >= 1000 && i < Units.Length - 1) { v /= 1024; i++; }
        string s = v < 100 ? (Round(v * 10) / 10).ToString("F1", CultureInfo.InvariantCulture) : Round(v).ToString("F0", CultureInfo.InvariantCulture);
        return (s.EndsWith(".0", StringComparison.Ordinal) ? s[..^2] : s) + " " + Units[i];
    }
    public static string FmtDate(long ms) => ms <= 0 ? "" : Local(ms).ToString("M/d/yyyy h:mm tt", CultureInfo.InvariantCulture);
    public static string Plural(double n, string one, string? many = null) => FmtCount(n) + " " + (n == 1 ? one : many ?? one + "s");

    /// <summary>What emptying the Recycle Bin takes. A number only when the whole list is in: a list still being read, or
    /// one that broke off, would promise fewer items than go.</summary>
    public static string EmptyWords(int n, double? bytes, bool whole) =>
        (n == 0 || !whole ? "Everything in it" : $"All {Plural(n, "item")}" + (bytes > 0 ? $" ({FmtSize(bytes)})" : ""))
        + " will be deleted for good, from every drive. This cannot be undone.";

    /* ---- columns ---- */
    public static readonly IReadOnlyDictionary<string, FileColumn> Cols = new[]
    {
        new FileColumn("name", "Name", "name", 300, 120), new FileColumn("date", "Date modified", "date", 160, 70), new FileColumn("type", "Type", "type", 150, 60),
        new FileColumn("size", "Size", "size", 96, 50, true), new FileColumn("created", "Date created", "created", 160, 70),
        new FileColumn("location", "Location", "location", 280, 80), new FileColumn("deleted", "Date deleted", "deleted", 160, 70),
        new FileColumn("status", "Status", "status", 150, 60), new FileColumn("match", "Match", "match", 340, 90),
    }.ToDictionary(c => c.Id);
    /// <summary>Which columns each kind of place offers, and its defaults.</summary>
    public static (string[] All, string[] Def) ColSet(string kind) => kind switch
    {
        "cloud" => (new[] { "name", "status", "date", "type", "size", "created" }, new[] { "name", "status", "date", "type", "size" }),
        "search" => (new[] { "name", "location", "date", "type", "size", "created" }, new[] { "name", "location", "date", "size" }),
        "searchc" => (new[] { "name", "match", "location", "date", "type", "size" }, new[] { "name", "match", "location", "date" }),
        "recycle" => (new[] { "name", "location", "deleted", "size", "type", "date" }, new[] { "name", "location", "deleted", "size", "type" }),
        "home" => (new[] { "name", "location", "date" }, new[] { "name", "location", "date" }),
        _ => (new[] { "name", "date", "type", "size", "created", "status" }, new[] { "name", "date", "type", "size" }),
    };
    /// <summary>Where a search result is, told from the folder that was searched ("Work\2026"): the full path's start is the
    /// same for every result, and it is the end that a narrow column cuts off.</summary>
    public static string PlaceIn(string root, string title, string? loc)
    {
        if (string.IsNullOrEmpty(loc)) return "";
        string r = root.TrimEnd('\\');
        if (r.Length == 0 || !loc.StartsWith(r, StringComparison.OrdinalIgnoreCase) || loc.Length > r.Length && loc[r.Length] != '\\') return loc;
        return title.TrimEnd('\\') + loc[r.Length..].TrimEnd('\\');
    }
    public static string ColLabel(string id, string kind) => id == "location" && kind == "recycle" ? "Original location" : Cols.TryGetValue(id, out var c) ? c.Label : id;
    /// <summary>["name:280", "date"] to widths; unknown and repeated ids dropped, Name always first.</summary>
    public static List<FileCol> ParseCols(IEnumerable<string>? cols, string kind)
    {
        var (all, def) = ColSet(kind);
        var res = new List<FileCol>();
        foreach (string c in cols ?? Enumerable.Empty<string>())
        {
            string[] parts = c.Split(':');
            if (Array.IndexOf(all, parts[0]) < 0 || res.Any(x => x.Id == parts[0])) continue;
            var d = Cols[parts[0]];
            double w = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double p) && p != 0 ? p : d.Width;
            res.Add(new(d.Id, Math.Clamp(w, d.Min, 1200)));
        }
        if (res.Count == 0) res.AddRange(def.Select(id => new FileCol(id, Cols[id].Width)));
        int ni = res.FindIndex(x => x.Id == "name");
        if (ni < 0) res.Insert(0, new("name", Cols["name"].Width));
        else if (ni > 0) { var n = res[ni]; res.RemoveAt(ni); res.Insert(0, n); }
        return res;
    }
    public static string[] EncodeCols(IEnumerable<FileCol> cols) => cols.Select(c => c.Id + ":" + Round(c.Width).ToString("F0", CultureInfo.InvariantCulture)).ToArray();

    /* ---- operations in words ---- */
    public static string OpWords(string? op) => op switch
    {
        "copy" => "Copying", "move" => "Moving", "recycle" => "Moving to the Recycle Bin", "delete" => "Deleting", "rename" => "Renaming", "newfolder" => "Creating a folder",
        "newfile" => "Creating a file", "restore" => "Restoring", "purge" => "Deleting for good", "empty" => "Emptying the Recycle Bin", "zip" => "Compressing", "unzip" => "Extracting",
        _ => "Working",
    };
    /// <summary>Time left in words from what is done so far; "" until it can be known.</summary>
    public static string TimeLeft(double done, double total, double ms)
    {
        if (!(total > 0) || !(done > 0) || !(ms > 1500) || done >= total) return "";
        double left = (total - done) * ms / done / 1000;
        if (left < 5) return "A few seconds left";
        if (left < 60) return $"About {Math.Max(5, Round(left / 5) * 5)} seconds left";
        static string Some(double n, string w) => $"{n} {w}{(n == 1 ? "" : "s")}";
        if (left < 3600) return $"About {Some(Round(left / 60), "minute")} left";
        double h = Math.Floor(left / 3600), m = Round((left - h * 3600) / 60);
        return $"About {Some(h, "hour")}{(m > 0 ? " " + Some(m, "minute") : "")} left";
    }
    /// <summary>The status line while a SAVED first view shows and its live listing has not replaced it yet. at 0 = age unknown.</summary>
    public static string CacheNote(long at, long now)
    {
        string when = "";
        if (at > 0 && now >= at)
        {
            double age = (now - at) / 1000.0;
            static string Ago(double n, string w) => $" from {n} {w}{(n == 1 ? "" : "s")} ago";
            when = age < 10 ? " from a few seconds ago" : age < 60 ? $" from {Round(age / 10) * 10} seconds ago" : age < 3600 ? Ago(Round(age / 60), "minute")
                : age < 86400 ? Ago(Round(age / 3600), "hour") : Ago(Round(age / 86400), "day");
        }
        return $"Saved view{when} · refreshing…";
    }

    /// <summary>
    /// The conflict dialog's answer as the file operations to ask for: one answer for all, or one each. A skipped clash is left
    /// out; items that clash with nothing ride with the first group, and go alone under "skip" when every clash is skipped.
    /// </summary>
    public static List<(string Conflict, List<string> Items)> ConflictGroups(IReadOnlyList<string> items, IEnumerable<string> conflicts, string? all, IReadOnlyDictionary<string, string>? each = null)
    {
        var res = new List<(string, List<string>)>();
        if (all == null && each == null) return res;
        var clash = new HashSet<string>(conflicts, StringComparer.OrdinalIgnoreCase);
        var free = items.Where(i => !clash.Contains(i)).ToList();
        if (all == "skip") { if (free.Count > 0) res.Add(("skip", free)); return res; }
        if (all != null) { if (items.Count > 0) res.Add((all, items.ToList())); return res; }
        foreach (string k in new[] { "keepboth", "replace" })
        {
            var mine = items.Where(i => clash.Contains(i) && each!.Any(e => e.Value == k && SamePath(e.Key, i))).ToList();
            if (mine.Count > 0) res.Add((k, mine));
        }
        if (free.Count > 0) { if (res.Count > 0) res[0].Item2.InsertRange(0, free); else res.Add(("skip", free)); }
        return res;
    }

    /* ---- errors in plain words (contract 3): the ONE place a reason becomes screen text. No code, no jargon, and what to do next. ---- */
    const string NoAnswer = "Mantle did not answer. Try again; if it keeps happening, restart Mantle.";
    const string NoReason = "Windows could not finish this and did not say why. Try again.";
    const string Generic = "Windows reported an unexpected error";
    static readonly Dictionary<string, string> Sentence = new()
    {
        ["denied"] = "Windows did not allow this. It may need administrator rights, or the item is protected.",
        ["inUse"] = "It is open in another app. Close it there, then try again.",
        ["cloudOff"] = "This file is online-only and OneDrive is not running, so it cannot be downloaded. Start OneDrive, then try again.",
        ["cloud"] = "This file is online-only and could not be downloaded. Check that OneDrive is running and signed in, then try again.",
        ["notReady"] = "The drive is not ready. Insert the disk or reconnect the drive, then try again.",
        ["diskFull"] = "There is not enough free space. Free some space, then try again.",
        ["net"] = "The network location cannot be reached. Check the connection, then try again.",
        ["tooLong"] = "The name or path is too long for Windows. Use a shorter name, or move it to a shorter folder.",
        ["writeProtected"] = "The drive is write-protected. Remove the protection, then try again.",
        ["exists"] = "An item with that name is already there. Pick another name.",
        ["notFound"] = "It is not there any more: it may have been moved or deleted. Press F5 to refresh.",
        ["badName"] = "Windows does not allow that name. Try a different one.",
        ["notEmpty"] = "The folder is not empty, so it was left alone.",
        ["damaged"] = "The disk reported damage here. Run a disk check on that drive, then try again.",
        ["cancelled"] = "Cancelled.",
        ["internal"] = "Mantle Files hit an internal error. Try again; if it keeps happening, restart Mantle.",
    };
    /// <summary>A Win32 error to the sentence it lands on; the table of lib/plain-error.js, the codes a file can meet.</summary>
    static string? Win32Key(int c) => c switch
    {
        5 or 740 or 1314 => "denied", 32 or 33 or 170 => "inUse", 362 => "cloudOff", >= 380 and <= 399 => "cloud", 21 or 4319 => "notReady", 39 or 112 => "diskFull",
        53 or 64 or 67 or 1231 or 1232 => "net", 111 or 206 => "tooLong", 19 => "writeProtected", 80 or 183 => "exists", 2 or 3 or 15 or 1168 => "notFound",
        123 or 161 => "badName", 145 => "notEmpty", 1392 => "damaged", 1223 or 1235 => "cancelled", _ => null,
    };
    static string? HrKey(uint hr) => hr switch
    {
        0x80004004 => "cancelled", 0xC0000022 => "denied", 0xC0000034 => "notFound", 0x8001010E => "internal",
        _ => (hr & 0xFFFF0000) == 0x80070000 ? Win32Key((int)(hr & 0xFFFF)) : null,
    };
    static readonly (string Key, Regex Re)[] Said = new (string, string)[]
    {
        ("denied", "access (was |is )?denied|permission denied|it needs administrator rights"),
        ("cloudOff", "cloud file provider is not running|the file is online-only and OneDrive, or the app that syncs it, is not running"),
        ("inUse", @"in use by another app|in use by something else|sharing violation|being used by another process|\bin use\b|open in another (app|program)|locked by"),
        ("cloud", "cloud (file|operation)|the online-only file could not be fetched"),
        ("notReady", @"device is not ready|drive is not ready|\bnot ready\b"),
        ("diskFull", "the disk is full|not enough (disk )?space|disk is full|no space left"),
        ("net", @"network location could not be reached|the connection dropped|network (path|name) (was )?not found|network location cannot be reached|\bunreachable\b"),
        ("tooLong", "(name|path) (is )?too long|name or folder path is too long"),
        ("writeProtected", "write[- ]protected"),
        ("exists", "already exists"),
        ("notFound", "it was not found|the (file|folder|drive) was not found|cannot find the (file|path)|could not find (file|a part of the path)|no such file|not there any more|does not exist|was not found"),
        ("badName", "Windows does not allow that name|syntax is incorrect|invalid (file )?name"),
        ("notEmpty", "(directory|folder) is not empty"),
        ("damaged", "the file or folder is damaged|corrupt(ed)? and unreadable"),
        ("cancelled", "it was cancel+ed|operation was cancel+ed|^cancel+ed$"),
        ("internal", "Mantle hit an internal error"),
        ("", @"no (bridge|answer) (to|from) Mantle|Mantle did not answer|\bsidecar\b|\bIPC\b|timed? ?out waiting"),
    }.Select(r => (r.Item1, new Regex(r.Item2, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))).ToArray();

    [GeneratedRegex(@"\(?\b0x([0-9a-f]{8})\b\)?", RegexOptions.IgnoreCase)] private static partial Regex HexRe();
    [GeneratedRegex(@"\b(?:HRESULT|hr)[ :=]*(-\d+)", RegexOptions.IgnoreCase)] private static partial Regex HrRe();
    [GeneratedRegex(@"\b(EBUSY|EACCES|EPERM|ENOENT|ENOSPC|EEXIST|ENOTEMPTY|EROFS|ENAMETOOLONG)\b")] private static partial Regex ErrnoRe();
    [GeneratedRegex(@"\s*\(?\b(HRESULT|hr|code|errno)[ :=]*-?\d+\)?", RegexOptions.IgnoreCase)] private static partial Regex CodeRe();
    [GeneratedRegex(@"\bWindows error\b[:\s]*|\b\w+(Exception|Error)\b:?\s*|\b(dry ?run|sidecar|job \w+|undefined|null|NaN|\[object Object\])\b", RegexOptions.IgnoreCase)] private static partial Regex JargonRe();

    /// <summary>Any reason (sidecar, Core, .NET) as one plain sentence with the next step. Nothing said reads as "no answer".</summary>
    public static string PlainReason(string? reason)
    {
        string raw = (reason ?? "").Trim();
        if (raw.Length == 0) return NoAnswer;
        foreach (Match m in HexRe().Matches(raw))
            if (HrKey(uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)) is { } key) return Sentence[key];
        if (HrRe().Match(raw) is { Success: true } hr && int.TryParse(hr.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) && HrKey(unchecked((uint)n)) is { } k) return Sentence[k];
        if (ErrnoRe().Match(raw) is { Success: true } en)
            return Sentence[en.Value switch
            {
                "EBUSY" => "inUse", "EACCES" or "EPERM" => "denied", "ENOENT" => "notFound", "ENOSPC" => "diskFull", "EEXIST" => "exists",
                "ENOTEMPTY" => "notEmpty", "EROFS" => "writeProtected", _ => "tooLong",
            }];
        foreach (var (key, re) in Said) if (re.IsMatch(raw)) return key.Length == 0 ? NoAnswer : Sentence[key];
        bool coded = HexRe().IsMatch(raw) || JargonRe().IsMatch(raw);
        string s = HexRe().Replace(raw, "(" + Generic + ")");
        s = JargonRe().Replace(CodeRe().Replace(s, ""), "");
        s = Regex.Replace(Regex.Replace(s, @"\s{2,}", " "), @"\s+([.,:;])", "$1").Trim().Trim(':', ',', ';', ' ');
        string rest = Regex.Replace(s.Replace("(" + Generic + ")", "").Replace(Generic, ""), @"[^\w\s]", " ").Trim();
        if (rest.Length == 0 || ((coded || s.Contains(Generic, StringComparison.Ordinal)) && !rest.Contains(' '))) return NoReason;
        s = char.ToUpperInvariant(s[0]) + s[1..];
        return s[^1] is '.' or '!' or '?' ? s : s + ".";
    }
    /// <summary>Every failed item of an operation, by name, with its reason in plain words: never "something failed".</summary>
    public static List<(string Name, string Why)> FailLines(IEnumerable<OpResult> results) => results.Where(r => !r.Ok).Select(r =>
    {
        string name = BaseName(!string.IsNullOrEmpty(r.Src) ? r.Src : r.Dst);
        string why = !string.IsNullOrEmpty(r.Why) ? PlainReason(r.Why) : r.Hr != 0 ? PlainReason($"0x{(uint)r.Hr:x8}") : "It failed and Windows gave no reason. Try again.";
        return (name.Length > 0 ? name : "an item", why);
    }).ToList();
    public const int FailMax = 50;
    /// <summary>What stands under "N of M items failed": what else has to be known first, then one line for each failed item, and how many more there are.</summary>
    public static string FailWords(IReadOnlyList<(string Name, string Why)> bad, string? note = null) => string.Join("\n",
        (string.IsNullOrEmpty(note) ? Array.Empty<string>() : new[] { note }).Concat(bad.Take(FailMax).Select(b => $"{b.Name}: {b.Why}"))
        .Concat(bad.Count > FailMax ? new[] { $"and {FmtCount(bad.Count - FailMax)} more" } : Array.Empty<string>()));
}
