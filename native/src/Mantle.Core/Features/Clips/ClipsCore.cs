using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.Clips;

// lane rec-1221: the pure half of Clips (lib/features/_clips-core.js): names, groups, words, where Win+G goes, whether
// Mantle may press Win+Alt+R, where the panel stands. No clock, no file, no window: everything is passed in.

/// One file in the Captures folder. Times are Unix ms.
public sealed record ClipsFile(string Name, long Size, long MtimeMs, long BirthMs);

/// What the MP4 index says about a clip (null = not known).
public sealed record ClipsMeta(long? DurationMs, int? Width, int? Height);

public sealed record ClipsItem(string Name, string Kind, string Title, long At, long Size, string SizeWords, long MtimeMs,
    long? DurationMs, int? Width, int? Height, bool Growing);

public sealed record ClipsGroup(string Label, IReadOnlyList<ClipsItem> Items);

public sealed record ClipsGallery(IReadOnlyList<ClipsItem> Items, IReadOnlyList<ClipsGroup> Groups, int All, int Video, int Image);

/// The window in front, from the sidecar's record.target.
public sealed record ClipsTarget(string Hwnd, string? Exe, string? Title, bool Desktop = false, bool Mantle = false, string? Game = null, int Quns = -1);

/// Where one Win+G goes: "panel" or "gamebar", and why.
public sealed record ClipsRoute(string To, string Why);

/// What the Record button may do. How: "keys" (Mantle may press Win+Alt+R), "hint" (a game: the user presses it), "none".
public sealed record ClipsPlan(bool Can, string How, string Why, string? Game = null);

public readonly record struct ClipsRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// The bar's pill at rest. Shape "pill" or "edge", Edge "bottom" or "top".
public sealed record ClipsPill(ClipsRect Rect, string Shape = "pill", string Edge = "bottom");

/// <summary>Where the panel's window stands. Low: its spot with no bar; Reach / Rest: how far up the card sits with the bar
/// up / hidden; Full: the window's height with the reach band.</summary>
public sealed record ClipsSpot(ClipsRect Low, int Height, int Full, int Reach, int Rest);

public static class ClipsCore
{
    /// The Record panel's window title: also how the engine knows the panel itself from Mantle's other windows.
    public const string PanelTitle = "Mantle Record";

