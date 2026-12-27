using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TopBar;

namespace Mantle.Core.Features.Layouts;

/// <summary>What a save left out, and why.</summary>
public sealed class LayoutLeft
{
    public int Minimized, OffScreen, Test, Extra;
    public List<string> Elevated { get; } = new();
}

/// <summary>Where a saved window goes now.</summary>
public sealed record LayoutTarget(LayoutMonitor Mon, string How, string State, LayoutRect Frame);

/// <summary>The window found for a saved one (null = not open), how sure the app is (3 app id, 2 path, 1 file name).</summary>
public sealed record LayoutPair(LayoutWindow? Window, int Tier, double Score);

/// <summary>How a missing app is started: <c>exe</c>, <c>aumid</c> or <c>none</c> with its reason.</summary>
public sealed record LayoutStart(string How, string Exe = "", IReadOnlyList<string>? Args = null, string Aumid = "", string? FallbackExe = null, string Kind = "", string Why = "");

/// <summary>What became of one saved window: placed | already | opened | notfound | refused | failed | wouldPlace | wouldOpen.</summary>
public sealed class LayoutResult(string app)
{
    public string App { get; } = app;
    public string? Kind;
    public string? Why, Note;
}

/// <summary>The counts of a restore ("already" counts as placed).</summary>
public sealed record LayoutCounts(int Placed, int Opened, int NotFound, int Refused, int Failed, int WouldPlace, int WouldOpen)
{
    public JsonObject ToJson() => new() { ["placed"] = Placed, ["opened"] = Opened, ["notfound"] = NotFound, ["refused"] = Refused,
        ["failed"] = Failed, ["wouldPlace"] = WouldPlace, ["wouldOpen"] = WouldOpen };
}

public sealed record LayoutSummary(string Text, IReadOnlyList<string> Lines, LayoutCounts Counts);

/// <summary>
/// WINDOW LAYOUTS, the rules (lib/features/_layouts-core.js): names, hashed title words, the arithmetic between monitors,
/// what a save keeps, which open window is which saved one, whether a missing app may be started, the words of the result,
/// and what a layouts file may hold. No Windows call and no file in here.
/// </summary>
public static class LayoutsCore
{
    public const int NameMax = 40, MaxLayouts = 24, MaxEntries = 40, ExeMax = 520;
    const double MinW = 120, MinH = 60;   // physical px: the smallest window a layout puts back

    // hosts many different apps run in: the file name alone does not say which app it is
    static readonly HashSet<string> Hosts = new(StringComparer.Ordinal) {
        "electron.exe", "java.exe", "javaw.exe", "python.exe", "pythonw.exe", "node.exe", "rundll32.exe", "dllhost.exe", "mmc.exe",
        "wscript.exe", "cscript.exe", "msedgewebview2.exe", "applicationframehost.exe", "svchost.exe", "conhost.exe", "openconsole.exe",
    };

    static string Lower(string? s) => (s ?? "").ToLowerInvariant();
    static string Base(string? exe) => Lower(exe)[((exe ?? "").LastIndexOfAny(['\\', '/']) + 1)..];
    static double Round(double v) => Math.Floor(v + 0.5);   // JavaScript's Math.round
    static double R2(double v) => Round(v * 100) / 100;
    static string S(int n) => n == 1 ? "" : "s";

    // ---- what may be started ----------------------------------------------------------------------
    // layouts.json is a file on disk: hand-edited, copied from another PC or written by something else. A program is
    // started only from an absolute path on a drive letter, ending in .exe, with no ".." step; never a UNC or device path
    // (even asking whether one exists signs in to that host with the user's account).

