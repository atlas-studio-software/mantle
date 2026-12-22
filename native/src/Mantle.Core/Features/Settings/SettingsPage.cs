using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Mantle.Core.Features.Settings;

/// <summary>
/// Round 3a, App half: what the Mantle Settings island draws, as PURE code (the App only lays it out). From the Product
/// Designer's native spec apps-r3/native/SETTINGS.md (proto/designs b1854f3): the groups and "Other", each row's name
/// (the label before any brackets), its one-line status from features.list, the switch's state, the find filter and the
/// refusal words. Electron's function is lib/features/settings.js (master 6f5735bb), never its look.
/// </summary>
public static class SettingsPage
{
    /// The ink a status line is drawn in (Theme/Levitate.xaml LvBarInk2 / LvBarWarn / LvBarDown).
    public enum Tone { Quiet, Warn, Down }

    /// One row: the feature, its name and status, the switch (on, and locked = shown off and does not move).
    public sealed record Row(string Name, string Label, string Group, string Status, Tone Tone, bool On, bool Locked, IReadOnlyList<string> Chords)
    {
        /// The feature's own settings, drawn under its row (only for the features in <see cref="WithOptions"/>).
        public IReadOnlyList<Opt> Options { get; init; } = Array.Empty<Opt>();
    }

    /// How a setting is drawn: a switch, one button per choice, or a folder with Change and Reset.
    public enum OptKind { Switch, Choice, Folder }

    /// <summary>One setting under its feature's row. <paramref name="Line"/> is the second line: the folder, else the help;
    /// a saved value that cannot be used says so there. <paramref name="Enabled"/> is false while the feature is off.</summary>
    public sealed record Opt(string Feature, string Key, string Label, string Help, OptKind Kind, bool On, string Value, string Line, Tone Tone,
        IReadOnlyList<(string Value, string Label)> Choices, bool CanReset, string ResetTip, bool Enabled)
    {
        /// "screenshot.saveDir": the row id a link asks for, as in Electron's page.
        public string Id => Feature + "." + Key;
        /// Electron's rule for choices that fit beside their name (ui/settings/settings.js optionCtl): at most 3, 30 letters in
        /// all. Longer ones get a taller row, so the help has two lines beside them.
        public bool Tall => Kind == OptKind.Choice && (Choices.Count > 3 || Choices.Sum(c => c.Label.Length) > 30);
    }

    /// One group as drawn: its head and its rows, in the spec's order.
    public sealed record Group(string Name, IReadOnlyList<Row> Rows);

    public const string Other = "Other";
    /// A refused switch's words stay this long (or until the next change).
    public const int RefusedMs = 6000;
    /// features.list answers at once; past this the placeholder rows show.
    public const int LoadingMs = 300;
    public const int Placeholders = 6;

    public const string FindPlaceholder = "Find a setting";
    public const string ListFailed = "Mantle couldn't list its features";
    public const string Refused = "Couldn't switch it";
    public const string OffWords = "Off";
    public const string OnWords = "On";
    public const string RestingWords = "Paused while a game runs";
    public const string OptionRefused = "Couldn't change it";
    public const string ChangeWords = "Change…";
    public const string ResetWords = "Reset";
    public const string StoppedWords = "Stopped. It comes back when Mantle restarts";

    /// The spec's groups (SETTINGS.md "Layout"), in order, with native's feature names in the spec's row order.
    public static readonly IReadOnlyList<(string Group, string[] Features)> Groups = new (string, string[])[]
    {
        ("Bar", new[] { "topbar", "downloads", "helmbadge", "timer", "gcal" }),
        ("Windows and keys", new[] { "switcher", "taskview", "snap", "ontop", "corners", "quicklinks", "clipboard", "search", "run", "emoji", "notes" }),
        ("Screenshots and recording", new[] { "screenshot", "screenrec", "clips" }),
        ("Pop-ups and desktop", new[] { "osd", "toasts", "deskmenu", "widgethide" }),
        ("Games and power", new[] { "gamemode", "powermode", "autopause" }),
    };

    /// The features whose own settings are drawn under their row.
    public static readonly IReadOnlyList<string> WithOptions = new[] { "screenshot", "screenrec", "clips" };

    /// <summary>Not listed: Mantle Settings itself (switching it off from inside would close the island, with only the tray
    /// to bring it back; the tray keeps its switch).</summary>
    public static bool Listed(string name) => name != SettingsFeature.Name;

