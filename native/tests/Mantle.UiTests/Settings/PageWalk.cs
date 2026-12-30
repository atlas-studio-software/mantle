using System.Globalization;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Mantle.Core.Features.Settings.Kit;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>
/// Goes through a section's REAL pages in a test Mantle whose PC is the made-up one of Machines/&lt;section&gt;.json, and
/// compares what the window shows with what the page itself says (<see cref="MadeUpPc"/>, over the same file): every row and
/// no other, its words, its value, whether it can be used, why not, and what a screen reader hears. Then it does the file's
/// "presses" on that page and compares again, and what the machine was asked for word for word.
/// For another section: write its Machines file (the Core tests of SettingsMadeUpPcTests check it), and walk its pages here.
/// A row kind the walk does not know fails it, so add the kind to <see cref="Want"/>.
/// </summary>
sealed class PageWalk : IDisposable
{
    readonly SettingsRig _k;
    readonly MadeUpPc _pc;
    readonly string _file;

    PageWalk(string section, string theme, string part)
    {
        _pc = new MadeUpPc(section);
        // beside the test profile, never in it: the rig empties that folder
        _file = Path.Combine(Path.GetTempPath(), $"mantle-native-uitest-walk-{section}{part}.json");
        File.WriteAllText(_file, _pc.Json);
        File.Delete(_file + ".asked");
        _k = new SettingsRig($"settings-walk-{section}{part}", theme, env: new Dictionary<string, string> { ["MANTLE_SETTINGS_TEST_MACHINE"] = _file });
    }

    /// <param name="pages">the pages to go through; null = all of the section.</param>
    public static void Through(string section, string theme, string part = "", params string[] pages)
    {
        using var w = new PageWalk(section, theme, part);
        w._k.Open();
        foreach (var p in pages.Length == 0 ? w._pc.Pages.ToArray() : pages) w.Page(p);
    }

    /// One press of the machine file, and how much higher the element is drawn after it.
    public static double Grows(string section, string page, string row, string element)
    {
        using var w = new PageWalk(section, "light", "-grows");
        w._k.Open();
        w.Act("settings.side." + section);
        w.Act($"settings.page.{section}.{page}");
        using var s = w._pc.Open(page);
        double High() => w.Bring(element).BoundingRectangle.Height;
        double before = 0, after = 0;
        Assert.IsTrue(Host.Until(() => (before = High()) > 0, 3000), element + " is not drawn");
        w.Do(s, w._pc.Presses.Single(p => p.Row == row));
        Host.Until(() => (after = High()) != before, 3000);
        return after / before;
    }

    void Page(string id)
    {
        Act("settings.side." + _pc.Section);
        Act($"settings.page.{_pc.Section}.{id}");
        using var s = _pc.Open(id);
        _k.Heading(s.View.Title);
        if (!string.IsNullOrEmpty(s.View.Help)) _k.Is(() => _k.Name("settings.help"), s.View.Help, id + ": the line under its title");
        Same(s, null, id + " as it opens");
        foreach (var p in _pc.Presses.Where(p => p.Page == id))
        {
            Do(s, p);
            _pc.Do(s, p);
            Same(s, p.Row, p.ToString());
            _k.Is(() => string.Join("\n", Asked()), string.Join("\n", _pc.Asked), p + ": what Windows was asked for");
        }
    }

    string[] Asked()
    {
        try { return File.Exists(_file + ".asked") ? File.ReadAllLines(_file + ".asked") : []; }
        catch (IOException) { return ["(being written)"]; }
    }

    // ---- what a person does -------------------------------------------------------------------------------------------

    void Do(PageSession s, MadeUpPress p)
    {
        string row = "settings.row." + p.Row;
        var v = s.View.Row(p.Row) ?? throw new AssertFailedException(p + ": the page has no such row");
        switch (p.Do)
        {
            case "press" or "turn": Act(row); break;
            case "act": Act($"settings.item.{p.Row}.{v.Items[p.Item].Item.Key}.{p.To.Text}"); break;
            case "more": Act("settings.more-of." + p.Row); break;
            case "choose":
                if (!v.Segmented) Act(row);
                Act($"settings.opt.{p.Row}.{p.To}");
                break;
            case "slide": Bring(row).Patterns.RangeValue.Pattern.SetValue(p.To.Number!.Value); break;
            case "type":
                Bring(row).Patterns.Value.Pattern.SetValue(p.To.Text!);
                Act("settings.save." + p.Row);
                break;
            default: Assert.Fail("the walk does not know how to " + p.Do); break;
        }
    }

