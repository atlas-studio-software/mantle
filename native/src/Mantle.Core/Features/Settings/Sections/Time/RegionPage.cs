using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Time &amp; language > Language &amp; region (ui/settings/sections/time.js regionPage). The languages are shown, not
/// changed: Windows' language profile API is not wired in the sidecar.</summary>
[PageOf("time")]
public static class RegionPage
{
    const string P = "time.region.", Lead = "The regional format", Languages = "The languages", ReadOnly = "Read only here: ";

    static readonly (string Key, string Row, string Label, string Words)[] Formats =
    [
        ("firstDayOfWeek", "firstDay", "First day of week", "week start monday sunday"),
        ("shortDate", "shortDate", "Short date", "date format"),
        ("longDate", "longDate", "Long date", "date format"),
        ("shortTime", "shortTime", "Short time", "time format 24 hour 12 hour clock"),
        ("longTime", "longTime", "Long time", "time format seconds 24 hour"),
        ("measure", "measure", "Measurement system", "metric imperial us units"),
    ];
    static readonly (string Key, string Label)[] Samples =
    [
        ("shortDate", "Short date"), ("longDate", "Long date"), ("shortTime", "Short time"), ("longTime", "Long time"), ("number", "Number"),
        ("currency", "Currency"), ("firstDay", "First day of week"), ("measure", "Measurement system"), ("calendar", "Calendar"),
    ];