    static readonly HashSet<string> VideoExt = new(StringComparer.Ordinal) { ".mp4", ".webm", ".mkv", ".mov" };
    static readonly HashSet<string> ImageExt = new(StringComparer.Ordinal) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };

    static readonly Regex ExtRe = new(@"\.[^.\\/]+$", RegexOptions.CultureInvariant);
    static readonly Regex ClipRe = new(@"^(.*?)\s+(\d{4})-(\d{2})-(\d{2}) (\d{2})-(\d{2})-(\d{2})$", RegexOptions.CultureInvariant | RegexOptions.Singleline);
    static readonly Regex ShotRe = new(@"^(.*?)\s+(\d{1,2})_(\d{1,2})_(\d{4}) (\d{1,2})_(\d{2})_(\d{2}) ([AP]M)$", RegexOptions.CultureInvariant | RegexOptions.Singleline);
    static readonly Regex SpacesRe = new(@"\s+", RegexOptions.CultureInvariant);
    static readonly Regex RangeRe = new(@" \(\d+m\d+s-\d+m\d+s\)( \d+)?$", RegexOptions.CultureInvariant);

    public static string ExtOf(string? name)
    {
        var m = ExtRe.Match(name ?? "");
        return m.Success ? m.Value.ToLowerInvariant() : "";
    }

    /// "video", "image", or null for a file the gallery does not list.
    public static string? KindOf(string? name)
    {
        string e = ExtOf(name);
        return VideoExt.Contains(e) ? "video" : ImageExt.Contains(e) ? "image" : null;
    }

    static string StemOf(string name) => ExtRe.Replace(name, "");

    // ---- names -------------------------------------------------------------------------------------------------------

    /// <summary>Game Bar's own names: "&lt;title&gt; 2026-01-31 16-52-26.mp4" (clips) and "&lt;title&gt; 1_31_2026 4_52_26 PM.png"
    /// (screenshots), in local time. Any other name is its own title, with no time.</summary>
    public static (string Title, long? At) ParseName(string? name, TimeZoneInfo? zone = null)
    {
        string stem = StemOf(name ?? "");
        static int N(Group g) => int.Parse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture);
        static string Clean(string t) { t = SpacesRe.Replace(t, " ").Trim(); return t.Length > 0 ? t : "Untitled"; }
        var m = ClipRe.Match(stem);
        if (m.Success)
            return (Clean(m.Groups[1].Value), Local(N(m.Groups[2]), N(m.Groups[3]), N(m.Groups[4]), N(m.Groups[5]), N(m.Groups[6]), N(m.Groups[7]), zone));
        m = ShotRe.Match(stem);
        if (m.Success) {
            int h = N(m.Groups[5]) % 12 + (m.Groups[8].Value == "PM" ? 12 : 0);
            return (Clean(m.Groups[1].Value), Local(N(m.Groups[4]), N(m.Groups[2]), N(m.Groups[3]), h, N(m.Groups[6]), N(m.Groups[7]), zone));
        }
        return (stem, null);
    }

    /// A local date and time as Unix ms; parts out of range roll over (as the JS Date does). Null when no such date fits.
    static long? Local(int y, int mo, int d, int h, int mi, int s, TimeZoneInfo? zone)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        try {
            var t = new DateTime(y, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(mo - 1).AddDays(d - 1).AddHours(h).AddMinutes(mi).AddSeconds(s);
            if (tz.IsInvalidTime(t)) t = t.AddHours(1);   // the hour the clocks skip in spring
            return new DateTimeOffset(t, tz.GetUtcOffset(t)).ToUnixTimeMilliseconds();
        } catch (ArgumentException) { return null; }      // ArgumentOutOfRangeException too: year 0, or past 9999
    }

    static DateTime LocalOf(long ms, TimeZoneInfo? zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(ms, 0L, 253_402_000_000_000L)), zone ?? TimeZoneInfo.Local).DateTime;

    // ---- words -------------------------------------------------------------------------------------------------------

    public static string DayLabel(long at, long now, TimeZoneInfo? zone = null)
    {
        DateTime d = LocalOf(at, zone), n = LocalOf(now, zone);
        if (d.Date == n.Date) return "Today";
        if (d.Date == LocalOf(now - 86_400_000, zone).Date) return "Yesterday";
        return d.ToString(d.Year == n.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    public static string SizeWords(long bytes)
    {
        if (bytes < 0) return "";
        static string F(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
        double n = bytes;
        if (n < 1024) return F(n, "0") + " B";
        if (n < 1048576) return F(Math.Floor(n / 1024 + 0.5), "0") + " KB";
        if (n < 1073741824) return F(n / 1048576, n < 10 * 1048576 ? "0.0" : "0") + " MB";
        return F(n / 1073741824, "0.00") + " GB";
    }

    /// "m:ss", or "h:mm:ss" from an hour.
    public static string Clock(double ms)
    {
        long s = double.IsFinite(ms) && ms > 0 ? (long)Math.Floor(ms / 1000) : 0;
        long h = s / 3600, m = s % 3600 / 60, r = s % 60;
        return h > 0 ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:00}:{r:00}") : string.Create(CultureInfo.InvariantCulture, $"{m}:{r:00}");
    }

    // ---- the gallery ---------------------------------------------------------------------------------------------------

    /// <summary>The list as the gallery shows it: newest first (the time in the name, else the earlier of birth and write),
    /// in day groups. The counts stay whole under a filter ("video" / "image"; anything else = all).</summary>
    public static ClipsGallery Gallery(IEnumerable<ClipsFile> files, IReadOnlyDictionary<string, ClipsMeta>? meta, long now, string? filter = null,
        string? growing = null, TimeZoneInfo? zone = null)
    {
        var all = new List<ClipsItem>();
        int video = 0, image = 0;
        foreach (ClipsFile f in files) {
            string? kind = KindOf(f.Name);
            if (kind == null) continue;
            if (kind == "video") video++; else image++;
            if (filter is "video" or "image" && filter != kind) continue;
            var (title, named) = ParseName(f.Name, zone);
            long at = named ?? Math.Max(0, f.BirthMs > 0 && f.MtimeMs > 0 ? Math.Min(f.BirthMs, f.MtimeMs) : Math.Max(f.BirthMs, f.MtimeMs));
            ClipsMeta? m = null;
            meta?.TryGetValue(f.Name, out m);
            all.Add(new ClipsItem(f.Name, kind, title, at, f.Size, SizeWords(f.Size), f.MtimeMs, m?.DurationMs, m?.Width, m?.Height, Same(f.Name, growing)));
        }
        all.Sort((a, b) => a.At != b.At ? b.At.CompareTo(a.At) : string.CompareOrdinal(a.Name, b.Name));
        var groups = new List<ClipsGroup>();
        List<ClipsItem>? run = null;
        string? label = null;
        foreach (ClipsItem it in all) {
            string l = DayLabel(it.At, now, zone);
            if (run == null || l != label) { run = new List<ClipsItem>(); label = l; groups.Add(new ClipsGroup(l, run)); }
            run.Add(it);
        }
        return new ClipsGallery(all, groups, video + image, video, image);
    }

    /// File names on Windows are the same whatever their case.
    public static bool Same(string? a, string? b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// The thumbnail cache's file name: a hash of name, size and write time, so a changed clip gets a new picture and the
    /// cache folder never holds a window's title.
    public static string ThumbKey(string name, long size, long mtimeMs)
    {
        string s = string.Create(CultureInfo.InvariantCulture, $"{name.ToLowerInvariant()}|{size}|{mtimeMs}");
        uint h = 0x811c9dc5;
        foreach (char c in s) { h ^= c; h = unchecked(h * 0x01000193); }
        return string.Create(CultureInfo.InvariantCulture, $"{h:x8}-{s.Length:x}.png");
    }

    /// <summary>The trimmed copy's name: "&lt;stem&gt; (0m05s-0m20s).mp4", then " 2", " 3"... while taken. A trim of a trim
    /// replaces the range instead of stacking a second one. A name whose ".part" exists is taken too: a Mantle that died in the
    /// middle of a trim leaves one, and both cutters refuse to write over it.</summary>
    public static string TrimName(string name, long startMs, long endMs, Func<string, bool> exists, long now = 0)
    {
        bool taken(string n) => exists(n) || exists(n + ".part");
        string ext = ExtOf(name);
        if (ext.Length == 0) ext = ".mp4";
        string stem = RangeRe.Replace(StemOf(name), "");
        static string W(long ms) { long s = Math.Max(0, ms) / 1000; return string.Create(CultureInfo.InvariantCulture, $"{s / 60}m{s % 60:00}s"); }
        string head = $"{stem} ({W(startMs)}-{W(endMs)})";
        if (!taken(head + ext)) return head + ext;
        for (int i = 2; i < 1000; i++) {
            string n = string.Create(CultureInfo.InvariantCulture, $"{head} {i}{ext}");
            if (!taken(n)) return n;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{head} {now}{ext}");
    }

    // ---- where Win+G goes ------------------------------------------------------------------------------------------------

    public const string ExclusiveWhy = "an exclusive full-screen game is in front, where no window can show over it, so Win+G opened Windows' Game Bar";

    public static ClipsRoute Route(bool on, bool panel, int quns, string? game)
    {
        if (!on) return new("gamebar", "Mantle Clips is off or not healthy, so Win+G is Windows' Game Bar");
        if (!panel) return new("gamebar", "the Win+G setting is off, so Win+G opens Windows' Game Bar");
        if (quns == 3) return new("gamebar", ExclusiveWhy);
        if (!string.IsNullOrEmpty(game)) return new("panel", "a game in a window or borderless: the panel shows over it as a normal window");
        return new("panel", "the panel");
    }

    // ---- never keys to a game --------------------------------------------------------------------------------------------

    static readonly HashSet<string> Games = new(new[] {
        "valorant-win64-shipping", "valorant", "robloxplayerbeta", "minecraft.windows", "fortniteclient-win64-shipping", "cs2", "csgo", "r5apex",
        "rocketleague", "gta5", "overwatch", "league of legends", "escapefromtarkov", "cyberpunk2077",
    }.Concat(GameModePlan.KnownGames.Concat(GameModePlan.RunExes).Select(Bare)), StringComparer.Ordinal);
    static readonly string[] GameStarts = { "riotclient", "minecraft", "valorant", "leagueclient", "roblox" };

    /// The exe's name alone: no folder, no ".exe", lower case.
    static string Bare(string? exe)
    {
        string b = GameModePlan.BaseName(exe).Trim().ToLowerInvariant();
        return b.EndsWith(".exe", StringComparison.Ordinal) ? b[..^4] : b;
    }

    /// The game in front by name, or null. The sidecar's own word counts too, and so does every game Mantle rests for.
    public static string? KnownGame(ClipsTarget? t)
    {
        if (t == null) return null;
        string b = Bare(t.Exe);
        if (b.Length > 0 && (Games.Contains(b) || GameStarts.Any(p => b.StartsWith(p, StringComparison.Ordinal)))) return b;
        if (b is "javaw" or "java" && (t.Title ?? "").TrimStart().StartsWith("minecraft", StringComparison.OrdinalIgnoreCase)) return "Minecraft";
        return string.IsNullOrWhiteSpace(t.Game) ? null : t.Game;
    }

    public const string GameWhy = "Mantle never sends keys to a game: press Win+Alt+R to record it with Windows' own recorder";

    /// <summary>May the Record button press Win+Alt+R? Never while a game is in front, while Mantle rests for one, or in
    /// exclusive full screen. The sidecar's record.keys refuses the same cases again by itself.</summary>
    public static ClipsPlan RecordPlan(ClipsTarget? target, bool resting, int quns, bool recording)
    {
        string? game = KnownGame(target) ?? (resting ? "game" : quns == 3 || target?.Quns == 3 ? "exclusive" : null);
        if (game != null) return new(false, "hint", GameWhy, game);
        if (target == null || target.Hwnd.Length == 0 || target.Hwnd == "0") return new(false, "none", "no app is in front to record");
        if (target.Desktop) return new(false, "none", "Windows cannot record the desktop or File Explorer");
        if (target.Mantle) return new(false, "none", "Mantle's own window is in front: click the app to record first");
        return new(true, "keys", recording ? "stops Windows' recording" : "records this window with Windows' own recorder (Win+Alt+R)");
    }

    static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal) {
        ["opera"] = "Opera", ["msedge"] = "Edge", ["chrome"] = "Chrome", ["firefox"] = "Firefox", ["quartz"] = "Quartz", ["helm"] = "Helm",
        ["code"] = "VS Code", ["discord"] = "Discord", ["javaw"] = "Minecraft",
    };

    /// The window's app in a few words, for the panel's chip.
    public static string AppLabel(ClipsTarget? t)
    {
        if (t == null) return "";
        string b = Bare(t.Exe);
        if (Labels.TryGetValue(b, out string? known)) return known;
        string title = t.Title ?? "";
        int cut = title.LastIndexOf(" - ", StringComparison.Ordinal);
        if (cut >= 0) {
            string last = title[(cut + 3)..].Trim();
            if (last.Length is > 0 and <= 28) return last;
        }
        return b.Length > 0 ? char.ToUpperInvariant(b[0]) + b[1..] : "this app";
    }

    // ---- where the panel stands -------------------------------------------------------------------------------------------

    public const int Edge = 6, PanelWidth = 340, Margin = 18;

    static int R(double v) => (int)Math.Floor(v + 0.5);   // JS Math.round

    /// <summary>The bottom-right corner of the work area as if the bar were not there, plus how far up the card rests: Reach
    /// with the bar up (its window's bottom on the bar's resting top), Rest with it hidden (on the hidden pill's top).
    /// (lib/bar-follow.js reachOver, restOver, liftsOver.)</summary>
    public static ClipsSpot PanelSpot(ClipsRect work, ClipsRect? bar, ClipsPill? pill, int w, int h)
    {
        h = Math.Max(120, Math.Min(work.Height, h));
        var low = new ClipsRect(work.Right - w - Edge, work.Bottom - h - Edge, w, h);
        int reach = Math.Max(0, Math.Min(ReachOver(low, bar, work), low.Y - work.Y));
        return new ClipsSpot(low, h, h + reach, reach, RestOver(low, pill, reach));
    }

    static int ReachOver(ClipsRect r, ClipsRect? bar, ClipsRect work)
    {
        if (bar is not { } b || b.Width <= 0 || b.Height <= 0 || r.Width <= 0 || r.Height <= 0) return 0;
        if (!(b.X < r.Right && b.Right > r.X)) return 0;                                       // not across it
        if (b.Y + b.Height / 2.0 < work.Y + work.Height / 2.0) return 0;                       // a bar at the top edge
        return Math.Max(0, r.Bottom - b.Y);
    }

    static int RestOver(ClipsRect r, ClipsPill? pill, int reach)
    {
        if (reach <= 0 || pill == null || pill.Edge == "top" || pill.Rect.Height <= 0) return 0;
        if (pill.Shape == "edge") return Math.Clamp(r.Bottom - pill.Rect.Bottom, 0, reach);   // a bar across the edge drops out fully
        return (int)Mantle.Core.Features.Toasts.BannerGlide.Rest(r.Bottom, pill.Rect.Y, pill.Rect.Height, reach);
    }

    /// The card's own rectangle inside the panel's window, lifted that far.
    public static ClipsRect PanelCard(ClipsRect window, int h, int lift, int margin = Margin) =>
        new(window.X + margin, window.Y + window.Height - Math.Max(0, lift) - h + margin, window.Width - 2 * margin, h - 2 * margin);

    /// The gallery window: centred on the work area, never larger than it less 80.
    public static ClipsRect GallerySpot(ClipsRect work)
    {
        int w = Math.Min(1180, work.Width - 80), h = Math.Min(760, work.Height - 80);
        return new(R(work.X + (work.Width - w) / 2.0), R(work.Y + (work.Height - h) / 2.0), w, h);
    }
}
