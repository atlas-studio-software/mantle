using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Tests.Features.Wallpapers;
using Mantle.UiTests.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The names, second lines, choices and buttons of the pages are Electron's own, word for word: each is looked up in the source
/// of its section (ui/settings/sections). What is worded otherwise on purpose is in <see cref="Ours"/>, a line each.
public class SettingsWordsTests
{
    /// The words (or "row id what") that Electron's section does not have, and why.
    static readonly Dictionary<string, string> Ours = new(StringComparer.Ordinal)
    {
        // a list Electron draws without a name has one here, for a screen reader
        ["Devices found"] = "names the list", ["What will be removed"] = "names the list", ["Each app's own level and devices"] = "names the list",
        ["Mantle's display pop-up (Win+P)"] = "a row of this Mantle only", ["Win+P shows Mantle's choices: this screen, the same on both, one wide desktop or the second screen. Off, it shows Windows' own"] = "a row of this Mantle only",
        ["devices.cameras.list label"] = "Electron's list has no name",
        [@"A shared printer (\server\printer) or a network printer's address (192.0.2.40)"] = Address, ["devices.printers.add help"] = Address,
        ["Advanced"] = "Windows' word for the choice, from the helper (sidecar/DevPair.cs)",
        ["power.gamemode help"] = "here it says how game mode is, and turns it on",
        ["system.display.keep kind"] = Keep, ["system.display.keep.yes row"] = Keep, ["system.display.keep.no row"] = Keep,
        ["system.display.gpu.scheduling admin"] = "Windows always asks for this one; Electron says so only once it does",
        // Electron adds the sentence later, when the PC says it will ask (SoundPageTests holds the same rule here)
        ["system.sound.props.name admin"] = Later, ["system.sound.props.enhancements admin"] = Later, ["system.sound.props.exclusive admin"] = Later, ["system.sound.props.exclusivePriority admin"] = Later,
        ["network.wifi.props.none row"] = "the page's first row says it (network.wifi.props)",
        ["network.wifi.known.security row"] = "a row for each known network: network.wifi.known.<name>.security",
        // drawn only while a network, a code or a cleanup is being asked about
        ["network.wifi.join row"] = Asked + "WifiPageTests", ["network.wifi.join.auto row"] = Asked + "WifiPageTests", ["network.wifi.join.cancel row"] = Asked + "WifiPageTests",
        ["network.wifi.join.go row"] = Asked + "WifiPageTests", ["network.wifi.join.password row"] = Asked + "WifiPageTests",
        ["devices.bluetooth.pin row"] = Asked + "BluetoothPageTests", ["devices.bluetooth.pin.yes row"] = Asked + "BluetoothPageTests", ["devices.bluetooth.pin.no row"] = Asked + "BluetoothPageTests",
        ["system.storage.sense.cloud.none row"] = Asked + "StoragePageTests",
        ["time.datetime.clock row"] = "a row for each of the two clocks: time.datetime.clock1 and clock2",
        ["time.datetime.gcal help"] = "said only while the calendar part runs: CalendarGroupTests", ["time.datetime.gcal.cal.none row"] = "drawn only for an account without calendars: CalendarGroupTests",
        ["Mantle's emoji panel (Win+.)"] = "a row of this Mantle only", ["Win+. shows Mantle's emoji. Off, it shows Windows' own"] = "a row of this Mantle only",
        ["5 minutes"] = "Electron puts the s on at run time (accessibility.js: secs)",
        ["Close after picking"] = "a row of this Mantle only", ["The panel closes when you pick an emoji. Off, it stays open so you can pick more"] = "a row of this Mantle only",
    };
    /// Lines put together from the PC's own numbers, longer than <see cref="Has"/> follows; another test holds each.
    static bool Counted(string row) => row == "power.gamemode"        // whether it is on now: PowerGameModeTests
        || row is "time.datetime.autoTime" or "time.datetime.zone" or "time.datetime.sync"   // the service, the offset, the server: TimePagesTests
        || row.StartsWith("system.storage.drive.") || row.StartsWith("system.storage.temp.");   // StoragePageTests
    const string Address = "the example is an address set aside for examples", Keep = "one row with both buttons and the time left", Later = "said from the start when it can be known", Asked = "drawn when it is asked for: ";