    /// The press a screen reader makes; the control's own Click hears it as it hears the mouse. One that is off takes none.
    void Act(string id)
    {
        var e = Bring(id);
        Assert.IsTrue(Host.Until(() => e.IsEnabled, 3000), $"{id} can not be pressed: it is off\n{_k.Tail()}");
        if (e.Patterns.Toggle.PatternOrDefault is { } t) t.Toggle();
        else e.Patterns.Invoke.Pattern.Invoke();
    }

    /// An item far down a long list is only made when the page is scrolled near it.
    AutomationElement Bring(string id)
    {
        if (Host.Until(() => _k.Try(id), 1500) is { } e) return e;
        foreach (var _ in Views()) if (Host.Until(() => _k.Try(id), 300) is { } found) return found;
        return _k.El(id, 1500);
    }

    /// The page from its top to its end, a view at a time.
    IEnumerable<int> Views()
    {
        var page = _k.El("settings.page").Patterns.Scroll.PatternOrDefault;
        if (page == null || !page.VerticallyScrollable.ValueOrDefault) { yield return 0; yield break; }
        double step = Math.Clamp(page.VerticalViewSize.ValueOrDefault, 5, 100);
        for (double at = 0; ; at += step)
        {
            double to = Math.Min(at, 100);
            page.SetScrollPercent(-1, to);
            Host.Until(() => Math.Abs(page.VerticalScrollPercent.ValueOrDefault - to) < 1, 1000, 15);
            yield return (int)to;
            if (to >= 100) yield break;
        }
    }

    // ---- what the window shows ----------------------------------------------------------------------------------------

    /// <param name="Value">the text of a field.</param>
    sealed record Seen(string Name, string Help, string Status, string Full, bool Enabled, bool? On, double? Range, string? Value);

