using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mantle.Core.Features.Settings.Kit;

public enum FindKind { Section, Page, Row, Feature, Option, Shortcut, Windows }

/// <summary>One thing search can find. It goes to <see cref="To"/>, or, when only Windows has it, opens <see cref="Uri"/>.</summary>
public sealed record Find(string Id, FindKind Kind, string Label, string Sub, Place? To, string? Uri = null)
{
    /// Drawn under "Windows Settings", not "In Mantle Settings".
    public bool InWindows => Kind == FindKind.Windows;
    internal string Words { get; set; } = "";
    internal FindKind Rank { get; set; } = Kind;
    internal string Name { get; set; } = "";     // Label, as compared
    internal string Keys { get; set; } = "";     // Words, as compared
    internal int Order { get; init; }
}

/// The results: two groups, each best first, and the order the arrow keys walk (Mantle's, then Windows').
public sealed record Found(IReadOnlyList<Find> Mantle, IReadOnlyList<Find> Windows)
{
    public IEnumerable<Find> All => Mantle.Concat(Windows);
    public bool None => Mantle.Count + Windows.Count == 0;
}

/// <summary>Search over the pages' static rows, Mantle's features, options and shortcuts, and Windows Settings' pages
/// (ui/settings/model.js buildIndex, score, search). A Windows page that Mantle has is one result, not two. Made again
/// when <c>settings.mantle</c> answers.</summary>
public sealed class SettingsSearch
{
    readonly List<Find> _all;

    /// <param name="mantle">What <c>settings.mantle</c> answered; a failed or waiting one = no features in the results.</param>
    /// <param name="windows">[name, ms-settings uri, keywords] each (<c>SettingsTable.Pages</c>).</param>
    public SettingsSearch(SettingsMap map, Reading mantle, IEnumerable<string[]> windows)
    {
        var all = new List<Find>();
        var byId = new Dictionary<string, Find>(StringComparer.Ordinal);
        void Add(string id, FindKind kind, string label, string sub, string? words, Place? to, string? uri = null)
        {
            var f = new Find(id, kind, label, sub, to, uri) { Words = words ?? "", Order = all.Count };
            if (byId.TryAdd(id, f)) all.Add(f);
        }
        foreach (var s in map.Sections)
        {
            Add("section." + s.Id, FindKind.Section, s.Title, s.Down != null ? "Down: " + PlainWords.Of(s.Down) : s.Def.Group switch { SectionGroup.Mantle => "Mantle", SectionGroup.Windows => "Windows", _ => "" }, s.Def.Keywords, new Place(s.Id));
            foreach (var p in s.Pages)
            {
                var at = new Place(s.Id, s.Single ? null : p.Def.Id);
                if (!s.Single) Add($"page.{s.Id}.{p.Def.Id}", FindKind.Page, p.Def.Title, p.Down != null ? "Down: " + PlainWords.Of(p.Down) : s.Title, p.Def.Help, at);
                if (p.Down == null)
                    foreach (var r in p.Def.Rows.Where(r => r.Keywords != null))
                        Add(r.Id, FindKind.Row, r.SearchLabel ?? r.Label, s.Single ? s.Title : s.Title + " › " + p.Def.Title, r.Keywords, at with { Row = r.Id });
            }
        }
        foreach (var f in mantle.List("features"))
        {
            if (f.Text("name") is not { Length: > 0 } name) continue;
            var label = f.Text("label") ?? name;
            Add(FeatureRow(name), FindKind.Feature, label, "Mantle feature", name + " " + string.Join(" ", f.List("chords").Select(c => c.Text(""))), new Place("mantle", null, FeatureRow(name)));
            foreach (var o in f.List("options"))
                if (o.Text("key") is { Length: > 0 } key)
                    Add(OptionRow(name, key), FindKind.Option, o.Text("label") ?? key, label, $"{o.Text("help")} {key} {name}", new Place("mantle", null, OptionRow(name, key)));
        }
        foreach (var s in mantle.List("shortcuts"))
            if (s.Text("keys") is { Length: > 0 } keys)
                Add(ShortcutRow(keys), FindKind.Shortcut, s.Text("what") ?? keys, keys, $"{keys} {s.Text("ownerLabel")} shortcut {keys}", new Place("shortcuts", null, ShortcutRow(keys)));
        foreach (var w in windows)
        {
            var (name, uri, words) = (w[0], w[1], w.Length > 2 ? w[2] : "");
            // the entry that has this page: its row, else its page, else the section
            var mine = map.ClaimOf(uri) is not { } c ? null
                : c.Row != null && byId.TryGetValue(c.Row, out var row) ? row
                : c.Page != null && byId.TryGetValue($"page.{c.Section}.{c.Page}", out var page) ? page
                : byId.GetValueOrDefault("section." + c.Section);
            if (mine != null) mine.Words += $" {name} {words}";
            else Add("windows." + uri, FindKind.Windows, name, "Windows Settings", words, null, uri);
        }
        // "Game Mode" the page and "Game Mode" the switch on it are one result: the row, which marks the switch
        // on that page. The page's words go to the row, and the row ranks as the page did.
        foreach (var f in all) f.Name = Norm(f.Label);
        var rows = new Dictionary<(string, string, string), Find>();
        foreach (var f in all) if (f is { Kind: FindKind.Row, To.Page: { } p }) rows[(f.To.Section, p, f.Name)] = f;
        all.RemoveAll(f =>
        {
            if (f is not { Kind: FindKind.Page, To.Page: { } p } || !rows.TryGetValue((f.To.Section, p, f.Name), out var row)) return false;
            row.Words += " " + f.Words; row.Rank = FindKind.Page;
            return true;
        });
        foreach (var f in all) f.Keys = Norm(f.Words);
        _all = all;
    }