    /// The words are in <paramref name="js"/>, or put together there (at run time) from at most three pieces of it, numbers,
    /// and what the made-up PC says of itself: "Turn my screen off after (on battery)", "Default (Speakers)", "15 minutes".
    static bool Has(string js, string json, string words)
    {
        if (js.Contains(words) || json.Contains(words)) return true;
        int pieces = 0;
        foreach (string part in Regex.Split(words, @"[\d%×]+"))
        {
            var w = part.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim('(', ')', ':', ',', '·')).Where(x => x.Length > 0).ToArray();
            for (int at = 0; at < w.Length;)
            {
                int n = w.Length - at;
                while (n > 0 && !Run(string.Join(" ", w[at..(at + n)]))) n--;
                if (n == 0) return false;
                at += n; pieces++;
            }
        }
        return pieces <= 3;
        // whole words only, so a stray letter is no piece
        bool Run(string s) => Regex.IsMatch(js, @"(?<!\w)" + Regex.Escape(s) + @"(?!\w)") || Regex.IsMatch(json.Replace("(", "").Replace(")", ""), @"(?<!\w)" + Regex.Escape(s) + @"(?!\w)");
    }

    static string Plain(string s) => Regex.Replace(s.Replace("\\'", "'").Replace("\\\"", "\"").Replace("\\\\", "\\").Replace('\u2019', '\'').Replace('\u201c', '"').Replace('\u201d', '"').Replace("&amp;", "&"), @"\\u([0-9a-fA-F]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    public static TheoryData<string> Sections => SettingsMadeUpPcTests.Sections;

    [Theory, MemberData(nameof(Sections))]
    public void Every_name_help_choice_and_button_of_a_page_is_Electrons_own(string section)
    {
        string js = Plain(Source(section));
        var pc = new MadeUpPc(section);
        // what the made-up PC says of itself is not Electron's to word
        string json = Plain(pc.Json);
        var bad = new List<string>();
        int read = 0;
        foreach (var page in pc.Pages)
        {
            using var s = pc.Open(page);
            foreach (var t in s.View.Cards.Select(c => c.Title).OfType<string>().Where(t => t.Length > 0 && !Has(js, json, Plain(t)) && !Ours.ContainsKey(t))) bad.Add($"{page} card: {t}");
            foreach (var r in s.View.Rows)
            {
                var words = new List<string?> { r.Label, r.Help, r.Empty };
                if (r.Def is ButtonRow) words.Add(r.Text);
                words.AddRange(r.Options.Select(o => o.Label));
                words.AddRange(r.Items.SelectMany(i => i.Actions).Select(a => a.Text));
                foreach (var w in words.OfType<string>().Select(Plain).Where(w => w.Length > 1).Distinct())
                {
                    read++;
                    if (!Ours.ContainsKey(w) && !(w == Plain(r.Help ?? "") && Counted(r.Id)) && !Has(js, json, w)) bad.Add($"{r.Id}: {w}");
                }
            }
        }
        Assert.True(bad.Count == 0, $"{bad.Count} of {read}:\n" + string.Join("\n", bad));
    }

    /// The text between <paramref name="at"/> and the bracket that closes the first one opened there.
    static string Call(string js, int at)
    {
        int deep = 0; char quote = '\0';
        for (int i = at; i < js.Length; i++)
        {
            char c = js[i];
            if (quote != '\0') { if (c == '\\') i++; else if (c == quote) quote = '\0'; }
            else if (c is '\'' or '`' or '"') quote = c;
            else if (c is '(' or '{' or '[') deep++;
            else if ((c is ')' or '}' or ']') && --deep == 0) return js[at..(i + 1)];
        }
        return js[at..];
    }
    static string? Word(string call, string key) => Regex.Match(call, @"\b" + key + @":\s*'((?:[^'\\]|\\.)*)'") is { Success: true } m ? Plain(m.Groups[1].Value) : null;
    static double? Number(string call, string key) => Regex.Match(call, @"\b" + key + @":\s*(-?[\d.]+)") is { Success: true } m ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    static string Source(string section) => ElectronSource.Read(section);

    /// Every row Electron builds with its id written out is here the same kind of control, under the same name and second line,
    /// with the same words for the administrator prompt, and a slider or number runs over the same range.
    [Theory, MemberData(nameof(Sections))]
    public void Each_row_is_the_control_Electron_has_with_its_name_shield_and_range(string section)
    {
        string js = Source(section);
        var pc = new MadeUpPc(section);
        var defs = pc.Def.Pages.SelectMany(p => p.Def.Rows).GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        // and those built from what the PC says
        foreach (var page in pc.Pages) { using var s = pc.Open(page); foreach (var r in s.View.Rows) defs.TryAdd(r.Id, r.Def); }
        var bad = new List<string>();
        int read = 0;
        foreach (Match m in Regex.Matches(js, @"kit\.(\w+)\(\{\s*row:\s*'([^']+)'"))
        {
            string id = m.Groups[2].Value, kind = m.Groups[1].Value, call = Call(js, m.Index + 4 + kind.Length);
            void Is(string what, object? theirs, object? ours) { if (!Equals(theirs, ours) && !Ours.ContainsKey(id + " " + what)) bad.Add($"{id} {what}: Electron \"{theirs}\", here \"{ours}\""); }
            if (id.EndsWith('.')) continue;   // the rest of the id is put on at run time
            read++;
            if (!defs.TryGetValue(id, out var d)) { Is("row", kind, null); continue; }
            Is("kind", kind, d switch { ToggleRow => "toggle", ChoiceRow => "choice", SliderRow => "slider", NumberRow => "number", TextRow => "text", StatusRow => "status", ButtonRow => "button", ListRow => "list", _ => d.GetType().Name });
            if (Word(call, "label") is { } label) Is("label", label, Plain(d.Label));
            if (Word(call, "help") is { } help) Is("help", help, d.Help is { } h ? Plain(h) : null);
            if (kind != "list") Is("admin", Word(call, "admin"), d.Write?.Admin is { } a ? Plain(a) : null);
            if (d is ButtonRow b && Word(call, "text") is { } text) Is("text", text, Plain(b.Text));
            if (d is SliderRow s) Is("range", (Number(call, "min") ?? 0, Number(call, "max") ?? 100, Number(call, "step") ?? 1, Word(call, "unit") ?? ""), (s.Min, s.Max, s.Step, s.Unit));
            if (d is NumberRow n) Is("range", (Number(call, "min"), Number(call, "max")), (n.Min, n.Max));
        }
        Assert.True(read > (section == "update" ? 15 : 20), "only " + read + " rows were found in the source");
        Assert.True(bad.Count == 0, $"{bad.Count} of {read} rows:\n" + string.Join("\n", bad));
    }

    /// Every search entry of Electron's pages finds the same row here, by the same words and Windows link.
    [Theory, MemberData(nameof(Sections))]
    public void Every_search_entry_of_Electron_is_a_row_here_with_its_words(string section)
    {
        string js = Source(section);
        var defs = new MadeUpPc(section).Def.Pages.SelectMany(p => p.Def.Rows.Select(r => (Page: p.Def.Id, Row: r))).GroupBy(r => r.Row.Id).ToDictionary(g => g.Key, g => g.First());
        var bad = new List<string>();
        int read = 0;
        const string Text = @"'((?:[^'\\]|\\.)*)'";
        // system.js writes { row, label, keywords, uri }; the other two S(row, label, keywords, uri)
        foreach (Match m in Regex.Matches(js, $@"(?:\{{ row: |\bS\(|\brow\(){Text}, (?:label: )?{Text}, (?:keywords: )?{Text}(?:, (?:uri: )?{Text})?"))
        {
            string id = m.Groups[1].Value;
            void Is(string what, object? theirs, object? ours) { if (!Equals(theirs, ours) && !Ours.ContainsKey(id + " search " + what)) bad.Add($"{id} search {what}: Electron \"{theirs}\", here \"{ours}\""); }
            read++;
            if (!defs.TryGetValue(id, out var d)) { Is("row", "a row", null); continue; }
            Is("label", Plain(m.Groups[2].Value), Plain(d.Row.SearchLabel ?? d.Row.Label));
            var ours = (d.Row.Keywords ?? "").Split(' ');
            if (Plain(m.Groups[3].Value).Split(' ').Except(ours).ToList() is { Count: > 0 } gone) Is("keywords", string.Join(" ", gone), "");
            if (m.Groups[4].Success && !d.Row.Uris.Contains(m.Groups[4].Value)) Is("uri", m.Groups[4].Value, string.Join(" ", d.Row.Uris));
        }
        Assert.True(read > 10, "only " + read + " entries were found in the source");
        Assert.True(bad.Count == 0, $"{bad.Count} of {read} entries:\n" + string.Join("\n", bad));
    }

    /// The section and its pages have Electron's names, second lines, words to search for, places and (where it has one by name) pictures.
    [Theory, MemberData(nameof(Sections))]
    public void The_section_and_its_pages_have_Electrons_names_places_and_help(string section)
    {
        string all = Source(section), js = all[all.IndexOf("MantleSettings.section({", StringComparison.Ordinal)..];
        var d = new MadeUpPc(section).Def;
        var bad = new List<string>();
        void Is(string what, object? theirs, object? ours) { if (!Equals(theirs, ours) && !Ours.ContainsKey(what)) bad.Add($"{what}: Electron \"{theirs}\", here \"{ours}\""); }
        Is(section + " id", Word(js, "id"), d.Def.Id); Is(section + " title", Word(js, "title"), d.Def.Title); Is(section + " group", Word(js, "group"), d.Def.Group.ToString().ToLowerInvariant());
        if (Word(js, "icon") is { } drawn && !drawn.StartsWith('<')) Is(section + " icon", drawn, d.Def.Icon);
        Is(section + " order", Number(js, "order"), d.Def.Order);
        Is(section + " help", Word(js, "help"), d.Def.Help); Is(section + " keywords", Word(js, "keywords"), d.Def.Keywords);
        if (Regex.IsMatch(js, @"\n    pages,")) js = all;   // the pages are written above the section
        var theirs = Regex.Matches(js, @"\{ id: '([\w-]+)', title: ").Select(m => (Id: m.Groups[1].Value, Call: Call(js, m.Index))).ToList();
        Is(section + " pages", string.Join(" ", theirs.Select(t => t.Id)), string.Join(" ", d.Pages.OrderBy(p => p.Def.Order).Select(p => p.Def.Id)));
        foreach (var (id, call) in theirs)
            if (d.Pages.FirstOrDefault(p => p.Def.Id == id) is { } p)
            {
                Is(id + " page title", Word(call, "title"), p.Def.Title); Is(id + " page help", Word(call, "help"), p.Def.Help);
                if (Word(call, "icon") is { } icon && !icon.StartsWith('<')) Is(id + " page icon", icon, p.Def.Icon == "microphone" ? "mic" : p.Def.Icon);   // two names of one picture (SettingsLook)
            }
        Assert.True(theirs.Count >= 4, theirs.Count + " pages were found in the source");
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
