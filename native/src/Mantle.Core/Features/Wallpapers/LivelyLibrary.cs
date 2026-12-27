using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>One folder of Lively's library: its record, or why there is none.</summary>
public sealed record LivelyEntry(string Id, string Folder, string Dir, JsonObject? Info, string? Error);

/// <summary>What happened to one wallpaper in an import.</summary>
public sealed record LivelyLine(string Id, string Title, bool Ok, string Reason, bool Skipped = false);

/// <summary>An import's result, kept in library.json for the picker's report.</summary>
public sealed record LivelyReport(string At, bool Ok, string Reason, IReadOnlyList<LivelyLine> Lines, string? Current);

/// <summary>The pause rules he had in Lively (or its defaults). Each rule is pause, ignore or kill.</summary>
public sealed record WallpaperRules(string Fullscreen, string Focus, string Battery, string Remote, string PowerSave, string Algorithm,
    IReadOnlyList<KeyValuePair<string, string>> Apps, bool FromLively, double InputForward = 1, double? SoundVolume = null, bool SoundOnlyOnDesktop = false)
{
    public static readonly WallpaperRules Defaults = new("pause", "ignore", "ignore", "pause", "ignore", "foreground", Array.Empty<KeyValuePair<string, string>>(), false);
}

/// <summary>
/// Reads Lively Wallpaper's folder and copies from it. Only reads: nothing here changes, starts or stops Lively. The folder
/// comes from outside (<see cref="DefaultRoot"/> is where a live run finds it).
/// </summary>
public sealed partial class LivelyLibrary
{
    public const string InfoFile = "LivelyInfo.json";
    static readonly string[] TypeNames = { "app", "web", "webaudio", "url", "bizhawk", "unity", "godot", "video", "gif", "unityaudio", "videostream", "picture" };

    readonly string? _root;

    public LivelyLibrary(string? root) => _root = root;

    public static string? DefaultRoot(Func<string, string?> env) => env("LOCALAPPDATA") is { Length: > 0 } l ? Path.Combine(l, "Lively Wallpaper") : null;

    public bool Installed => _root != null && Directory.Exists(_root);

    /// <summary>Why his Lively settings are not used, or "".</summary>
    public string SettingsReason { get; private set; } = "";

    /// <summary>The pause rules from Lively's settings; its defaults when there are none, with the reason in <see cref="SettingsReason"/>.</summary>
    public WallpaperRules ReadRules()
    {
        SettingsReason = "";
        if (!Installed) { SettingsReason = @"Lively Wallpaper is not installed for this user (no %LOCALAPPDATA%\Lively Wallpaper)"; return WallpaperRules.Defaults; }
        var (node, error) = JsonWithComments.Read(Path.Combine(_root!, "Settings.json"));
        if (node is not JsonObject s) { SettingsReason = "Lively's Settings.json could not be read: " + (error ?? "it is missing or not an object"); return WallpaperRules.Defaults; }
        string Rule(string key, string otherwise) => RuleName(s.Num(key)) ?? otherwise;
        var apps = JsonWithComments.Read(Path.Combine(_root!, "AppRules.json")).Node is JsonArray a
            ? a.OfType<JsonObject>().Where(r => r.Str("AppName") != "").Select(r => new KeyValuePair<string, string>(r.Str("AppName"), RuleName(r.Num("Rule")) ?? "pause")).ToArray()
            : Array.Empty<KeyValuePair<string, string>>();
        return new WallpaperRules(Rule("AppFullscreenPause", "pause"), Rule("AppFocusPause", "ignore"), Rule("BatteryPause", "ignore"), Rule("RemoteDesktopPause", "pause"),
            Rule("PowerSaveModePause", "ignore"), s.Num("ProcessMonitorAlgorithm") switch { 1 => "all", 2 => "gamemode", 3 => "grid", _ => "foreground" }, apps, true, s.Num("InputForward") ?? 1, s.Num("AudioVolumeGlobal"), s.Bool("AudioOnlyOnDesktop"));
    }