    /// Why this path is never started, or null when it may be.
    public static string? ExeRefusal(string? p)
    {
        string s = p ?? "";
        if (s.Length == 0) return "no program is named";
        if (s.Length > ExeMax) return "its program path is too long to be real";
        bool drive = s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] is '\\' or '/' && s.IndexOf(':', 2) == -1;
        for (int i = 2; drive && i < s.Length; i++) if (s[i] < 0x20 || "\"<>|?*".Contains(s[i], StringComparison.Ordinal)) drive = false;
        if (!drive) return "its program is not a path on this PC's own drives";
        foreach (var part in s[3..].Split('\\', '/')) if (part is "." or "..") return "its program path steps out of its folder (..)";
        if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "what it names is not a program (.exe)";
        return null;
    }

    /// An app id, never a path: 1 to 128 characters, no slash, backslash, colon or control character.
    public static bool AumidOk(string? a) => a is { Length: > 0 and <= 128 } && !a.Any(c => c < 0x20 || c is '\\' or '/' or ':');

    // ---- names ------------------------------------------------------------------------------------
    public static (string? Name, string? Reason) CleanName(string? raw)
    {
        var b = new StringBuilder();
        bool gap = false;
        foreach (char c in raw ?? "") {
            if (c < 0x20 || c == 0x7f || c == 0xfeff || char.IsWhiteSpace(c)) { gap = true; continue; }
            if (gap && b.Length > 0) b.Append(' ');
            gap = false;
            b.Append(c);
        }
        string s = b.ToString();
        if (s.Length == 0) return (null, "a layout needs a name (for example Work or Code)");
        if (s.Length > NameMax) return (null, $"a layout name can be at most {NameMax} characters");
        return (s, null);
    }

    public static SavedLayout? Find(IEnumerable<SavedLayout>? list, string? name)
    {
        string k = Lower((name ?? "").Trim());
        return list?.FirstOrDefault(l => Lower(l.Name) == k);
    }

    /// The name the top bar shows for the app, "Quartz" for the browser.
    public static string AppNameOf(LayoutWindow w, QuartzExe? quartz = null)
    {
        if ((quartz ?? QuartzExe.Default).Is(w.Exe)) return "Quartz";
        string n = TopBarModel.AppName(new JsonObject { ["exe"] = w.Exe, ["desc"] = w.Desc, ["product"] = w.Product });
        return n.Length > 0 && n != "Window" ? n : w.Name.Length > 0 ? w.Name : "An app";
    }

    // ---- title words ------------------------------------------------------------------------------
    /// <summary>A title's words, up to 16, each only as the first 8 hex digits of its SHA-1. Not a security boundary (a
    /// dictionary would undo one word): it keeps titles out of plain sight in the file, and matching needs no more.</summary>
    public static IReadOnlyList<string> TitleTokens(string? title)
    {
        if (string.IsNullOrEmpty(title)) return [];
        string s = title.ToLowerInvariant();
        try { s = s.Normalize(NormalizationForm.FormKC); } catch (ArgumentException) { /* half a surrogate pair: taken as it is */ }
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var word = new StringBuilder();
        void End()
        {
            string w = word.ToString();
            word.Clear();
            if (w.Length < 2 || w.All(char.IsAsciiDigit) || found.Count >= 16 || !seen.Add(w)) return;
            string h = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(w)))[..8];
            if (!found.Contains(h)) found.Add(h);
        }
        foreach (Rune r in s.EnumerateRunes()) {
            var c = Rune.GetUnicodeCategory(r);
            if (r != Rune.ReplacementChar && c is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber)
                word.Append(r.ToString());
            else if (word.Length > 0) End();
            if (found.Count >= 16) return found;
        }
        if (word.Length > 0) End();
        return found;
    }

    /// How alike two titles are, 0 to 1 (twice the shared words over all of them).
    public static double TitleScore(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        var A = a as HashSet<string> ?? new HashSet<string>(a, StringComparer.Ordinal);
        var B = b as HashSet<string> ?? new HashSet<string>(b, StringComparer.Ordinal);
        if (A.Count == 0 || B.Count == 0) return 0;
        int n = A.Count(B.Contains);
        return 2.0 * n / (A.Count + B.Count);
    }

    // ---- rectangles -------------------------------------------------------------------------------
    static double Scale(LayoutMonitor m) => (m.Dpi > 0 ? m.Dpi : 96) / 96;

    /// A window's frame as DIPs from its monitor's work area.
    public static LayoutRect RelRect(LayoutRect f, LayoutMonitor mon)
    {
        double s = Scale(mon);
        return new LayoutRect(R2((f.X - mon.Work.X) / s), R2((f.Y - mon.Work.Y) / s), R2(f.W / s), R2(f.H / s));
    }

    public static LayoutSize WorkDip(LayoutMonitor mon) => new(R2(mon.Work.W / Scale(mon)), R2(mon.Work.H / Scale(mon)));

    public static LayoutRect FitInto(LayoutRect r, LayoutRect wk)
    {
        double w = Math.Max(Math.Min(r.W, wk.W), Math.Min(MinW, wk.W)), h = Math.Max(Math.Min(r.H, wk.H), Math.Min(MinH, wk.H));
        return new LayoutRect(Math.Min(Math.Max(r.X, wk.X), wk.X + wk.W - w), Math.Min(Math.Max(r.Y, wk.Y), wk.Y + wk.H - h), w, h);
    }

    /// <summary>Back to physical pixels on a monitor. The same work size: the same offsets. Another size: the same FRACTIONS of
    /// the work area, so halves stay halves. Edges are rounded, not sizes, so two windows that shared an edge still do.</summary>
    public static LayoutRect AbsRect(LayoutRect rel, LayoutSize? savedWork, LayoutMonitor mon)
    {
        double s = Scale(mon);
        var cur = WorkDip(mon);
        double fx = 1, fy = 1;
        if (savedWork is { } sw && !(Math.Abs(sw.W - cur.W) <= 1 && Math.Abs(sw.H - cur.H) <= 1)) {
            if (sw.W > 0) fx = cur.W / sw.W;
            if (sw.H > 0) fy = cur.H / sw.H;
        }
        double l = mon.Work.X + Round(rel.X * fx * s), t = mon.Work.Y + Round(rel.Y * fy * s);
        double r = mon.Work.X + Round((rel.X + rel.W) * fx * s), b = mon.Work.Y + Round((rel.Y + rel.H) * fy * s);
        return FitInto(new LayoutRect(l, t, Math.Max(1, r - l), Math.Max(1, b - t)), mon.Work);
    }

    static double Overlap(LayoutRect a, LayoutRect b)
    {
        double w = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X), h = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }

    // ---- monitors ---------------------------------------------------------------------------------
    public static SavedMonitor MonKey(LayoutMonitor m) => new(m.Device, m.Primary, m.Bounds.W, m.Bounds.H, m.Bounds.X, m.Bounds.Y, m.Dpi);

    /// <summary>The monitor a saved window goes to: the same name and size, else the same place and size (Windows can swap names after a
    /// replug), else the same name, else the primary if it was on the primary, else one at the same place, else the primary.</summary>
    public static (LayoutMonitor? Mon, string How) PickMonitor(SavedMonitor? saved, IReadOnlyList<LayoutMonitor> list)
    {
        var primary = list.FirstOrDefault(m => m.Primary) ?? list.FirstOrDefault();
        if (saved == null) return (primary, "primary");
        bool Dev(LayoutMonitor m) => saved.Device.Length > 0 && Lower(m.Device) == Lower(saved.Device);
        bool Size(LayoutMonitor m) => m.Bounds.W == saved.W && m.Bounds.H == saved.H;
        bool Place(LayoutMonitor m) => m.Bounds.X == saved.X && m.Bounds.Y == saved.Y;
        if (list.FirstOrDefault(m => Dev(m) && Size(m)) is { } same) return (same, "same");
        if (list.FirstOrDefault(m => Place(m) && Size(m)) is { } bounds) return (bounds, "bounds");
        if (list.FirstOrDefault(Dev) is { } device) return (device, "device");
        if (saved.Primary && primary != null) return (primary, "primary");
        if (list.FirstOrDefault(Place) is { } place) return (place, "place");
        return (primary, "fallback");
    }

    public static LayoutTarget? TargetOf(LayoutEntry e, IReadOnlyList<LayoutMonitor> monitors)
    {
        var (mon, how) = PickMonitor(e.Mon, monitors);
        return mon == null ? null : new LayoutTarget(mon, how, e.State == "max" ? "max" : "normal", AbsRect(e.Rect, e.Work, mon));
    }

    // ---- save -------------------------------------------------------------------------------------
    /// <summary>The windows on screen as saved entries, and what was left out. <paramref name="test"/>: only the test's own
    /// fixture windows (<c>ours</c>), never a real one.</summary>
    public static (IReadOnlyList<LayoutEntry> Entries, LayoutLeft Left) Snapshot(LayoutScreen screen, bool test, QuartzExe? quartz = null)
    {
        var entries = new List<LayoutEntry>();
        var left = new LayoutLeft();
        foreach (var w in screen.Windows) {
            if (w.Frame is not { } frame) continue;
            if (test && !w.Ours) { left.Test++; continue; }
            if (w.State == "min") { left.Minimized++; continue; }
            string app = AppNameOf(w, quartz);
            if (w.Elevated) { left.Elevated.Add(app); continue; }
            bool max = w.State == "max";
            var probes = max && w.Normal is { } nr ? new[] { frame, nr } : new[] { frame };
            var mon = screen.Monitors.FirstOrDefault(m => m.Id == w.Monitor);
            if (mon == null || !probes.Any(p => Overlap(p, mon.Bounds) > 0)) {
                double best = 0;
                mon = null;
                foreach (var p in probes) {
                    foreach (var m in screen.Monitors) { double a = Overlap(p, m.Bounds); if (a > best) { best = a; mon = m; } }
                    if (mon != null) break;
                }
            }
            if (mon == null) { left.OffScreen++; continue; }
            if (entries.Count >= MaxEntries) { left.Extra++; continue; }
            entries.Add(new LayoutEntry(app, w.Exe, w.Aumid.Length > 0 ? w.Aumid : null, TitleTokens(w.Title), max ? "max" : "normal", w.Arranged,
                MonKey(mon), WorkDip(mon), RelRect(max ? w.Normal ?? mon.Work : frame, mon)));
        }
        return (entries, left);
    }

    public static IReadOnlyList<string> LeftWords(LayoutLeft left)
    {
        var o = new List<string>();
        if (left.Minimized > 0) o.Add($"{left.Minimized} minimised window{S(left.Minimized)} left out");
        if (left.OffScreen > 0) o.Add($"{left.OffScreen} window{S(left.OffScreen)} off every screen left out");
        foreach (var a in left.Elevated) o.Add($"{a} left out: it runs as administrator, so Mantle cannot move it");
        if (left.Extra > 0) o.Add($"{left.Extra} more window{S(left.Extra)} left out (a layout keeps {MaxEntries})");
        if (left.Test > 0) o.Add($"{left.Test} real window{S(left.Test)} left out (test run: fixtures only)");
        return o;
    }

    // ---- which window is which --------------------------------------------------------------------
    /// 3 the same app id, 2 the same program, 1 the same file name elsewhere (an update moved it; never a host such as
    /// electron.exe), 0 not this app. Two app ids that differ are never the same app, whatever the program.
    public static int TierOf(string? aumidA, string? exeA, string? aumidB, string? exeB, QuartzExe? quartz = null)
    {
        string ea = Lower(aumidA), wa = Lower(aumidB);
        if (ea.Length > 0 && wa.Length > 0) return ea == wa ? 3 : 0;
        string ep = Lower(exeA), wp = Lower(exeB);
        if (ep.Length == 0 || wp.Length == 0) return 0;
        if (ep == wp) return 2;
        var q = quartz ?? QuartzExe.Default;
        if (q.Is(ep) && q.Is(wp)) return 2;
        return Base(ep) == Base(wp) && !Hosts.Contains(Base(ep)) ? 1 : 0;
    }

    public static int TierOf(LayoutEntry e, LayoutWindow w, QuartzExe? quartz = null) => TierOf(e.Aumid, e.Exe, w.Aumid, w.Exe, quartz);

    /// <summary>A window for each saved one, each window used once: the surest app first, then the likest title, then the window
    /// already nearest its spot, then the order.</summary>
    public static IReadOnlyList<LayoutPair> Match(IReadOnlyList<LayoutEntry> entries, IReadOnlyList<LayoutWindow> windows,
        IReadOnlyList<LayoutTarget?>? targets = null, QuartzExe? quartz = null)
    {
        var pairs = new List<(int I, int J, int Tier, double Score, double Dist)>();
        var words = new HashSet<string>?[windows.Count];
        for (int i = 0; i < entries.Count; i++) {
            var et = new HashSet<string>(entries[i].Tokens, StringComparer.Ordinal);
            for (int j = 0; j < windows.Count; j++) {
                int tier = TierOf(entries[i], windows[j], quartz);
                if (tier == 0) continue;
                double score = et.Count > 0 ? TitleScore(et, words[j] ??= new HashSet<string>(TitleTokens(windows[j].Title), StringComparer.Ordinal)) : 0;
                double dist = 0;
                if (targets != null && i < targets.Count && targets[i]?.Frame is { } a && windows[j].Frame is { } b)
                    dist = Math.Sqrt(Math.Pow(a.X + a.W / 2 - b.X - b.W / 2, 2) + Math.Pow(a.Y + a.H / 2 - b.Y - b.H / 2, 2));
                pairs.Add((i, j, tier, score, dist));
            }
        }
        pairs.Sort((a, b) => {
            int c = b.Tier.CompareTo(a.Tier);
            if (c == 0) c = b.Score.CompareTo(a.Score);
            if (c == 0) c = a.Dist.CompareTo(b.Dist);
            if (c == 0) c = a.I.CompareTo(b.I);
            return c != 0 ? c : a.J.CompareTo(b.J);
        });
        var o = new LayoutPair[entries.Count];
        Array.Fill(o, new LayoutPair(null, 0, 0));
        var used = new bool[windows.Count];
        foreach (var p in pairs) {
            if (o[p.I].Window != null || used[p.J]) continue;
            used[p.J] = true;
            o[p.I] = new LayoutPair(windows[p.J], p.Tier, R2(p.Score));
        }
        return o;
    }

    // ---- starting what is missing -----------------------------------------------------------------
    /// How a missing app is started, only when the start is known to be the right app; otherwise "none" and the sentence.
    public static LayoutStart StartPlan(LayoutEntry e, Func<string, bool> exists, QuartzExe? quartz = null)
    {
        var q = quartz ?? QuartzExe.Default;
        if (q.Is(e.Exe)) {
            string bx = q.ToStart(exists);
            return exists(bx) ? new LayoutStart("exe", bx, [q.Dir]) : new LayoutStart("none", Kind: "missing", Why: $"{e.App} isn't installed any more (it is not in its folder)");
        }
        string? bad = e.Exe.Length > 0 ? ExeRefusal(e.Exe) : null;
        bool host = Hosts.Contains(Base(e.Exe));
        if (AumidOk(e.Aumid))
            return new LayoutStart("aumid", e.Exe, Aumid: e.Aumid!, FallbackExe: e.Exe.Length > 0 && bad == null && !host && exists(e.Exe) ? e.Exe : null);
        if (e.Exe.Length == 0)
            return !string.IsNullOrEmpty(e.Aumid) ? new LayoutStart("none", Kind: "unsafe", Why: $"{e.App} isn't open, and the saved layout doesn't name a real app, so Mantle won't start it")
                : new LayoutStart("none", Kind: "unknown", Why: $"{e.App} isn't open, and the layout does not say which program it is");
        if (bad != null) return new LayoutStart("none", Kind: "unsafe", Why: $"{e.App} isn't open, and Mantle will not start it from this layout: {bad}");
        if (host) return new LayoutStart("none", Kind: "host", Why: $"{e.App} isn't open, and Mantle can't start it on its own: open it, then choose the layout again");
        if (!exists(e.Exe)) return new LayoutStart("none", Kind: "missing", Why: $"{e.App} isn't installed any more");
        return new LayoutStart("exe", e.Exe, []);
    }

    // ---- the result in words ----------------------------------------------------------------------
    /// "Work: 3 placed, 1 opened, 1 not found", and one line for each window that did not go where it was saved.
    public static LayoutSummary Summarize(string name, IReadOnlyList<LayoutResult> results, bool dryRun = false)
    {
        int N(string k) => results.Count(r => r.Kind == k);
        var c = new LayoutCounts(N("placed") + N("already"), N("opened"), N("notfound"), N("refused"), N("failed"), N("wouldPlace"), N("wouldOpen"));
        var lines = new List<string>();
        foreach (var r in results) {
            if (r.Kind is "placed" or "already" or "opened" or "wouldPlace" or "wouldOpen") { if (!string.IsNullOrEmpty(r.Note)) lines.Add($"{r.App}: {r.Note}"); }
            else lines.Add(string.IsNullOrEmpty(r.Why) ? $"{r.App}: no reason came back" : r.Why);
        }
        var parts = new List<string>();
        if (dryRun && c.WouldPlace > 0) parts.Add($"would place {c.WouldPlace}");
        if (dryRun && c.WouldOpen > 0) parts.Add($"would open {c.WouldOpen}");
        if (c.Placed > 0) parts.Add($"{c.Placed} placed");
        if (c.Opened > 0) parts.Add($"{c.Opened} opened");
        if (c.NotFound > 0) parts.Add($"{c.NotFound} not found");
        if (c.Refused + c.Failed > 0) parts.Add($"{c.Refused + c.Failed} couldn’t be moved");
        int total = results.Count;
        string text = total == 0 ? $"{name}: this layout has no windows"
            : !dryRun && N("already") == total ? $"{name}: all {total} window{(total == 1 ? " is" : "s are")} already in place"
            : $"{name}{(dryRun ? " (dry run)" : "")}: {string.Join(", ", parts)}";
        return new LayoutSummary(text, lines, c);
    }

    // ---- the stored file --------------------------------------------------------------------------
    // Checked, never trusted: a file can carry 900,000 title words in one window, or text where numbers go.

    static double? In(JsonElement o, string k, double lo, double hi) => LayoutJson.Num(o, k) is { } v && v >= lo && v <= hi ? v : null;
    static bool Hex8(string s) => s.Length == 8 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    public static LayoutEntry? CleanEntry(JsonElement e)
    {
        if (LayoutJson.Get(e, "rect") is not { ValueKind: JsonValueKind.Object } r) return null;
        if (In(r, "x", -1e5, 1e5) is not { } x || In(r, "y", -1e5, 1e5) is not { } y || In(r, "w", 0.01, 1e5) is not { } w || In(r, "h", 0.01, 1e5) is not { } h) return null;
        string exe = LayoutJson.Text(e, "exe") is { Length: <= ExeMax } x1 ? x1 : "";
        string? aumid = LayoutJson.Text(e, "aumid") is { } a && AumidOk(a) ? a : null;
        if (exe.Length == 0 && aumid == null) return null;
        var t = new List<string>();
        int seen = 0;
        foreach (var k in LayoutJson.Items(e, "t")) {
            if (seen++ >= 64 || t.Count >= 16) break;
            if (k.ValueKind == JsonValueKind.String && k.GetString() is { } s && Hex8(s) && !t.Contains(s)) t.Add(s);
        }
        SavedMonitor? mon = LayoutJson.Get(e, "mon") is { ValueKind: JsonValueKind.Object } m
            ? new SavedMonitor(Cut(LayoutJson.Text(m, "device") ?? "", 64), LayoutJson.Is(m, "primary"), In(m, "w", 1, 1e5), In(m, "h", 1, 1e5),
                In(m, "x", -1e6, 1e6), In(m, "y", -1e6, 1e6), In(m, "dpi", 24, 1920) ?? 96) : null;
        LayoutSize? work = LayoutJson.Get(e, "work") is { ValueKind: JsonValueKind.Object } k1 && In(k1, "w", 1, 1e5) is { } ww && In(k1, "h", 1, 1e5) is { } wh ? new LayoutSize(ww, wh) : null;
        string app = Cut(new string((LayoutJson.Text(e, "app") ?? "").Select(c => c < 0x20 || c == 0x7f ? ' ' : c).ToArray()).Trim(), 64);
        return new LayoutEntry(app.Length > 0 ? app : "An app", exe, aumid, t, LayoutJson.Text(e, "state") == "max" ? "max" : "normal",
            LayoutJson.Is(e, "snapped"), mon, work, new LayoutRect(x, y, w, h));
    }

    /// The layouts a file may give, and how many layouts and windows in it could not be used.
    public static (List<SavedLayout> List, int BadLayouts, int BadEntries) Sanitize(JsonElement? list)
    {
        var o = new List<SavedLayout>();
        int bl = 0, be = 0;
        if (list is not { ValueKind: JsonValueKind.Array } arr)
            return (o, list is null || list.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? 0 : 1, 0);
        foreach (var l in arr.EnumerateArray()) {
            string? name = null;
            if (o.Count < MaxLayouts && LayoutJson.Text(l, "name") is { } raw && LayoutJson.Get(l, "entries") is { ValueKind: JsonValueKind.Array }) name = CleanName(raw).Name;
            if (name == null || Find(o, name) != null) { bl++; continue; }
            var entries = new List<LayoutEntry>();
            foreach (var e in LayoutJson.Items(l, "entries")) {
                if (entries.Count < MaxEntries && CleanEntry(e) is { } ok) entries.Add(ok); else be++;
            }
            o.Add(new SavedLayout(name, LayoutJson.Text(l, "savedAt") is { Length: <= 40 } at ? at : null, entries));
        }
        return (o, bl, be);
    }

    public static LayoutBrief Brief(SavedLayout l) =>
        new(l.Name, l.Entries.Count, l.Entries.Select(e => e.App).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).Take(6).ToList(), l.SavedAt);

    /// <summary>Lines for the log: a leading app name becomes "an app" (no app name is ever logged). Only a LEADING name, so an
    /// app called "fixture" cannot turn a sentence into nonsense.</summary>
    public static IReadOnlyList<string> Unnamed(IEnumerable<string> lines, IEnumerable<string?> names)
    {
        var ns = names.Where(n => n is { Length: > 1 }).Distinct(StringComparer.Ordinal).OrderByDescending(n => n!.Length).ToList();
        return lines.Select(l => ns.FirstOrDefault(n => l.StartsWith(n!, StringComparison.Ordinal)) is { } n ? "an app" + l[n.Length..] : l).ToList();
    }
}
