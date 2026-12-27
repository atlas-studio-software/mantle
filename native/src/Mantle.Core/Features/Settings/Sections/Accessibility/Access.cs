using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>What every Accessibility page is made of (accessibility.js pageOf): one reading answers all of them, each row is
/// bound to one key in it, and each kind of row says the same things when it cannot be used.</summary>
static class Access
{
    public static Read[] Reads => [Read.Verb("access", "access.settings", 10000)];
    const string Lead = "These settings", From = "access";

    static Write Set(string key) => Write.Verb("access.set", v => new JsonObject { ["key"] = key, ["value"] = v.Node }, a => a.Value("now"),
        key == "contrastTheme" ? 30000 : 10000) with { AgainMs = [300] };   // a contrast theme repaints every window first

    static string? Unread(Reading v) => !v.Has("value") && v.Text("why") is { Length: > 0 } why ? "Could not be read: " + why : null;
    static string? ReadOnly(Reading v) => v.Text("readOnly") is { Length: > 0 } why ? "Read only here: " + why : null;

    /// <summary>The setting's row: off with its reason while Windows cannot say it or this account may not change it.</summary>
    static Func<Readings, Look> Setting(string key, Func<Reading, Look, Look>? more = null) => r =>
    {
        if (!r[From].Has("values." + key)) return Look.Off("Windows did not report this setting");
        var v = r[From].At("values." + key);
        string? why = ReadOnly(v) ?? Unread(v);
        var look = new Look { Value = v.Has("value") ? v.Value("value") : null, Disabled = why != null, Reason = why };
        return more?.Invoke(v, look) ?? look;
    };

    public static ToggleRow Toggle(string key, string id, string label, string? help, string words, string? uri = null, string? search = null, string? info = null) => new(id, label)
    {
        Help = help, From = From, ReadLead = Lead, Keywords = words, SearchLabel = search, Uris = Links(uri), Write = Set(key),
        Show = Setting(key, (_, look) => look with { Info = info }),
    };

    public static ChoiceRow Choice(string key, string id, string label, string help, IReadOnlyList<Option> options, string words, string? uri = null, string? search = null,
        Func<Reading, Look, Look>? more = null) => new(id, label)
    {
        Help = help, From = From, ReadLead = Lead, Keywords = words, SearchLabel = search, Uris = Links(uri), Write = Set(key), Options = options, Style = ChoiceStyle.Dropdown,
        Show = Setting(key, more),
    };

    public static SliderRow Slider(string key, string id, string label, string help, double min, double max, string words, string? uri = null, string? search = null) => new(id, label)
    {
        Help = help, From = From, ReadLead = Lead, Keywords = words, SearchLabel = search, Uris = Links(uri), Write = Set(key), Min = min, Max = max, Show = Setting(key),
    };

    public static NumberRow Number(string key, string id, string label, string help, double min, double max, string words, string? search = null) => new(id, label)
    {
        Help = help, From = From, ReadLead = Lead, Keywords = words, SearchLabel = search, Write = Set(key), Min = min, Max = max, Show = Setting(key),
    };

    /// <summary>A value Windows keeps to itself: said in words, with why it is only read here.</summary>
    public static StatusRow Status(string key, string id, string label, string help, Func<Reading, Readings, string> say, string words, string? uri = null, string? search = null) => new(id, label)
    {
        Help = help, From = From, ReadLead = Lead, Keywords = words, SearchLabel = search, Uris = Links(uri),
        Show = r =>
        {
            if (!r[From].Has("values." + key)) return Look.Off("Windows did not report this setting");
            var v = r[From].At("values." + key);
            string? unread = Unread(v);
            return new Look { Value = unread != null ? "—" : say(v, r), Tone = Tone.Info, Info = ReadOnly(v), Reason = unread };
        },
    };

    public static string OnOff(Reading v) => On(v) is { } on ? on ? "On" : "Off" : "Not reported";
    static bool? On(Reading v) => v.Yes("value") || v.Num("value") == 1 ? true : v.No("value") || v.Num("value") == 0 ? false : null;

    /// <summary>Starts one of Windows' own tools; while it runs the button says so and how to close it.</summary>
    public static ButtonRow Tool(string tool, string id, string label, string help, string running, string words, string? uri = null) => new(id, label)
    {
        Text = "Start", Help = help, From = From, ReadLead = Lead, Keywords = words, Uris = Links(uri),
        Show = r =>
        {
            if (!r[From].Has("tools." + tool)) return Look.Off("Windows did not report this tool");
            var t = r[From].At("tools." + tool);
            string? why = t.Text("why") is { Length: > 0 } w ? w : null;
            bool on = t.Yes("running");
            return new Look { Text = on ? "Running" : "Start", Disabled = !t.Yes("present") || on || why != null, Reason = why, Info = on ? running : null };
        },
        Write = Start(tool, label),
    };

    static Write Start(string tool, string label)
    {
        var w = Write.Verb("access.start", _ => new JsonObject { ["tool"] = tool }, timeoutMs: 10000) with { AgainMs = [1500] };
        return w with
        {
            Run = async (p, v) =>
            {
                var a = await w.Run(p, v).ConfigureAwait(true);
                return a.Ok && !a.DryRun ? a with { Note = label + " is starting" } : a;
            },
        };
    }

    public static Option[] Percents(params int[] of) => of.Select(n => new Option(n, n + "%")).ToArray();
    static string[] Links(string? uri) => uri == null ? [] : ["ms-settings:" + uri];
}
