using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Gaming (ui/settings/sections/gaming.js): Game Bar, captures, Windows' Game Mode and Mantle's.</summary>
[Section]
public static class GamingSection
{
    public static SectionDef Section => new("gaming", "Gaming")
    {
        Icon = "game", Order = 80, Help = "Game Bar, captures, Game Mode", Keywords = "gaming games xbox game bar captures game mode recording",
    };
}

/// <summary>A row over one of Windows' game settings (gaming.js: every value goes the same way).</summary>
static class Game
{
    public const string Lead = "Game settings";
    public static Read Source => Read.Verb("game", "gaming.get");

    static Write Set(string key) => Write.Verb("gaming.set", v => new() { ["key"] = key, ["value"] = v.Node }, r => r.Value("now"), 8000) with { AgainMs = [300] };

    /// <param name="gate">The setting this one hangs on, and its label: greyed while that is off, as in Windows.</param>
    /// <param name="more">What else a toggle says while nothing blocks it.</param>
    public static ToggleRow Toggle(string id, string key, string label, string help, string words, (string Key, string Label)? gate = null, Func<Reading, Look, Look>? more = null) => new(id, label)
    {
        From = "game", ReadLead = Lead, Help = help, Keywords = words, Write = Set(key),
        Show = r =>
        {
            var v = r["game"].At("values." + key);
            var look = Look.Of(v.Yes("on")) with { Info = v.Yes("set") ? null : "Not set yet: Windows treats it as " + (v.Yes("on") ? "on" : "off") };
            return Stopped(r["game"], key, gate) is { } no ? no with { Value = v.Yes("on") } : more?.Invoke(r["game"], look) ?? look;
        },
    };

    public static ChoiceRow Choice(string id, string key, string label, string help, string words, ChoiceStyle style, (string Key, string Label)? gate = null) => new(id, label)
    {
        From = "game", ReadLead = Lead, Help = help, Keywords = words, Style = style, Write = Set(key),
        Show = r =>
        {
            var v = r["game"].At("values." + key);
            bool custom = v.Text("value") == "custom";
            var options = v.List("options").Select(o => new Option(o.Value("value"), o.Text("label") ?? "")).ToList();
            if (custom) options.Add(new("custom", "Custom (set by another program)"));
            var look = new Look
            {
                Value = v.Value("value"), Options = options,
                Info = custom ? "Custom: " + (v.Some("why") ?? "not one of Windows' choices") : null,
            };
            return Stopped(r["game"], key, gate) is { } no ? no with { Value = look.Value, Options = options } : look;
        },
    };

    static Look? Stopped(Reading game, string key, (string Key, string Label)? gate)
    {
        if (!game.Has("values." + key)) return Look.Off("Windows did not report this setting");
        if (game.Some($"values.{key}.locked") is { } locked) return Look.Off(Perso.ReadOnly(locked));
        return gate is { } g && !game.Yes($"values.{g.Key}.on") ? new Look { Disabled = true, Info = $"Read only while \"{g.Label}\" is off, as in Windows" } : null;
    }
}