    public static PageDef Page => new("region", "Language & region")
    {
        Order = 20, Icon = "globe", Help = "Display language, country or region, regional format",
        Reads =
        [
            Read.Verb("region", "sysregion.get", 10000),
            Read.Verb("lists", "sysregion.lists", 20000),
            Read.Verb("lang", "syslang.get", 10000),
            Read.Verb("preview", "sysregion.preview", args: p => new JsonObject { ["locale"] = p.Readings.ValueOf(P + "previewAs").Text }) with { When = Other },
        ],
        Groups =
        [
            new("Language",
                new StatusRow(P + "display", "Windows display language")
                {
                    From = "lang", ReadLead = Languages, Keywords = "display language ui language interface", Uris = ["ms-settings:regionlanguage"],
                    Show = r =>
                    {
                        var d = r["lang"].At("display");
                        return new Look
                        {
                            Value = Or(d.Text("name"), d.Text("now")), Reason = d.Has("reason") ? ReadOnly + d.Text("reason") : null,
                            Info = d.Text("pending") is { Length: > 0 } next && next != d.Text("now") ? $"Changes to {next} at your next sign-in" : null,
                        };
                    },
                },
                new ListRow(P + "languages", "Preferred languages")
                {
                    From = "lang", ReadLead = Languages, Keywords = "languages keyboard layout language list", Empty = "No preferred languages",
                    Show = r => new Look
                    {
                        Reason = r["lang"].List("languages").Count == 0 ? r["lang"].Text("languagesReason") : null,
                        Items = r["lang"].List("languages").Select((l, i) => new ListItem(HashKey.Of(l.Text("tag") ?? ""), Or(l.Text("name"), l.Text("tag")))
                        {
                            Value = i == 0 ? "First choice" : null,
                            Help = l.List("keyboards") is { Count: > 0 } k ? "Keyboards: " + string.Join(", ", k.Select(x => x.Text("name"))) : "No keyboards listed",
                        }).ToArray(),
                    },
                },
                new NoteRow(P + "languagesWhy", "")
                {
                    From = "lang", ReadLead = Languages, Show = r => r["lang"].Text("orderReason") is { Length: > 0 } why ? new Look { Label = ReadOnly + why } : Look.Hide,
                },
                new ButtonRow(P + "addLanguage", "Add a language")
                {
                    From = "lang", ReadLead = Languages, Text = "Add a language", Keywords = "language pack install language",
                    Show = r => Look.Off(ReadOnly + (r["lang"].Text("addReason") ?? "no reason came back")),
                }),
            new("Region",
                new ChoiceRow(P + "country", "Country or region")
                {
                    From = "region", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Help = "Windows and apps might use it to give you local content",
                    Keywords = "country region location home location geo",
                    Show = r =>
                    {
                        var g = r["region"].At("geo");
                        var all = Listed(r["lists"].List("geos"), "geo", g.Text("code"), g.Text("name"));
                        return new Look { Value = g.Value("code"), Options = all, Disabled = all.Count == 0 || g.Text("code") is not { Length: > 0 }, Reason = g.Text("reason") ?? NoLists(r) };
                    },
                    Write = Change("sysregion.setGeo", v => new JsonObject { ["geo"] = v.Node }),
                },
                new ChoiceRow(P + "format", "Regional format")
                {
                    From = "region", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Help = "Windows and some apps format dates and times with it",
                    Keywords = "locale culture format region format", Uris = ["ms-settings:regionformatting"],
                    Show = r =>
                    {
                        var why = r["region"].Text("locale.reason");
                        return new Look { Value = r["region"].Value("locale.name"), Options = Locales(r), Disabled = why != null || !r["lists"].Ok, Reason = NoLists(r) ?? (why == null ? null : ReadOnly + why) };
                    },
                    Write = SetLocale,
                }),
            new("Preview",
            [
                new ChoiceRow(P + "previewAs", "Preview a regional format")
                {
                    From = "region", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Help = "See how another format writes dates, times, numbers and money; nothing changes",
                    Keywords = "preview format example", Write = Write.Keep("preview"),
                    Show = r => new Look { Value = r["region"].Value("locale.name"), Options = Locales(r), Disabled = !r["lists"].Ok, Reason = NoLists(r) },
                },
                new StatusRow(P + "preview", "Showing")
                {
                    From = "region", ReadLead = Lead,
                    Show = r => TestOf(r) is { } test ? new Look { Value = Named(r, test.Locale) + " (a test run: shown, not applied)", Tone = Tone.Info }
                        : !Other(r) ? new Look { Value = "Your regional format now", Tone = Tone.Info }
                        : r["preview"] is { Ok: false, IsWaiting: false } bad ? new Look { Value = "—", Reason = $"This format could not be shown: {bad.Reason}", Tone = Tone.Warn }
                        : new Look { Value = Or(r["preview"].Text("display"), Named(r, r.ValueOf(P + "previewAs").Text)), Tone = Tone.Info },
                },
                .. Samples.Select(s => new StatusRow(P + "preview." + s.Key, s.Label)
                {
                    From = "region", ReadLead = Lead,
                    Show = r => new Look { Value = Or((TestOf(r)?.Answer ?? (Other(r) ? r["preview"] : r["region"])).Text("preview." + s.Key)) },
                }),
            ]),
            new("Regional format",
            [
                .. Formats.Select(f => new ChoiceRow(P + f.Row, f.Label)
                {
                    From = "region", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Keywords = f.Words, Show = r => Format(r["region"].At("formats." + f.Key)),
                    Write = Change("sysregion.setFormat", v => new JsonObject { ["key"] = f.Key, ["value"] = v.Node }),
                }),
                new ButtonRow(P + "reset", "Reset formats")
                {
                    From = "region", ReadLead = Lead, Text = "Reset", Help = "Every format back to the regional format's own", Keywords = "default formats custom formats",
                    Show = r =>
                    {
                        int n = r["region"].List("overrides").Count;
                        return new Look
                        {
                            Disabled = n == 0 || r["region"].Has("locale.reason"), Reason = r["region"].Text("locale.reason") is { } why ? ReadOnly + why : null,
                            Info = n == 0 ? "No custom formats: every format is the regional format's own" : Say.Plural(n, "custom format") + " (resetting also re-applies the regional format)",
                        };
                    },
                    Write = Write.Verb("sysregion.setLocale", (p, _) => new JsonObject { ["locale"] = p.Readings["region"].Text("locale.name") }) with { AgainMs = [400] },
                },
            ]),
            new("Administrative language settings",
                new StatusRow(P + "systemLocale", "Language for non-Unicode programs")
                {
                    From = "region", ReadLead = Lead, Keywords = "system locale administrative language beta utf-8",
                    Show = r => new Look
                    {
                        Value = Or(r["region"].Text("systemLocale.display"), r["region"].Text("systemLocale.name")),
                        Reason = ReadOnly + (r["region"].Text("systemLocale.reason") ?? "no reason came back"),
                    },
                }),
        ],
    };