    static string? RuleName(double? n) => n switch { 0 => "pause", 1 => "ignore", 2 => "kill", _ => null };

    /// <summary>The id of the wallpaper Lively shows now, or null.</summary>
    public string? CurrentId()
    {
        if (!Installed) return null;
        var first = (JsonWithComments.Read(Path.Combine(_root!, "WallpaperLayout.json")).Node as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l => l.Str("LivelyInfoPath") != "");
        return first == null ? null : WallpaperIds.ForLively(Path.GetFileName(Path.TrimEndingDirectorySeparator(first.Str("LivelyInfoPath"))));
    }

    /// <summary>Every wallpaper folder Lively has.</summary>
    public IReadOnlyList<LivelyEntry> List()
    {
        var found = new List<LivelyEntry>();
        if (!Installed) return found;
        foreach (var sub in new[] { @"Library\SaveData\wptmp", @"Library\wallpapers" }) {
            DirectoryInfo[] dirs;
            try { dirs = new DirectoryInfo(Path.Combine(_root!, sub)).GetDirectories(); } catch (Exception) { continue; }
            foreach (var d in dirs.OrderBy(d => d.Name, StringComparer.Ordinal)) {
                var (node, error) = JsonWithComments.Read(Path.Combine(d.FullName, InfoFile));
                found.Add(new LivelyEntry(WallpaperIds.ForLively(d.Name), d.Name, d.FullName, node as JsonObject,
                    node is JsonObject ? null : error != null ? "its LivelyInfo.json could not be read: " + error
                    : File.Exists(Path.Combine(d.FullName, InfoFile)) ? "its LivelyInfo.json could not be read: it is not a wallpaper's record"
                    : "the folder has no LivelyInfo.json, so Lively itself could not have loaded it"));
            }
        }
        return found;
    }

    /// The property values he saved in Lively for one of its folders.
    JsonObject SavedValues(string folder)
    {
        var values = new JsonObject();
        if (JsonWithComments.Read(Path.Combine(_root!, "Library", "SaveData", "wpdata", folder, "1", "LivelyProperties.json")).Node is JsonObject o)
            foreach (var (k, v) in o) if (v is JsonObject d && d.TryGetPropertyValue("value", out var x)) values[k] = x?.DeepClone();
        return values;
    }

    static (string? Type, string Why) TypeOf(double? n) => n switch {
        7 => (WallpaperKinds.Video, ""), 8 => (WallpaperKinds.Gif, ""), 11 => (WallpaperKinds.Picture, ""), 1 or 2 => (WallpaperKinds.Web, ""),
        _ => (null, $"a Lively \"{(n is double d && d >= 0 && d < TypeNames.Length && d == Math.Floor(d) ? TypeNames[(int)d] : n == null ? "type unknown" : "type " + Data.JsJson.Number(n.Value))}\" wallpaper (an external program or stream), which only Lively can run"),
    };

    static string TitleOf(LivelyEntry e) => TidyTitle(e.Info.Str("Title") is { Length: > 0 } t ? t : e.Id);