    /// The group a feature is drawn in; a feature the spec did not place goes under Other.
    public static string GroupOf(string name)
    {
        foreach (var (g, fs) in Groups) if (Array.IndexOf(fs, name) >= 0) return g;
        return Other;
    }

    /// The order inside its group (a feature under Other sorts after the placed ones, by its label).
    static int OrderOf(string name)
    {
        foreach (var (_, fs) in Groups) { int i = Array.IndexOf(fs, name); if (i >= 0) return i; }
        return int.MaxValue;
    }

    /// The row's name: the label before any brackets ("Downloads shelf (bar)" -> "Downloads shelf").
    public static string NameOf(string label)
    {
        int at = label.IndexOf(" (", StringComparison.Ordinal);
        if (at < 0) at = label.IndexOf('(');
        return (at > 0 ? label[..at] : label).Trim();
    }

    /// What is in the label's brackets ("Quick notes (Win+Alt+N)" -> "Win+Alt+N"), or null.
    public static string? Brackets(string label)
    {
        int open = label.IndexOf('(');
        int close = label.LastIndexOf(')');
        if (open < 0 || close <= open + 1) return null;
        var s = label[(open + 1)..close].Trim();
        return s.Length > 0 ? s : null;
    }

    /// <summary>The status line and the switch for one features.list record (SETTINGS.md "Status line"), first match wins:
    /// did not load, stopped at put-back, broken, off, resting, keys not working, not healthy, on.</summary>
    public static Row RowOf(JsonElement f)
    {
        string S(string k) => f.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        bool B(string k, bool d) => f.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && d) : d;
        string name = S("name"), label = S("label");
        if (label.Length == 0) label = name;
        var chords = f.TryGetProperty("chords", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();
        bool enabled = B("enabled", false), loaded = B("loaded", true), stopped = B("stopped", false), ok = B("ok", true), keys = B("keys", true);
        string reason = S("reason"), keysReason = S("keysReason"), resting = S("resting"), broken = S("broken");
        string group = GroupOf(name), shown = NameOf(label);
        var options = OptionsOf(name, f, enabled && loaded && !stopped);
        Row R(string status, Tone tone, bool on, bool locked = false) => new(name, shown, group, status, tone, on, locked, chords) { Options = options };
        if (!loaded) return R(Why("Didn't load", reason), Tone.Warn, false, locked: true);
        if (stopped) return R(StoppedWords, Tone.Warn, false, locked: true);
        if (broken.Length > 0) return R("Stopped after an error: " + broken, Tone.Down, enabled);
        if (!enabled) return R(OffWords, Tone.Quiet, false);
        if (resting.Length > 0) return R(RestingWords, Tone.Quiet, true);
        if (chords.Length > 0 && !keys) return R(Why("On, but its keys aren't working", Or(keysReason, reason)), Tone.Warn, true);
        if (!ok) return R(Why("On, but it isn't working", reason), Tone.Warn, true);
        return R(Cap(Brackets(label)) ?? OnWords, Tone.Quiet, true);
    }

    static IReadOnlyList<Opt> OptionsOf(string feature, JsonElement f, bool enabled)
    {
        if (!WithOptions.Contains(feature) || !f.TryGetProperty("options", out var os) || os.ValueKind != JsonValueKind.Array) return Array.Empty<Opt>();
        return os.EnumerateArray().Select(o => OptOf(feature, o, enabled)).OfType<Opt>().ToArray();
    }

    /// <summary>One option record of features.list (or settings.option's answer) as drawn; null for a kind this page does not draw.</summary>
    public static Opt? OptOf(string feature, JsonElement o, bool enabled)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        string S(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        JsonElement V(string k) => o.TryGetProperty(k, out var v) ? v : default;
        string key = S("key"), help = S("help"), note = S("note"), type = S("type"), dl = S("defaultLabel");
        OptKind kind;
        switch (type)
        {
            case "bool": kind = OptKind.Switch; break;
            case "choice": kind = OptKind.Choice; break;
            case "folder": kind = OptKind.Folder; break;
            default: return null;
        }
        var choices = kind == OptKind.Choice && V("choices") is { ValueKind: JsonValueKind.Array } cs
            ? cs.EnumerateArray().Select(c => (Value: Text(c.GetProperty("value")), Label: Text(c.GetProperty("label")))).ToArray() : Array.Empty<(string Value, string Label)>();
        string Shown(string v) => kind == OptKind.Choice ? choices.Where(c => c.Value == v).Select(c => c.Label).FirstOrDefault() ?? v : v.Length > 0 ? v : Or(dl, "Not set");
        string value = Text(V("value"));
        string line = kind == OptKind.Folder ? Shown(value) : help;
        if (note.Length > 0) line = kind == OptKind.Folder ? Cap(note) + ": " + Shown(value) : Cap(note)!;
        bool canReset = kind != OptKind.Switch && V("isDefault").ValueKind == JsonValueKind.False;
        return new(feature, key, Or(S("label"), key), help, kind, V("value").ValueKind == JsonValueKind.True, value, line, note.Length > 0 ? Tone.Warn : Tone.Quiet,
            choices, canReset, "Back to " + Or(dl, Shown(Text(V("default")))), enabled);
    }