    static string Or(params string?[] words) => words.FirstOrDefault(w => !string.IsNullOrEmpty(w)) ?? "—";
    static Write Change(string verb, Func<Val, JsonObject> args) => Write.Verb(verb, args, r => r.Value("now")) with { AgainMs = [400] };
    static string? NoLists(Readings r) => r["lists"] is { Ok: false, IsWaiting: false } bad ? $"The lists of formats and regions could not be read: {bad.Reason}" : null;
    static string Named(Readings r, string? locale) => Or(Locales(r).FirstOrDefault(o => o.Value.Text == locale)?.Label, locale);

    // ---- a test run changes nothing, so the preview shows what the format would have done, until another one is looked at ----

    sealed record Tried(string Locale, Reading Answer, string? LookedAt);
    static readonly ConditionalWeakTable<Readings, Tried> InTest = new();
    static Tried? TestOf(Readings r)
    {
        if (!InTest.TryGetValue(r, out var t)) return null;
        if (t.LookedAt == r.ValueOf(P + "previewAs").Text) return t;
        InTest.Remove(r);
        return null;
    }
    static Write SetLocale => new(async (p, v) =>
    {
        var r = await p.Road.ChangeAsync("sysregion.setLocale", new JsonObject { ["locale"] = v.Node }, 20000).ConfigureAwait(true);
        var a = Write.Take(r, x => x.Value("now"));
        if (a.DryRun && r.Has("preview")) InTest.AddOrUpdate(p.Readings, new(v.Text ?? "", r, p.Readings.ValueOf(P + "previewAs").Text));
        else InTest.Remove(p.Readings);
        return a;
    }) { AgainMs = [400] };

    /// Another format than the PC's own is looked at.
    static bool Other(Readings r) => r["region"].Ok && r.ValueOf(P + "previewAs").Text is { Length: > 0 } picked && picked != r["region"].Text("locale.name");
    static IReadOnlyList<Option> Locales(Readings r) => Listed(r["lists"].List("locales"), "locale", r["region"].Text("locale.name"), r["region"].Text("locale.display"));

    /// Windows' list, with the PC's own first when the list has not got it.
    static IReadOnlyList<Option> Listed(IReadOnlyList<Reading> list, string key, string? own, string? name)
    {
        var all = list.Select(x => new Option(x.Value(key), Or(x.Text("name"), x.Text(key)))).ToList();
        if (!string.IsNullOrEmpty(own) && all.All(o => o.Value.Text != own)) all.Insert(0, new Option(own, Or(name, own)));
        return all;
    }

    static Look Format(Reading f)
    {
        if (!f.Has("")) return Look.Off("Windows did not report this format");
        var options = f.List("options").Select(o => (Value: o.Value("value"), Label: Or(o.Text("label"), o.Text("value")))).ToArray();
        var own = f.Value("default");
        return new Look
        {
            Value = f.Value("value"), Disabled = f.Has("reason"), Reason = f.Text("reason"),
            // two formats that look the same right now (21:14) are told apart by their pattern
            Options = options.Select(o => new Option(o.Value, options.Count(x => x.Label == o.Label) > 1 ? $"{o.Label}  ({o.Value})" : o.Label)).ToArray(),
            Info = f.Yes("override") ? "Custom: the regional format's own is " + (options.FirstOrDefault(o => o.Value == own).Label ?? own.ToString()) : null,
        };
    }
}