    /// <summary>Copy one wallpaper into the library's folder and make its record (not yet in the library), or say why not.</summary>
    /// <param name="outsideFile">its record may name a file elsewhere on this PC, as Lively's own do; never for a .zip</param>
    internal static (WallpaperItem? Item, string Reason) Copy(WallpaperLibrary lib, LivelyEntry e, JsonObject? values, JsonObject origin, bool outsideFile, Func<bool>? stop)
    {
        if (e.Info == null) return (null, e.Error ?? "its LivelyInfo.json could not be read");
        var (type, why) = TypeOf(e.Info.Num("Type"));
        if (type == null) return (null, "not imported: it is " + why);
        string name = e.Info.Str("FileName"), kind = type == WallpaperKinds.Web ? "page" : "file";
        bool away = Path.IsPathRooted(name);
        string? file = !away ? WallpaperPaths.Resolve(e.Dir, name)
            : outsideFile && name.Length > 3 && name[1] == ':' && Path.IsPathFullyQualified(name) ? name : null;   // never a network path
        if (file == null && name != "") return (null, $"its {kind} is outside its own folder, so Mantle will not copy it");
        if (away && !File.Exists(file)) return (null, $"its file {name} no longer exists");
        if (file == null || !File.Exists(file)) return (null, $"its {kind} \"{(name == "" ? "(none named)" : name)}\" is missing from {e.Dir}");
        string to = lib.ItemDir(e.Id);
        bool had = Directory.Exists(to);
        string entry = away ? Path.GetFileName(name) : name.Replace('\\', '/');
        string? bad = lib.Files.CopyFolder(e.Dir, to, out _, stop) ?? (away ? lib.Files.CopyFile(file, Path.Combine(to, entry), stop) : null);
        if (bad != null) {
            if (!had) lib.Files.RemoveFolder(to);
            return (null, $"copying {e.Dir} failed: {lib.Files.Why(bad, "copying from Lively")}");
        }
        // Links are left out of the copy, so a file that was one (or lay behind one) did not come along.
        if (WallpaperPaths.Resolve(to, entry) is not string mine || !File.Exists(mine)) {
            if (!had) lib.Files.RemoveFolder(to);
            return (null, $"its {kind} is only a link to another place, so Mantle will not copy it");
        }
        string? There(string n) => WallpaperPaths.Resolve(to, n) is string p && File.Exists(p) ? n : null;
        string? thumb = There(e.Info.Str("Thumbnail"));
        return (WallpaperItem.Make(e.Id, TitleOf(e), type, entry, thumb, There(e.Info.Str("Preview")), e.Info.Str("Desc"), e.Info.Str("Author"), e.Info.Str("Arguments"),
            values, origin, lib.Now()), thumb != null ? "copied" : "copied; no thumbnail yet, one is made from the video when the Wallpapers window opens");
    }

    /// <summary>Copy his Lively wallpapers in, the one it shows now first, saving after each. What is there already stays as it is,
    /// and what he removed stays removed unless <paramref name="force"/>. Slow: call it off the UI thread.</summary>
    /// <param name="each">done so far, how many in all, and this one's line</param>
    public LivelyReport Import(WallpaperLibrary lib, bool force = false, Action<int, int, LivelyLine>? each = null, Func<bool>? stop = null)
    {
        string at = WallpaperItem.Iso(lib.Now());
        LivelyReport None(string why) => new(at, false, why, Array.Empty<LivelyLine>(), null);
        if (!Installed) return None("Lively Wallpaper is not installed for this user, so there was nothing to import");
        if (lib.Blocked is string gate) return None("nothing was imported: " + gate);
        string? current = CurrentId();
        var all = List().OrderBy(e => e.Id == current ? 0 : 1).ToArray();
        if (all.Length == 0) return None($"Lively's library at {Path.Combine(_root!, "Library")} has no wallpapers in it");
        var lines = new List<LivelyLine>();
        foreach (var e in all) {
            if (stop?.Invoke() == true) break;
            LivelyLine line;
            bool gone;
            lock (lib.Sync) gone = lib.Data.Arr("removed")!.Any(r => Loose.Text(r) == e.Id);
            if (lib.Get(e.Id) is { } have) line = new(e.Id, have.Title, true, "already in the library; left as it is");
            else if (gone && !force) line = new(e.Id, TitleOf(e), true, "you removed it from Mantle, so it was not copied again", Skipped: true);
            else {
                var (item, reason) = Copy(lib, e, SavedValues(e.Folder), new JsonObject { ["from"] = "lively", ["livelyId"] = e.Id, ["path"] = e.Dir }, true, stop);
                if (item != null) {
                    string? unsaved = lib.Change(d => {
                        d.Arr("items")!.Add((JsonNode)item.Json);
                        var r = d.Arr("removed")!;
                        for (int i = r.Count - 1; i >= 0; i--) if (Loose.Text(r[i]) == e.Id) r.RemoveAt(i);
                        if (current == e.Id && lib.Selected == null) d["selected"] = e.Id;
                    });
                    if (unsaved != null) reason += "; " + unsaved;
                }
                line = new(e.Id, TitleOf(e), item != null, reason);
            }
            lines.Add(line);
            each?.Invoke(lines.Count, all.Length, line);
        }
        int failed = lines.Count(l => !l.Ok);
        bool whole = lines.Count == all.Length;
        var report = new LivelyReport(at, failed == 0 && whole, !whole ? $"the import was stopped after {lines.Count} of {all.Length}"
            : failed > 0 ? $"{failed} of {all.Length} could not be imported" : $"{lines.Count(l => !l.Skipped)} of {all.Length} in the library", lines, current);
        lib.Change(d => {
            if (lib.Selected == null && lib.FirstHealthy() is { } first) d["selected"] = first.Id;
            d["lively"] = new JsonObject { ["importedAt"] = whole ? at : null, ["root"] = _root, ["current"] = current, ["report"] = ToJson(report, _root) };
        });
        return report;
    }

