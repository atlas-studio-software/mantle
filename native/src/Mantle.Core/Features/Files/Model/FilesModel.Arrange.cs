using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mantle.Core.Features.Files.Model;

public sealed record FilesFilter(IReadOnlyList<string>? Kind = null, string? Date = null, string? Size = null)
{
    public bool Active => Kind is { Count: > 0 } || !string.IsNullOrEmpty(Date) || !string.IsNullOrEmpty(Size);
}
public sealed record ArrangeSpec(string Sort = "name", bool Desc = false, string Group = "none", bool ShowHidden = false,
    IReadOnlyDictionary<string, string>? Types = null, FilesFilter? Filter = null, long Now = 0, string DateField = "m");
public readonly record struct FileGroup(string Label, int Start, int Count);
public sealed record Arranged(IReadOnlyList<FileItem> Shown, IReadOnlyList<FileGroup>? Groups);
public readonly record struct SyncState(string Key, string Label, int Rank);

public static partial class FilesModel
{
    /* ---- natural order: a sort KEY plain ordinal compare can order (case-insensitive, digit runs by value, punctuation before digits before letters) ---- */
    static readonly char[] KeyMap = BuildKeyMap();
    static char[] BuildKeyMap()
    {
        var map = new char[128];
        int rank = 1;
        for (int c = 0; c < 128; c++)
        {
            if (c is (>= 48 and <= 57) or (>= 97 and <= 122)) map[c] = (char)c;
            else if (c is >= 65 and <= 90) map[c] = (char)(c + 32);
            else if (c >= 32) map[c] = (char)Math.Min(47, rank++);
            else map[c] = '\u0001';
        }
        return map;
    }
    public static string NatKey(string s)
    {
        var o = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length;)
        {
            char c = s[i];
            if (c is >= '0' and <= '9')
            {
                int j = i;
                while (j < s.Length && s[j] is >= '0' and <= '9') j++;
                int k = i;
                while (k < j - 1 && s[k] == '0') k++;
                // '0', then the run's length as one char (a longer number is bigger), then the digits
                o.Append('0').Append((char)(49 + Math.Min(j - k, 40))).Append(s, k, j - k);
                i = j;
                continue;
            }
            o.Append(c < 128 ? KeyMap[c] : char.ToLowerInvariant(c));
            i++;
        }
        return o.ToString();
    }
    public static int CompareNames(FileItem a, FileItem b)
    {
        int r = string.CompareOrdinal(a.NatKey, b.NatKey);
        return r != 0 ? r : string.CompareOrdinal(a.N, b.N);
    }

    /// <summary>A new list: folders first in either direction, ties by name.</summary>
    public static List<FileItem> SortItems(IEnumerable<FileItem> items, string sort = "name", bool desc = false, IReadOnlyDictionary<string, string>? types = null)
    {
        var arr = items.ToArray();
        int sign = desc ? -1 : 1;
        Comparison<FileItem> cmp;
        Func<FileItem, long>? num = sort switch
        {
            "date" => i => i.M, "created" => i => i.C, "deleted" => i => i.Del, "size" => i => i.S,
            "status" => i => Sync(i)?.Rank ?? 9, "match" => i => i.Hit == "content" ? 1 : 0, _ => null,
        };
        Func<FileItem, string>? text = null;
        if (sort == "type")
        {
            var memo = new Dictionary<string, string>();
            text = i =>
            {
                string e = i.D ? "/" : ExtOf(i.N);
                if (!memo.TryGetValue(e, out var v)) memo[e] = v = TypeOf(i, types).ToLowerInvariant();
                return v;
            };
        }
        else if (sort == "location") text = i => (i.Loc ?? "").ToLowerInvariant();
        if (num == null && text == null)
        {
            cmp = (a, b) => a.D != b.D ? (a.D ? -1 : 1) : CompareNames(a, b) * sign;
            Array.Sort(arr, cmp);
            return arr.ToList();
        }
        // Decorated once: asking for the value again in every comparison costs more than the sort.
        var dec = new (FileItem It, long V, string? T)[arr.Length];
        for (int i = 0; i < arr.Length; i++) dec[i] = (arr[i], num?.Invoke(arr[i]) ?? 0, text?.Invoke(arr[i]));
        Array.Sort(dec, (a, b) =>
        {
            if (a.It.D != b.It.D) return a.It.D ? -1 : 1;
            int r = a.T != null ? string.CompareOrdinal(a.T, b.T) : a.V.CompareTo(b.V);
            return r != 0 ? Math.Sign(r) * sign : CompareNames(a.It, b.It);
        });
        return dec.Select(d => d.It).ToList();
    }

    /* ---- groups ---- */
    public static readonly string[] Groups = { "none", "type", "date", "size", "letter" };
    static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
    static long Ms(DateTime local) => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    static long NowMs(long now) => now != 0 ? now : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static (string Label, long From)[] DateBands(long now)
    {
        DateTime d = Local(now).Date, month = new(d.Year, d.Month, 1), week = d.AddDays(-(int)d.DayOfWeek);
        return new[]
        {
            ("In the future", Ms(d.AddDays(1))), ("Today", Ms(d)), ("Yesterday", Ms(d.AddDays(-1))), ("Earlier this week", Ms(week)), ("Last week", Ms(week.AddDays(-7))),
            ("Earlier this month", Ms(month)), ("Last month", Ms(month.AddMonths(-1))), ("Earlier this year", Ms(new DateTime(d.Year, 1, 1))), ("A long time ago", long.MinValue),
        };
    }
    public static int DateGroup(long t, (string Label, long From)[] bands)
    {
        for (int i = 0; i < bands.Length; i++) if (t >= bands[i].From) return i;
        return bands.Length - 1;
    }
    static readonly (string Label, long Under)[] SizeBands =
    {
        ("Empty", 0), ("Tiny (under 16 KB)", 16 * 1024), ("Small (16 KB to 1 MB)", 1048576), ("Medium (1 to 128 MB)", 128L * 1048576),
        ("Large (128 MB to 1 GB)", 1073741824), ("Huge (1 to 4 GB)", 4L * 1073741824), ("Gigantic (over 4 GB)", long.MaxValue),
    };
    public static (int Rank, string Label) SizeGroup(FileItem it)
    {
        if (it.D) return (-1, "Folders");
        if (it.S == 0) return (0, SizeBands[0].Label);
        for (int i = 1; i < SizeBands.Length; i++) if (it.S < SizeBands[i].Under) return (i, SizeBands[i].Label);
        return (SizeBands.Length - 1, SizeBands[^1].Label);
    }
    public static (string Rank, string Label) LetterGroup(FileItem it)
    {
        char ch = it.N.Length > 0 ? it.N[0] : ' ';
        if (ch is >= '0' and <= '9') return ("\u0001", "0–9");
        char up = char.ToUpperInvariant(ch);
        return up != char.ToLowerInvariant(ch) ? (up.ToString(), up.ToString()) : ("\0", "#");
    }

    /// <summary>The whole "what does the list show" step: hide, filter, sort, group. Items with Grp (Home) always group by it.</summary>
    public static Arranged Arrange(IEnumerable<FileItem> items, ArrangeSpec spec)
    {
        long now = NowMs(spec.Now);
        var visible = FilterItems(spec.ShowHidden ? items : items.Where(i => !i.Hidden), spec.Filter, now);
        var sorted = SortItems(visible, spec.Sort, spec.Desc, spec.Types);
        string by = sorted.Count > 0 && sorted[0].Grp != null ? "section" : Array.IndexOf(Groups, spec.Group) >= 0 ? spec.Group : "none";
        if (by == "none") return new(sorted, null);
        var bands = by == "date" ? DateBands(now) : null;
        var buckets = new Dictionary<string, (int N, string T, List<FileItem> Items)>();
        foreach (var it in sorted)
        {
            int rank = 0; string text = "", label;
            switch (by)
            {
                case "section": rank = it.GrpRank; label = it.Grp ?? ""; break;
                case "date": rank = DateGroup(spec.DateField switch { "c" => it.C, "del" => it.Del, _ => it.M }, bands!); label = bands![rank].Label; break;
                case "size": (rank, label) = SizeGroup(it); break;
                case "letter": (text, label) = LetterGroup(it); break;
                default: label = TypeOf(it, spec.Types); rank = it.D ? 0 : 1; text = label.ToLowerInvariant(); break;
            }
            if (!buckets.TryGetValue(label, out var b)) buckets[label] = b = (rank, text, new List<FileItem>());
            b.Items.Add(it);
        }
        var shown = new List<FileItem>(sorted.Count);
        var groups = new List<FileGroup>();
        foreach (var b in buckets.OrderBy(b => b.Value.N).ThenBy(b => b.Value.T, StringComparer.Ordinal))
        {
            groups.Add(new(b.Key, shown.Count, b.Value.Items.Count));
            shown.AddRange(b.Value.Items);
        }
        return new(shown, groups);
    }

    /* ---- filters ---- */
    static readonly Dictionary<string, string> ExtKind = BuildKinds();
    static Dictionary<string, string> BuildKinds()
    {
        var res = new Dictionary<string, string>();
        void Add(string kind, string exts) { foreach (string e in exts.Split(' ')) res[e] = kind; }
        Add("document", ".txt .md .rtf .doc .docx .docm .odt .pdf .xls .xlsx .xlsm .ods .csv .tsv .ppt .pptx .odp .pages .numbers .key .epub .one .xps .log .tex");
        Add("picture", ".png .jpg .jpeg .gif .bmp .webp .heic .heif .tif .tiff .ico .svg .psd .raw .cr2 .nef .dng .avif .jfif");
        Add("video", ".mp4 .mkv .mov .avi .wmv .webm .m4v .mpg .mpeg .flv .3gp .ts");
        Add("music", ".mp3 .wav .flac .aac .m4a .ogg .opus .wma .aiff .mid .midi");
        Add("archive", ".zip .7z .rar .gz .tgz .bz2 .xz .zst .tar .cab .iso");
        Add("program", ".exe .msi .bat .cmd .ps1 .lnk .appx .msix .com .scr .vbs");
        Add("code", ".js .mjs .cjs .ts .tsx .jsx .json .py .cs .c .h .cpp .hpp .java .go .rs .rb .php .html .htm .css .scss .xml .yml .yaml .toml .ini .sh .sql .lua .kt .swift");
        return res;
    }
    public static readonly (string Key, string Label)[] Kinds =
    {
        ("folder", "Folders"), ("document", "Documents"), ("picture", "Pictures"), ("video", "Videos"), ("music", "Music"),
        ("archive", "Archives"), ("program", "Programs"), ("code", "Code"), ("other", "Everything else"),
    };
    public static readonly (string Key, string Label)[] DateFilters = { ("today", "Today"), ("week", "Last 7 days"), ("month", "Last 30 days"), ("year", "Last 12 months"), ("older", "Older than a year") };
    public static readonly (string Key, string Label)[] SizeFilters =
    {
        ("empty", "Empty (0 KB)"), ("tiny", "Tiny (under 16 KB)"), ("small", "Small (16 KB to 1 MB)"), ("medium", "Medium (1 to 128 MB)"),
        ("large", "Large (128 MB to 1 GB)"), ("huge", "Huge (over 1 GB)"),
    };
    public static string KindOf(FileItem it) => it.D ? "folder" : ExtKind.TryGetValue(ExtOf(it.N), out var k) ? k : "other";

    const long DayMs = 86400000;
    /// <summary>Keep what passes every set filter. A size filter drops folders (a folder has no size here), as Explorer's does.</summary>
    public static IEnumerable<FileItem> FilterItems(IEnumerable<FileItem> items, FilesFilter? f, long now = 0)
    {
        if (f is not { Active: true }) return items;
        long t = NowMs(now), year = t - 365 * DayMs;
        var kinds = f.Kind is { Count: > 0 } ? new HashSet<string>(f.Kind) : null;
        long? since = f.Date switch { "today" => Ms(Local(t).Date), "week" => t - 7 * DayMs, "month" => t - 30 * DayMs, "year" => year, _ => null };
        (long Lo, long Hi)? range = f.Size switch
        {
            "empty" => (0, 0), "tiny" => (1, 16 * 1024 - 1), "small" => (16 * 1024, 1048576 - 1), "medium" => (1048576, 128L * 1048576 - 1),
            "large" => (128L * 1048576, 1073741824 - 1), "huge" => (1073741824, long.MaxValue), _ => null,
        };
        return items.Where(it =>
        {
            if (kinds != null && !kinds.Contains(KindOf(it))) return false;
            if (f.Date == "older") { if (it.M >= year) return false; }
            else if (since != null && it.M < since) return false;
            return range == null || (!it.D && it.S >= range.Value.Lo && it.S <= range.Value.Hi);
        });
    }
    /// <summary>"Pictures, Videos · Last 7 days · Large" for the filter bar; "" when nothing is set.</summary>
    public static string FilterWords(FilesFilter? f)
    {
        if (f is not { Active: true }) return "";
        static string Lab((string Key, string Label)[] list, string k) { foreach (var x in list) if (x.Key == k) return x.Label; return k; }
        var res = new List<string>();
        if (f.Kind is { Count: > 0 }) res.Add(string.Join(", ", f.Kind.Select(k => Lab(Kinds, k))));
        if (!string.IsNullOrEmpty(f.Date)) res.Add(Lab(DateFilters, f.Date));
        if (!string.IsNullOrEmpty(f.Size)) { string s = Lab(SizeFilters, f.Size); int i = s.IndexOf(" (", StringComparison.Ordinal); res.Add(i > 0 ? s[..i] : s); }
        return string.Join(" · ", res);
    }

    /// <summary>OneDrive (any cloud files provider) status from the item's attributes; null outside a cloud folder.</summary>
    public static SyncState? Sync(FileItem it)
    {
        const int offline = 0x1000, pinned = 0x80000, unpinned = 0x100000, recallOpen = 0x40000, recallAccess = 0x400000;
        if ((it.A & pinned) != 0) return new("pinned", "Always on this device", 0);
        if ((it.A & (recallAccess | recallOpen | offline | unpinned)) != 0) return new("cloud", "Online only", 2);
        return it.Cloud ? new("local", "On this device", 1) : null;
    }

    /// <summary>Type-ahead: the next item (from `from`, wrapping) whose shown name starts with text; -1 for none.</summary>
    public static int FindTypeAhead(IReadOnlyList<FileItem> shown, string text, int from, Func<FileItem, string>? nameOf = null)
    {
        if (text.Length == 0 || shown.Count == 0) return -1;
        int start = Math.Max(0, from);
        for (int k = 0; k < shown.Count; k++)
        {
            int i = (start + k) % shown.Count;
            if ((nameOf?.Invoke(shown[i]) ?? shown[i].N).StartsWith(text, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }
    public static (int Count, int Files, int Dirs, long Bytes) Summarize(IEnumerable<FileItem> items)
    {
        int files = 0, dirs = 0; long bytes = 0;
        foreach (var it in items) { if (it.D) dirs++; else { files++; bytes += it.S; } }
        return (files + dirs, files, dirs, bytes);
    }
}