    public static string FeatureRow(string name) => "mantle.feature." + name;
    public static string OptionRow(string name, string key) => "mantle.option." + name + "." + key;
    public static string ShortcutRow(string keys) => "shortcuts." + keys;

    internal IReadOnlyList<Find> Index => _all;

    /// At most <paramref name="most"/> per group.
    public Found For(string query, int most = 12)
    {
        var q = Norm(query);
        if (q.Length == 0) return new(Array.Empty<Find>(), Array.Empty<Find>());
        var hits = _all.Select(f => (Find: f, Score: Score(f.Name, f.Keys, q))).Where(h => h.Score > 0)
            .OrderByDescending(h => h.Score).ThenBy(h => h.Find.Rank).ThenBy(h => h.Find.Name.Length).ThenBy(h => h.Find.Order).Select(h => h.Find).ToArray();
        return new(hits.Where(f => !f.InWindows).Take(most).ToArray(), hits.Where(f => f.InWindows).Take(most).ToArray());
    }

    /// The part of a result's name that was typed, which is drawn marked. Null when it was found by its other words.
    public static (int At, int Length)? Marked(string label, string? query)
    {
        var q = (query ?? "").Trim();
        int at = q.Length == 0 ? -1 : label.IndexOf(q, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : (at, q.Length);
    }

    internal static string Norm(string? s)
    {
        var b = new StringBuilder();
        foreach (var c in (s ?? "").ToLowerInvariant())
        {
            if (!char.IsWhiteSpace(c) && !"&+,/()[]-–—.:;'\"!?_|".Contains(c)) b.Append(c);
            else if (b.Length > 0 && b[^1] != ' ') b.Append(' ');
        }
        return b.ToString().TrimEnd();
    }

    /// 1000 the name; 900 it starts so; 700 its words start so, in order; 650 in any order; 600 inside it; 560 a whole keyword; 500 keywords start so; else <see cref="Fuzzy"/>.
    internal static int Score(string name, string keys, string q)
    {
        if (q.Length == 0) return 0;
        if (name == q) return 1000;
        if (name.StartsWith(q, StringComparison.Ordinal)) return 900;
        var words = q.Split(' ');
        if (Starts(words, name.Split(' '), true)) return 700;
        if (Starts(words, name.Split(' '), false)) return 650;
        if (name.Contains(q, StringComparison.Ordinal)) return 600;
        if ((" " + keys + " ").Contains(" " + q + " ", StringComparison.Ordinal)) return 560;
        if (keys.Length > 0 && Starts(words, keys.Split(' '), false)) return 500;
        return Fuzzy(q, name);
    }

    static bool Starts(string[] q, string[] words, bool ordered)
    {
        var from = 0; var used = new HashSet<int>();
        foreach (var w in q)
        {
            var hit = -1;
            for (var j = ordered ? from : 0; j < words.Length && hit < 0; j++)
                if ((ordered || !used.Contains(j)) && words[j].StartsWith(w, StringComparison.Ordinal)) hit = j;
            if (hit < 0) return false;
            used.Add(hit); from = hit + 1;
        }
        return true;
    }

    /// The letters in order from a word's start with few skipped ("nghtlt" finds "night light"): 150 to 300, more for tight runs and an early start; 0 if not.
    internal static int Fuzzy(string q, string s)
    {
        q = q.Replace(" ", "");
        if (q.Length < 2) return 0;
        var best = 0;
        for (var st = 0; st < s.Length; st++)
        {
            if (s[st] != q[0] || (st > 0 && s[st - 1] != ' ')) continue;
            int at = st, gaps = 0, runs = 0, i = 1;
            for (; i < q.Length; i++)
            {
                var k = s.IndexOf(q[i], at + 1);
                if (k < 0) break;
                if (k != at + 1) { gaps += k - at - 1; runs++; }
                at = k;
            }
            if (i == q.Length && gaps <= Math.Max(3, q.Length)) best = Math.Max(best, Math.Max(150, 300 - gaps * 6 - runs * 10 - st * 4));
        }
        return best;
    }
}
