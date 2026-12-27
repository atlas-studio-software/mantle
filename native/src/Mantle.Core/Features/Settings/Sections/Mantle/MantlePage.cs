using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Mantle (settings.js V.mantle): what Mantle takes over from Windows. Every switch says what is true of the
/// part it stands for: off, on with its keys, resting for a game, or not healthy and why.</summary>
[PageOf("mantle")]
public static class MantlePage
{
    const string Lead = "Mantle's features";

    public static PageDef Page => new("mantle", "Mantle")
    {
        Icon = "mantle", Help = "Features, the window switcher, and what stays ready in the background",
        Reads =
        [
            Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] },
            Read.Command("corners", "corners.state") with { On = ["corners.state", "settings.changed"], When = r => Feature(r, "corners") != null },
        ],
        Groups =
        [
            new(null, new NoteRow("mantle.summary", "Mantle") { Show = Summary }),
            new("Window switcher",
                // the feature that holds these keys: it stands here, over them, and not as a second Alt+Tab among the features
                new ToggleRow(SettingsSearch.FeatureRow(SwitcherName), "Mantle's window switcher")
                {
                    From = "mantle", ReadLead = Lead, Show = SwitcherPart, Write = Write.Feature(SwitcherName) with { Reads = ["mantle", "features"] },
                },
                new NoteRow("mantle.switcher.health", "The switcher") { Tone = Tone.Warn, Show = SwitcherHealth },
                Switcher("mantle.switcher", "altTab", "Alt+Tab", "Mantle's window switcher instead of Windows'", "alt tab switcher win n win a notification quick settings panels", "Window switcher (Alt+Tab)"),
                Switcher("mantle.switcher.winKeys", "winKeys", "Win+N and Win+A", "Mantle's notification center and quick settings panels")),
            GroupDef.Live("mantle.switcher.options", "mantle", r => Options(Feature(r, SwitcherName)) is { Length: > 0 } rows ? [new((string?)null, rows)] : [], "The window switcher's options"),
            new("Keep ready in the background",
                new NoteRow("mantle.keepready", "Off: each opens fresh and uses no memory while closed")
                {
                    SearchLabel = "Keep ready in the background", Keywords = "keep ready background preload prewarm memory ram instant open fast settings task manager files",
                    Show = r => r["mantle"].List("keepReady.rows").Count > 0 ? new() : Look.Hide,
                },
                new NoteRow("mantle.keepready.health", "What stays ready") { Tone = Tone.Warn, Show = r => Say.Words(r["mantle"], "keepReady.reason") is { } why ? new() { Label = why } : Look.Hide }),
            GroupDef.Live("mantle.keepready.rows", "mantle", KeepReady, "What stays ready"),
            new("Features",
                new NoteRow("mantle.features", "The same switches as the tray menu")
                {
                    SearchLabel = "Mantle features", Keywords = "features tray switches on off",
                    Show = r => !r["mantle"].Ok ? Look.Hide : r["mantle"].List("features").Count > 0 ? new() : new() { Label = "Mantle listed no features" },
                }),
            GroupDef.Live("mantle.features.cards", "mantle", Features, "Mantle's features"),
            new("Hot corners", Corners),
        ],
    };

    static Reading? Feature(Readings r, string name) => r["mantle"].List("features").FirstOrDefault(f => f.Text("name") == name);

    // ---- the header line ----

    static Look Summary(Readings r)
    {
        if (!r["mantle"].Ok) return Look.Hide;   // the cards below say why
        var h = Health.Of(r["mantle"]);
        var parts = new List<string> { Say.Plural(h.Total, "feature"), h.On + " on" };
        if (h.Bad.Count > 0) parts.Add(h.Bad.Count + (h.Bad.Count == 1 ? " needs attention" : " need attention"));
        if (h.Resting.Count > 0) parts.Add(h.Resting.Count + " resting");
        return new() { Label = string.Join(" · ", parts), Tone = h.Bad.Count > 0 ? Tone.Warn : Tone.Info };
    }

    // ---- the switcher ----

    const string SwitcherName = "switcher";

    static Look SwitcherPart(Readings r)
    {
        if (!r["mantle"].Ok || Feature(r, SwitcherName) is not { } f) return Look.Hide;   // the keys below say why nothing was read
        return f.Yes("enabled") ? OfFeature(f) : new() { Value = false, Info = "Off, so Alt+Tab, Win+N and Win+A are Windows' own. Turn it on to choose below" };
    }

    static Look SwitcherHealth(Readings r)
    {
        var s = r["mantle"].At("switcher");
        // off, resting or stopped, it has no settings to answer with; its own line above says which
        if (Feature(r, SwitcherName) is { } f && (!f.Yes("enabled") || f.Has("resting") || f.Yes("stopped"))) return Look.Hide;
        return r["mantle"].Ok && s.No("ok") ? new() { Label = Say.Words(s, "reason") ?? "The switcher is not healthy, and gave no reason" } : Look.Hide;
    }

    static ToggleRow Switcher(string id, string key, string label, string help, string? keywords = null, string? search = null) => new(id, label)
    {
        Help = help, From = "mantle", ReadLead = Lead, Keywords = keywords, SearchLabel = search, Write = SwitcherWrite(key),
        Show = r =>
        {
            var s = r["mantle"].At("switcher");
            var on = s.Yes(key);
            // a switch that is off holds nothing, so there is nothing to explain
            return new() { Value = on, Disabled = !s.Has(key), Reason = on && s.No(key + "Live") ? Say.Words(s, key + "Reason") ?? "Not live, and no reason came back" : null };
        },
    };

    internal static Write SwitcherWrite(string key) => Write.Command("settings.switcher", v => new JsonObject { [key] = v.On }, a => a.Value("switcher." + key)) with { Reads = ["mantle"] };

    // ---- the cards made from what Mantle answered ----

    static IEnumerable<GroupDef> KeepReady(Readings r)
    {
        var rows = r["mantle"].List("keepReady.rows").Where(k => Say.Words(k, "surface") != null).Select(KeepReadyRow).ToArray();
        if (rows.Length > 0) yield return new((string?)null, rows);
    }

    static IEnumerable<GroupDef> Features(Readings r)
        => r["mantle"].List("features").Where(f => Say.Words(f, "name") is not (null or SwitcherName)).Select(f => new GroupDef((string?)null, [.. FeatureCard(f)]));

    static RowDef KeepReadyRow(Reading k)
    {
        var surface = k.Text("surface")!;
        return new ToggleRow("mantle.keepready." + surface, Say.Words(k, "label") ?? surface)
        {
            Help = Say.Words(k, "help"), Show = _ => Look.Of(k.Yes("on")),
            Write = Write.Command("settings.keepReady", v => new JsonObject { ["surface"] = surface, ["on"] = v.On }, a => a.Value("on")) with { Reads = ["mantle"] },
        };
    }

    static IEnumerable<RowDef> FeatureCard(Reading f)
    {
        var name = f.Text("name")!;
        yield return new ToggleRow(SettingsSearch.FeatureRow(name), Say.Words(f, "label") ?? name)
        {
            Write = Write.Feature(name) with { Reads = ["mantle", "corners"] },
            Show = _ => OfFeature(f),
        };
        foreach (var row in Options(f)) yield return row;
        if (name == "corners") yield return new ButtonRow("mantle.corners.go", "What each corner does") { Text = "Choose", Go = new Place("mantle", null, "mantle.corners") };
    }

    static Look OfFeature(Reading f)
    {
        var (tone, text) = Say.Feature(f);
        return new() { Value = f.Yes("enabled"), Tone = tone, Reason = tone == Tone.Warn ? text : null, Info = tone == Tone.Warn ? null : text };
    }

    // ---- a feature's own settings ----

    static RowDef[] Options(Reading? f) => f == null ? [] :
        [.. f.List("options").Where(o => Say.Words(o, "key") != null).SelectMany(o => OptionRows(f.Text("name")!, o.Text("key")!, o, f.Yes("enabled")))];

    static IEnumerable<RowDef> OptionRows(string feature, string key, Reading o, bool on)
    {
        string id = SettingsSearch.OptionRow(feature, key), label = Say.Words(o, "label") ?? key;
        string? help = Say.Words(o, "help"), type = o.Text("type");
        var value = o.Value("value");
        var look = new Look { Value = value, Disabled = !on };
        var write = Write.FeatureOption(feature, key) with { Reads = ["mantle"] };
        RowDef row;
        switch (type)
        {
            case "bool": row = new ToggleRow(id, label); break;
            case "choice":
                var options = o.List("choices").Select(c => new Option(c.Value("value"), Say.Words(c, "label") ?? c.Value("value").ToString())).ToArray();
                row = new ChoiceRow(id, label)
                {
                    Options = options, Style = options.Length <= 3 && options.Sum(c => c.Label.Length) <= 30 ? ChoiceStyle.Segmented : ChoiceStyle.Dropdown,
                };
                break;
            case "number": row = new NumberRow(id, label) { Min = o.Num("min"), Max = o.Num("max"), Step = o.Num("step") ?? 1, Unit = Say.Words(o, "unit") }; break;
            case "text": row = new TextRow(id, label) { Placeholder = Say.Words(o, "placeholder") ?? Say.Words(o, "defaultLabel") }; break;
            case "folder": row = new FolderRow(id, label) { Empty = Say.OptionValue(o) }; break;
            default:
                yield return new StatusRow(id, label) { Help = help, Show = _ => new() { Reason = $"This page cannot edit a \"{type ?? "?"}\" option yet" } };
                yield break;
        }
        yield return row with { Help = help, Write = write, Show = _ => look };
        // a switch is its own way back; anything else set by hand gets a Reset
        if (type == "bool" || !o.No("isDefault")) yield break;
        yield return new ButtonRow(id + ".reset", "Back to " + DefaultWords(o))
        {
            Text = "Reset", Show = _ => new() { Disabled = !on },
            Write = Write.Command("settings.option", _ => new JsonObject { ["feature"] = feature, ["key"] = key, ["value"] = null }) with { Reads = ["mantle"] },
        };
    }

    static string DefaultWords(Reading o)
    {
        if (Say.Words(o, "defaultLabel") is { } l) return l;
        var d = o.Value("default");
        if (o.List("choices").FirstOrDefault(c => c.Value("value") == d) is { } c && Say.Words(c, "label") is { } choice) return choice;
        return d.ToString() is { Length: > 0 } w ? w + (Say.Words(o, "unit") is { } unit ? " " + unit : "") : "the default";
    }

    // ---- hot corners ----

    static readonly (string Key, string Name)[] CornerNames = [("tl", "top-left"), ("tr", "top-right"), ("bl", "bottom-left"), ("br", "bottom-right")];

    static RowDef[] Corners =>
    [
        new StatusRow("mantle.corners", "Hot corners") { Keywords = "hot corners screen corners mouse corner actions task view show desktop", Show = CornersState },
        new ButtonRow("mantle.corners.again", "Read the corners again")
        {
            Text = "Try again", Show = r => Feature(r, "corners") == null || r["corners"].Ok || r["corners"].IsWaiting ? Look.Hide : new(),
            Write = new Write((_, _) => Task.FromResult(Answer.Done)) { Reads = ["mantle", "corners"] },
        },
        .. CornerNames.Select(c => (RowDef)new ChoiceRow("mantle.corners." + c.Key, Say.Cap(c.Name))
        {
            Style = ChoiceStyle.Dropdown,
            Show = r => Feature(r, "corners") is not { } f || !r["corners"].Ok ? Look.Hide : new()
            {
                Value = r["corners"].Value("actions." + c.Key), Disabled = !f.Yes("enabled"),
                Options = r["corners"].List("choices").Select(x => new Option(x.Text("id"), Say.Words(x, "label") ?? x.Text("id") ?? "")).ToArray(),
            },
            Write = Write.Command("corners.set", v => new JsonObject { ["corner"] = c.Key, ["action"] = v.Text, ["via"] = "Mantle Settings" }, a => a.Value("state.actions." + c.Key)) with { Reads = ["corners"] },
        }),
    ];

    static Look CornersState(Readings r)
    {
        if (Feature(r, "corners") is not { } f) return Look.Hide;
        var c = r["corners"];
        if (c.IsWaiting) return new() { Info = "Reading hot corners…" };
        // a corners feature that rests or did not start has no command to answer with; its own state is the reason
        if (!c.Ok) return new() { Reason = "Hot corners could not be read: " + (NotInNative.Unknown(c) ? Say.Feature(f).Text : c.Reason) };
        var on = f.Yes("enabled");
        return new() { Help = on ? "Push the pointer into a screen corner to run its action" : "Turn Hot corners on to use them", Reason = on ? CornersTrouble(c) : null };
    }

    static string? CornersTrouble(Reading c)
    {
        var lines = new List<string>();
        if (c.No("watch.ok")) lines.Add("The corners cannot fire: " + (Say.Words(c, "watch.reason") ?? "no reason came back"));
        var fails = CornerNames.Where(k => c.Has("fails." + k.Key)).Select(k => $"{k.Name} ({Say.Words(c, $"fails.{k.Key}.said") ?? "no reason came back"})").ToArray();
        if (fails.Length > 0) lines.Add("The last try did not run: " + string.Join("; ", fails));
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }
}
