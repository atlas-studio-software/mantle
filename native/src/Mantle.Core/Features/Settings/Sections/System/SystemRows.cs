using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>What System's small pages share: a row of <c>sysmulti.get</c>, a Mantle feature's switch, a switcher option.</summary>
internal static class SystemRows
{
    /// Features and the switcher's options, read again whenever Mantle's settings change.
    public static readonly Read Mantle = Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] };
    /// Windows' small switches (snap, desktops, clipboard, nearby sharing), one verb for all of them.
    public static readonly Read Multi = Read.Verb("multi", "sysmulti.get");

    /// One row of sysmulti.get. A policy or a missing part of Windows keeps the value and says why it cannot change.
    public static Look MultiLook(Readings r, string key)
    {
        var row = r["multi"].At("rows." + key);
        if (!row.Has("")) return Look.Off("This setting could not be read: Windows did not report it");
        var value = row.Value("value");
        return row.No("writable") ? Look.Off(row.Text("why") ?? NoWhy) with { Value = value } : Look.Of(value);
    }
    public static Write SetMulti(string key)
        => Write.Verb("sysmulti.set", v => new JsonObject { ["key"] = key, ["value"] = v.Node }, a => a.Value("value"));

    public static ToggleRow Toggle(string id, string key, string label, string? help = null)
        => new(id, label) { From = "multi", Help = help, Show = r => MultiLook(r, key), Write = SetMulti(key) };
    public static ChoiceRow Choice(string id, string key, string label, ChoiceStyle style, params Option[] options)
        => new(id, label) { From = "multi", Style = style, Options = options, Show = r => MultiLook(r, key), Write = SetMulti(key) };

    /// A feature of settings.mantle, or null: this Mantle has none by that name.
    public static Reading? FeatureOf(Readings r, string name) => r["mantle"].List("features").FirstOrDefault(f => f.Text("name") == name);

    /// A Mantle feature's own switch. On and unhealthy says why; resting for a game is a quiet line.
    public static ToggleRow Feature(string id, string feature, string label, string help) => new(id, label)
    {
        From = "mantle", ReadLead = "Mantle's features", Help = help, Write = Write.Feature(feature),
        Show = r =>
        {
            if (FeatureOf(r, feature) is not { } f) return Look.Off($"Mantle's {feature} feature is not installed") with { Value = false };
            var look = Look.Of(f.Yes("enabled"));
            var (tone, text) = Say.Feature(f);
            return tone switch { Tone.Warn => look with { Reason = text }, Tone.Info => look with { Info = text }, _ => look };
        },
    };

    /// A Mantle feature's own yes or no choice. It rests with the feature: while that is off, its switch above says so.
    public static ToggleRow FeatureChoice(string id, string feature, string key, string label, string help) => new(id, label)
    {
        From = "mantle", ReadLead = "Mantle's features", Help = help, Write = Write.FeatureOption(feature, key),
        Show = r =>
        {
            if (FeatureOf(r, feature) is not { } f) return Look.Hide;   // the row above says it is not installed
            return f.List("options").FirstOrDefault(o => o.Text("key") == key) is { } o
                ? Look.Of(o.Value("value")) with { Disabled = !f.Yes("enabled") } : Look.Off("This choice could not be read: Mantle did not list it");
        },
    };

    /// <summary>One of the switcher's options (<c>altTab</c>, <c>winKeys</c>). Its live reason is drawn only when the option is
    /// on and its keys are not Mantle's: while they are, the same field holds good news.</summary>
    public static ToggleRow Switcher(string id, string option, string label, string help, string lead) => new(id, label)
    {
        From = "mantle", ReadLead = lead, Help = help,
        Write = Write.Command("settings.switcher", v => new JsonObject { [option] = v.On }, a => a.Value("switcher." + option)),
        Show = r =>
        {
            var s = r["mantle"].At("switcher");
            if (!s.Has(option)) return Look.Off($"{lead} could not be read: {s.Text("reason") ?? "Mantle did not report them"}");
            var on = s.Yes(option);
            return Look.Of(on) with { Reason = on && s.No(option + "Live") ? s.Text(option + "Reason") ?? "Windows has these keys right now" : null };
        },
    };

    public const string NoWhy = "Windows gave no reason";
    /// Kit words for a reading that failed, for the rows that say it themselves.
    public static string Could(string lead, Reading r) => PlainWords.Of($"{lead} could not be read: {r.Reason}") ?? lead;
    public static string OrDash(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s;
    /// A row that only tells: what it is, and why it cannot be changed here.
    public static StatusRow Tells(string id, string label, string from, string lead, Func<Reading, Look> show)
        => new(id, label) { From = from, ReadLead = lead, Show = r => { var l = show(r[from]); return l.Tone == null ? l with { Tone = Tone.Info } : l; } };
}