    (Dictionary<string, Seen> Ids, HashSet<string> Words) Look()
    {
        var ids = new Dictionary<string, Seen>(StringComparer.Ordinal);
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var _ in Views())
        {
            var why = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var e in _k.El("settings.page").FindAllDescendants())
            {
                try
                {
                    var p = e.Properties;
                    string id = p.AutomationId.ValueOrDefault ?? "", name = p.Name.ValueOrDefault ?? "";
                    var kind = p.ControlType.ValueOrDefault;
                    if (kind == ControlType.Text) words.Add(name);
                    if (!id.StartsWith("settings.", StringComparison.Ordinal)) continue;
                    if (id.StartsWith("settings.why.", StringComparison.Ordinal))
                    {
                        if (!why.TryGetValue(id, out var l)) why[id] = l = new();
                        l.Add(name);
                        continue;
                    }
                    var t = kind == ControlType.Text ? null : e.Patterns.Toggle.PatternOrDefault;
                    ids[id] = new(name, p.HelpText.ValueOrDefault ?? "", p.ItemStatus.ValueOrDefault ?? "", p.FullDescription.ValueOrDefault ?? "", p.IsEnabled.ValueOrDefault,
                        t == null ? null : t.ToggleState.ValueOrDefault == ToggleState.On,
                        kind == ControlType.Slider ? e.Patterns.RangeValue.PatternOrDefault?.Value.ValueOrDefault : null,
                        kind == ControlType.Edit && !p.IsPassword.ValueOrDefault ? e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault : null);
                }
                catch (Exception x) when (BarApp.Gone(x)) { }                      // it went while it was read; the next look has what is there now
            }
            foreach (var (id, l) in why) ids[id] = new(string.Join(". ", l), "", "", "", true, null, null, null);
        }
        return (ids, words);
    }

    // ---- what it should show ------------------------------------------------------------------------------------------

    /// <param name="pressed">the row a press was just made in; the others' quiet lines may fade meanwhile, so theirs are left alone. Null = compare all of it.</param>
    void Same(PageSession s, string? pressed, string when)
    {
        var bad = new List<string>();
        bool same = Host.Until(() =>
        {
            var (ids, words) = Look();
            bad = Differs(s.View, ids, words, pressed);
            return bad.Count == 0;
        }, 6000, 50);
        Assert.IsTrue(same, $"{_pc.Section}/{when}: the window differs from the page in {bad.Count}:\n{string.Join("\n", bad.Take(30))}\n{_k.Tail()}");
    }

    static List<string> Differs(PageView page, Dictionary<string, Seen> ids, HashSet<string> words, string? pressed)
    {
        var bad = new List<string>();
        var rows = page.Rows.ToList();
        const string group = "settings.group.";
        var drawn = ids.Keys.Where(i => i.StartsWith(group, StringComparison.Ordinal)).Select(i => i[group.Length..]).ToHashSet();
        foreach (var extra in drawn.Except(rows.Select(r => r.Id))) bad.Add($"a row the page has not: {extra}");
        foreach (var c in page.Cards) if (!string.IsNullOrEmpty(c.Title) && !words.Contains(c.Title)) bad.Add($"no words \"{c.Title}\" over a card");
        foreach (var r in rows)
        {
            if (!drawn.Contains(r.Id)) { bad.Add("a row is missing: " + r.Id); continue; }
            var w = new Want(ids, words, bad, r);
            w.Row(pressed == null || pressed == r.Id);
        }
        return bad;
    }

    /// One row, by its kind.
    sealed class Want(Dictionary<string, Seen> ids, HashSet<string> words, List<string> bad, RowView v)
    {
        string Id(string part) => $"settings.{part}.{v.Id}";
        bool Usable => !v.Disabled && !v.Waiting;

        void Is(string id, string what, object? want, Func<Seen, object?> read)
        {
            if (!ids.TryGetValue(id, out var s)) { bad.Add($"{id} is not there"); return; }
            if (!Equals(read(s), want)) bad.Add($"{id}: its {what} is \"{read(s)}\", not \"{want}\"");
        }
        void None(string id) { if (ids.TryGetValue(id, out var s) && s.Name.Length > 0) bad.Add($"{id} is there: \"{s.Name}\""); }
        void Says(string? line) { if (!string.IsNullOrEmpty(line) && !words.Contains(line)) bad.Add($"{v.Id}: the words \"{line}\" are not on the page"); }

        public void Row(bool whole)
        {
            Says(v.Label);
            Says(v.Help);
            if (whole)
            {
                foreach (var l in SettingsLook.Lines(v.Info)) Says(l);
                string why = string.Join(". ", SettingsLook.Lines(v.Reason));
                if (why.Length > 0) Is(Id("why"), "reason", why, s => s.Name);
                else None(Id("why"));
            }
            // what speaks for the row: its control, or the row itself when it only shows something
            string speaks = v.Def is StatusRow or NoteRow or ListRow or DisplayMapRow or TextPreviewRow ? Id("group") : Id("row");
            Is(speaks, "help for a screen reader", v.Help ?? "", s => s.Help);
            if (whole) Is(speaks, "status for a screen reader", SettingsLook.Status(v), s => s.Status);

            switch (v.Def)
            {
                case ToggleRow:
                    Control(v.Label);
                    Is(Id("row"), "switch", v.Value.On, s => s.On);
                    break;
                case ChoiceRow when v.Segmented:
                    Is(Id("row"), "name", SettingsLook.Called(v.Label, v.Shield), s => s.Name);
                    foreach (var o in v.Options)
                    {
                        string opt = $"{Id("opt")}.{o.Value}";
                        Is(opt, "name", o.Label, s => s.Name);
                        Is(opt, "mark", o.Value == v.Value, s => s.On);
                        Is(opt, "use", Usable, s => s.Enabled);
                    }
                    break;
                case ChoiceRow:
                    Control(v.Label);
                    Is(Id("row"), "choice", SettingsLook.Chosen(v), s => s.Full);
                    break;
                case SliderRow d:
                    Control(v.Label);
                    if (v.Value.Number is not { } n) break;
                    Is(Id("row"), "value", SettingsLook.Words(d, n), s => s.Full);
                    Is(Id("row"), "place", Round(Math.Clamp(n, d.Min, d.Max)), s => s.Range is { } r ? Round(r) : null);
                    break;
                case NumberRow d:
                    Control(v.Label);
                    Is(Id("row"), "text", v.Value.ToString(), s => s.Value);
                    Is(Id("less"), "name", v.Label + ": less", s => s.Name);
                    Is(Id("more-of"), "name", v.Label + ": more", s => s.Name);
                    if (v.Value.Number is { } at)
                    {
                        Is(Id("less"), "use", Usable && !(at <= d.Min), s => s.Enabled);
                        Is(Id("more-of"), "use", Usable && !(at >= d.Max), s => s.Enabled);
                    }
                    break;
                case TextRow d:
                    Control(v.Label);
                    if (!d.Secret) Is(Id("row"), "text", v.Value.ToString(), s => s.Value);
                    break;
                case ButtonRow d:
                    string text = v.Text ?? d.Text;
                    Control(string.IsNullOrEmpty(v.Label) || v.Label == text ? text : v.Label + ": " + text);
                    break;
                case FolderRow d:
                    Is(Id("row"), "folder", v.Value.IsNone ? d.Empty : v.Value.ToString(), s => s.Full);
                    break;
                case StatusRow:
                    Is(Id("group"), "name", v.Label, s => s.Name);
                    if (v.Value.ToString().Length > 0) Is(Id("value"), "words", v.Value.ToString(), s => s.Name);
                    if (v.Data is UsedBar u) Is(Id("used"), "words", SettingsLook.Used(u), s => s.Name);
                    break;
                case NoteRow:
                    if (string.IsNullOrEmpty(v.Label)) Says(v.Value.ToString());
                    break;
                case ListRow: Items(); break;
                case DisplayMapRow d: Screens(d); break;
                case TextPreviewRow d: Is(Id("value"), "words", d.Sample, s => s.Name); break;
                default: bad.Add($"{v.Id}: the walk does not know a {v.Def.GetType().Name}"); break;
            }
        }

        static string Round(double d) => Math.Round(d, 3).ToString(CultureInfo.InvariantCulture);

        void Control(string words)
        {
            Is(Id("row"), "name", SettingsLook.Called(words, v.Shield), s => s.Name);
            Is(Id("row"), "use", Usable, s => s.Enabled);
        }

        void Items()
        {
            if (v.Items.Count == 0) { if (!string.IsNullOrEmpty(v.Empty)) Is(Id("empty"), "words", v.Empty, s => s.Name); return; }
            None(Id("empty"));
            string list = Id("item") + ".";
            foreach (var i in v.Items)
            {
                string item = list + i.Item.Key;
                Is(item, "name", i.Item.Label, s => s.Name);
                Says(i.Item.Label);
                Says(i.Item.Help);
                if (!string.IsNullOrEmpty(i.Item.Value)) Is($"{Id("value")}.{i.Item.Key}", "words", i.Item.Value, s => s.Name);
                foreach (var l in SettingsLook.Lines(i.Reason)) Says(l);
                foreach (var a in i.Actions)
                {
                    Is($"{item}.{a.Id}", "name", SettingsLook.Called($"{a.Text}, {i.Item.Label}", a.Admin != null), s => s.Name);
                    Is($"{item}.{a.Id}", "use", !a.Disabled, s => s.Enabled);
                }
            }
            // an item's own id has the list's in front and, after its key, only what belongs to it
            foreach (var id in ids.Keys)
                if (id.StartsWith(list, StringComparison.Ordinal) && !v.Items.Any(i => id == list + i.Item.Key || id.StartsWith(list + i.Item.Key + ".", StringComparison.Ordinal)))
                    bad.Add("an item the list has not: " + id);
        }

        void Screens(DisplayMapRow d)
        {
            var all = ((DisplayMapData?)v.Data)?.Screens ?? [];
            bool moves = d.Arrange != null && all.Count > 1 && Usable && !v.Busy;
            foreach (var m in all)
            {
                string id = $"{Id("screen")}.{m.Key}";
                Is(id, "name", $"Display {m.Label}, {m.Width:0} by {m.Height:0}{(m.Primary ? ", main display" : "")}", s => s.Name);
                Is(id, "mark", v.Value.ToString() == m.Key, s => s.On);
                Is(id, "use", Usable, s => s.Enabled);
                if (moves) Is(id, "help for a screen reader", "Drag it, or press Ctrl and an arrow, to move it beside another display", s => s.Help);
            }
        }
    }

    public void Dispose()
    {
        _k.Dispose();
        try { File.Delete(_file); File.Delete(_file + ".asked"); } catch (IOException) { }
    }
}