    internal static JsonObject ToJson(LivelyReport r, string? root) => new() {
        ["at"] = r.At, ["root"] = root, ["ok"] = r.Ok, ["reason"] = r.Reason,
        ["lines"] = new JsonArray(r.Lines.Select(l => {
            var o = new JsonObject { ["livelyId"] = l.Id, ["title"] = l.Title, ["ok"] = l.Ok, ["reason"] = l.Reason };
            if (l.Skipped) o["skipped"] = true;
            return (JsonNode)o;
        }).ToArray()),
        ["current"] = r.Current,
    };

    /// <summary>The last import kept in library.json, or null when there never was one.</summary>
    public static LivelyReport? LastReport(WallpaperLibrary lib)
    {
        lock (lib.Sync) {
            if (lib.Data.Obj("lively").Obj("report") is not { } r) return null;
            return new LivelyReport(r.Str("at"), r.Bool("ok"), r.Str("reason"), r.Arr("lines")?.OfType<JsonObject>()
                .Select(l => new LivelyLine(l.Str("livelyId"), l.Str("title"), l.Bool("ok"), l.Str("reason"), l.Bool("skipped"))).ToArray() ?? Array.Empty<LivelyLine>(),
                r.Str("current") is { Length: > 0 } c ? c : null);
        }
    }

    /// Has an import ever finished?
    public static bool Imported(WallpaperLibrary lib) { lock (lib.Sync) return lib.Data.Obj("lively").Str("importedAt") != ""; }

    /// <summary>A download's file name as a title: the site's credit and the size go, dashes become spaces. A title with a space is his own and stays.</summary>
    public static string TidyTitle(string raw)
    {
        string s = raw.Trim();
        if (s == "" || s.Any(char.IsWhiteSpace) || s.IndexOfAny(new[] { '-', '_' }) < 0) return s;
        string cut = DashRe().Replace(SizeRe().Replace(EzgifRe().Replace(MoeRe().Replace(s, ""), ""), ""), " ").Trim();
        return cut == "" ? s : char.ToUpperInvariant(cut[0]) + cut[1..];
    }

    [GeneratedRegex(@"[-_]?moewalls[-_.]com.*$", RegexOptions.IgnoreCase)] private static partial Regex MoeRe();
    [GeneratedRegex(@"[-_]?ezgif[-_.]com.*$", RegexOptions.IgnoreCase)] private static partial Regex EzgifRe();
    [GeneratedRegex(@"[-_]?(resize[-_]?)?(video)?[0-9]{3,4}[-_x][0-9]{3,4}$", RegexOptions.IgnoreCase)] private static partial Regex SizeRe();
    [GeneratedRegex("[-_]+")] private static partial Regex DashRe();
}
