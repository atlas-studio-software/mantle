using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Search;

/// <summary>One file row, as search.files answers it (Electron's field names in <see cref="Json"/>).</summary>
public sealed record FileRow(string Id, string Name, string Subtitle, string Path, bool IsDir, JsonNode? Modified, bool Recent, int Score)
{
    public string Glyph => IsDir ? "folder" : "file";
    public JsonObject Json() => new()
    {
        ["id"] = Id, ["kind"] = "file", ["name"] = Name, ["subtitle"] = Subtitle, ["path"] = Path, ["icon"] = null, ["glyph"] = Glyph,
        ["isDir"] = IsDir, ["modified"] = Modified?.DeepClone(), ["recent"] = Recent, ["score"] = Score,
    };
}

/// <summary>What a file query came to. Ok with no rows and a reason is a normal answer; Superseded means "draw nothing new".</summary>
public sealed record FileAnswer(bool Ok, string Q, IReadOnlyList<FileRow> Items, string Reason, double? Ms = null, bool Superseded = false)
{
    public JsonObject Json()
    {
        var a = new JsonArray();
        foreach (var r in Items) a.Add((JsonNode)r.Json());
        var o = new JsonObject { ["ok"] = Ok, ["q"] = Q, ["items"] = a, ["reason"] = Reason };
        if (Ms is double ms) o["ms"] = ms;
        if (Superseded) o["superseded"] = true;
        return o;
    }
}

/// <summary>A file opened or shown (or why not). A dry run says what it would have done.</summary>
public sealed record OpenAnswer(bool Ok, string Reason = "", bool DryRun = false);

/// <summary>
/// lib/features/search.js makeCommands: files by name from the Windows Search index (the platform's <c>search.files</c>),
/// ranked best first, and opening one of the rows it offered. Nothing typed or found is ever logged: a log line carries the
/// KIND of a failure only.
/// </summary>
public sealed partial class FileSearch
{
    public const int FileLimit = 8, FileFetch = 24, MinChars = 2, QueryMax = 200, OfferCap = 400, RecentBoost = 60;
    public const int DebounceMs = 150;
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(6), OfferTtl = TimeSpan.FromMinutes(30);

    /// <summary>What it needs from outside. Open / Reveal: null when it opened, else why not (the reason stays off the screen).</summary>
    public sealed record Deps(Func<string, JsonObject, TimeSpan, CancellationToken, ValueTask<PlatformReply>> Call, string Home, bool DryRun, Action<string> Log)
    {
        public Func<string, string, bool>? Recent { get; init; }       // (name, path)
        public Func<DateTimeOffset> Now { get; init; } = static () => DateTimeOffset.UtcNow;
        public Func<string, bool> Exists { get; init; } = static p => File.Exists(p) || Directory.Exists(p);
        public Func<string, string?> Open { get; init; } = ShellOpen;
        public Func<string, string?> Reveal { get; init; } = ExplorerSelect;
    }

    readonly Deps _d;
    readonly string _home, _homeLower;
    readonly Dictionary<string, DateTimeOffset> _offered = new(StringComparer.Ordinal);
    readonly LinkedList<string> _order = new();     // oldest first, for the cap

    public FileSearch(Deps deps) { _d = deps; _home = deps.Home.TrimEnd('\\', '/'); _homeLower = Js.Lower(_home); }

    [GeneratedRegex(@"^(desktop|documents|downloads|onedrive[^\\]*|pictures|videos|music)(\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Personal();
    [GeneratedRegex(@"\.[^.\\]{1,8}$", RegexOptions.CultureInvariant)] private static partial Regex Extension();
    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)] private static partial Regex NotWord();
    [GeneratedRegex(@"^[A-Za-z]:[\\/]", RegexOptions.CultureInvariant)] private static partial Regex DrivePath();
    [GeneratedRegex(@"[^\w.-]", RegexOptions.ECMAScript)] private static partial Regex NotDetail();

    /// <summary>
    /// ui/launcher/launcher.js#wantsFiles: is this worth a file query at all? Two letters or more, and not a sum
    /// (one letter matches half the disk; "12*3" is the calculator's).
    /// </summary>
    public static bool Wants(string? typed)
    {
        string q = (typed ?? "").Trim();
        return q.Length >= MinChars && LauncherCalc.Evaluate(q) == null;
    }