    static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!, JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(), _ => "",
    };

    /// The row with one of its options as it is now (settings.option's answer).
    public static Row With(Row row, Opt opt) => row with { Options = row.Options.Select(o => o.Key == opt.Key ? opt : o).ToArray() };

    /// A refused setting's second line, for 6 s: "Couldn't change it: <words>".
    public static string OptionRefusedLine(string? reason) => Why(OptionRefused, reason ?? "");

    static string Or(string s, string d) => s.Length > 0 ? s : d;

    /// The phrase, then ": <reason>" only when there is one; an empty or blank reason ends the line at the phrase, no colon
    /// (the Product Designer's design check of c701fe35).
    public static string Why(string phrase, string reason) => string.IsNullOrWhiteSpace(reason) ? phrase : phrase + ": " + reason.Trim();

    /// A status line starts with a capital ("top bar" -> "Top bar", the spec's examples).
    static string? Cap(string? s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>features.list's answer as rows, Settings itself left out; a record with no name is skipped.</summary>
    public static IReadOnlyList<Row> Rows(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array) return Array.Empty<Row>();
        var rows = new List<Row>();
        foreach (var f in list.EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.Object) continue;
            var r = RowOf(f);
            if (r.Name.Length == 0 || !Listed(r.Name)) continue;
            rows.Add(r);
        }
        return rows;
    }

    /// <summary>Does a row match the find text? Case-insensitive, on the shown name, the feature's key (its name), its
    /// chords and the names of its settings. Empty text matches everything.</summary>
    public static bool Matches(Row r, string? text)
    {
        var q = (text ?? "").Trim();
        if (q.Length == 0) return true;
        bool Has(string s) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
        return Has(r.Label) || Has(r.Name) || r.Chords.Any(Has) || r.Options.Any(o => Has(o.Label));
    }

    /// <summary>The groups to draw for the find text: the groups in order, then Other; an empty group is left out.</summary>
    public static IReadOnlyList<Group> Build(IEnumerable<Row> rows, string? text)
    {
        var shown = rows.Where(r => Matches(r, text)).ToList();
        var out_ = new List<Group>();
        foreach (var g in Groups.Select(x => x.Group).Append(Other))
        {
            var inG = shown.Where(r => r.Group == g).OrderBy(r => OrderOf(r.Name)).ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ToArray();
            if (inG.Length > 0) out_.Add(new Group(g, inG));
        }
        return out_;
    }

    /// <summary>The feature a link's row id points at: the id itself when it is a feature, else its right-most dotted part that
    /// is one ("corners.delay" -> corners, the calendar's "time.datetime.gcal" -> gcal). Null: none of them.</summary>
    public static string? FeatureOfRow(string? row, IEnumerable<string> names)
    {
        if (string.IsNullOrEmpty(row)) return null;
        var set = new HashSet<string>(names, StringComparer.Ordinal);
        if (set.Contains(row)) return row;
        var parts = row.Split('.');
        for (int i = parts.Length - 1; i >= 0; i--) if (set.Contains(parts[i])) return parts[i];
        return null;
    }

    /// The empty find line.
    public static string NoMatch(string text) => "No setting matches “" + text.Trim() + "”";

    /// A refused switch's status line: "Couldn't switch it: <words>", or the phrase alone with no colon when no reason was given
    /// (the no-colon rule, the Product Designer's check t_420e84; the "no reason was given" tail is gone).
    public static string RefusedLine(string? reason) => Why(Refused, reason ?? "");

    /// <summary>settings.enable's answer: ok, else the refusal's words (a failed call's error counts as a refusal).</summary>
    public static (bool Ok, string? Reason) EnableAnswer(bool callOk, JsonElement result, string? error)
    {
        if (!callOk) return (false, error ?? "Mantle did not answer");
        bool ok = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string? why = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        return (ok, ok ? null : why ?? "the switch did not move");
    }
}