    /// <summary>
    /// How well a file's name fits what was typed (both already lower case): exact 1000, starts 900, a word starts 800,
    /// contains 700, every typed term starts a word 650, the index's own match 600; each minus up to 80 for a longer name.
    /// </summary>
    public static int Score(string name, string qLower)
    {
        string lower = Js.Lower(name), stem = Extension().Replace(lower, ""), q = qLower;
        int extra = Math.Clamp(stem.Length - q.Length, 0, 80);
        if (lower == q || stem == q) return 1000;
        if (lower.StartsWith(q, StringComparison.Ordinal)) return 900 - extra;
        var words = NotWord().Split(lower).Where(w => w.Length > 0).ToList();
        if (words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 800 - extra;
        if (lower.Contains(q, StringComparison.Ordinal)) return 700 - extra;
        var terms = NotWord().Split(q).Where(w => w.Length > 0).ToList();
        if (terms.Count > 1 && terms.All(t => words.Any(w => w.StartsWith(t, StringComparison.Ordinal)))) return 650 - extra;
        return 600 - extra;
    }

    /// The folder with the user's profile written as ~.
    public static string Tilde(string folder, string home) =>
        home.Length > 0 && (folder.Equals(home, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase)) ? "~" + folder[home.Length..] : folder;

    static FileAnswer Nothing(string q, string reason = "", bool ok = true) => new(ok, q, [], reason);

    static string? Text(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool True(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>search.files {q}. A null query is one that was not text.</summary>
    public async ValueTask<FileAnswer> FilesAsync(string? raw, CancellationToken cancel = default)
    {
        if (raw == null) return Nothing("", SearchWords.NotText, false);
        string q = raw.Trim();
        if (q.Length < MinChars) return Nothing(q);
        if (q.Length > QueryMax) return Nothing(q, SearchWords.Long);
        var r = await _d.Call("search.files", new JsonObject { ["q"] = q, ["max"] = FileFetch, ["scope"] = _home, ["ttl"] = 5000 }, CallTimeout, cancel).ConfigureAwait(true);
        if (!r.Ok)
        {
            var (superseded, kind, reason) = SearchWords.Explain(r);
            if (superseded) return new FileAnswer(true, q, [], "", null, true);
            _d.Log("file search failed: " + kind);
            return Nothing(q, reason, false);
        }
        var res = r.Result;
        if (!True(res, "ok"))
        {
            string detail = NotDetail().Replace(Text(res, "detail") ?? "", "");
            _d.Log("file search: the index could not answer (" + (detail.Length > 0 ? detail : "no detail") + ")");
            return Nothing(q, SearchWords.Plain(Text(res, "reason"), SearchWords.Generic)!, false);
        }
        string lower = Js.Lower(q);
        var scored = new List<(int S, int Personal, int I, string Name, string Folder, string Path, bool IsDir, JsonNode? Modified, bool Recent)>();
        if (res.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var f in items.EnumerateArray())
            {
                string? path = Text(f, "path");
                if (string.IsNullOrEmpty(path)) continue;       // a row with no path cannot be opened
                string name = Text(f, "name") is { Length: > 0 } n ? n : Path.GetFileName(path);
                string folder = Text(f, "folder") ?? "";
                string rel = folder.StartsWith(_home + "\\", StringComparison.OrdinalIgnoreCase) ? folder[(_home.Length + 1)..] : "";
                bool recent = _d.Recent?.Invoke(name, path) == true;
                JsonNode? modified = f.TryGetProperty("modified", out var m) && m.ValueKind is JsonValueKind.String or JsonValueKind.Number ? JsonNode.Parse(m.GetRawText()) : null;
                scored.Add((Score(name, lower) + (recent ? RecentBoost : 0), rel.Length == 0 || Personal().IsMatch(rel) ? 1 : 0, scored.Count, name, folder, path, True(f, "isDir"), modified, recent));
            }
        var rows = scored.OrderByDescending(x => x.S).ThenByDescending(x => x.Personal).ThenBy(x => x.I).Take(FileLimit)
            .Select(x => new FileRow(Js.StableId("file", x.Path), x.Name, Tilde(x.Folder, _home), x.Path, x.IsDir, x.Modified, x.Recent, x.S)).ToList();
        foreach (var row in rows) Offer(row.Path);
        double? ms = res.TryGetProperty("ms", out var msv) && msv.ValueKind == JsonValueKind.Number ? msv.GetDouble() : null;
        return new FileAnswer(true, q, rows, SearchWords.Plain(Text(res, "reason"), "")!, ms);
    }

    static string Key(string path) => Js.Lower(Path.GetFullPath(path));

    void Offer(string path)
    {
        string k;
        try { k = Key(path); } catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return; }
        if (_offered.ContainsKey(k)) _order.Remove(k);
        _offered[k] = _d.Now();
        _order.AddLast(k);
        while (_order.Count > OfferCap) { _offered.Remove(_order.First!.Value); _order.RemoveFirst(); }
    }

    /// How many rows it remembers offering (never more than <see cref="OfferCap"/>).
    public int OfferedCount => _offered.Count;

    /// <summary>search.openFile {path, reveal}: only a row this search offered in the last 30 minutes, inside the profile, still on disk.</summary>
    public OpenAnswer OpenFile(string? p, bool reveal)
    {
        // a plain drive path only: no share, no device path, nothing relative
        if (string.IsNullOrEmpty(p) || p.Length > 32767 || p.Contains('\0') || !DrivePath().IsMatch(p)) return new(false, SearchWords.BadPath);
        string norm;
        try { norm = Path.GetFullPath(p); } catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return new(false, SearchWords.BadPath); }
        if (!Js.Lower(norm).StartsWith(_homeLower + "\\", StringComparison.Ordinal)) return new(false, SearchWords.Outside);
        if (!_offered.TryGetValue(Js.Lower(norm), out var at) || _d.Now() - at > OfferTtl) return new(false, SearchWords.NotOffered);
        if (!_d.Exists(norm)) return new(false, SearchWords.Gone);
        if (_d.DryRun) return new(true, reveal ? "dry run: would run explorer.exe /select,\"" + norm + "\"" : "dry run: would open " + norm, true);
        string? why;
        try { why = (reveal ? _d.Reveal : _d.Open)(norm); } catch (Exception e) { why = e.GetType().Name; }
        if (why == null) return new(true);
        _d.Log("open file failed (" + (reveal ? "show in folder" : "open") + ")");
        return new(false, !_d.Exists(norm) ? SearchWords.Gone : reveal ? SearchWords.NoReveal : SearchWords.NoOpen);
    }

    static string? ShellOpen(string path)
    {
        try { using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return null; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { return e.Message; }
    }

    static string? ExplorerSelect(string path)
    {
        try
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(win, "explorer.exe"), "/select,\"" + path + "\"") { UseShellExecute = false });
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { return e.Message; }
    }
}
