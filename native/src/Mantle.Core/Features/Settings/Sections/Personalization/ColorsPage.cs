using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Personalization > Colors (personalization.js renderColors, mantleLook, lookSync). The glass has the new look's
/// two settings, Dim and the brightness check; blur and panel opacity went with the old glass.</summary>
[PageOf("personalization")]
public static class ColorsPage
{
    const string P = "personalization.colors.";
    const string Lead = "Windows' colours", LookLead = "Mantle's shared look";
    const double Dim = 0.20;
    const int Hue = 212;
    static readonly Option[] LightDark = [new("light", "Light"), new("dark", "Dark")];

    public static PageDef Page => new("colors", "Colors")
    {
        Order = 20, Icon = "palette", Help = "Light and dark mode, accent colour, transparency",
        Reads =
        [
            Read.Command("theme", "theme.get") with { On = ["theme"] },
            Read.Command("look", "look.get") with { On = ["look"] },
            Read.Verb("colors", "perso.colors"),
        ],
        Groups =
        [
            new("Mantle",
                new ChoiceRow(P + "mantle-mode", "Mantle appearance")
                {
                    From = "theme", ReadLead = "Mantle's appearance", Help = "Light or dark for Mantle's own bar, panels and windows", Style = ChoiceStyle.Segmented,
                    Options = [.. LightDark, new("system", "Match Windows")],
                    Show = r => Mode(r["theme"]),
                    Write = new(async (p, v) =>
                    {
                        var x = await p.Road.CommandAsync("theme.set", new JsonObject { ["mode"] = v.Node }).ConfigureAwait(true);
                        if (Steps.Take(x) is not { Ok: true, DryRun: false } a) return Steps.Take(x);
                        return !IsMode(x.Text("mode")) ? Answer.No(NoMode) : a with { Value = IsMode(x.Text("value")) ? x.Value("value") : x.Value("mode") };
                    }),
                    Keywords = "dark mode light mode theme mantle appearance night match windows",
                }),
            new("Match Helm and Quartz",
                new ToggleRow(P + "look-sync", "Sync look with Helm and Quartz")
                {
                    From = "look", ReadLead = LookLead, Help = "Theme, accent and glass follow when you change them in any of the three",
                    Show = r => Bad(r) ?? Look.Of(r["look"].Yes("sync.on")),
                    Write = Send("look.sync", (_, v) => new JsonObject { ["on"] = v.On }, x => x.Yes("sync.on")),
                    Keywords = "look sync share match helm quartz theme accent glass apps together",
                },
                new StatusRow(P + "look-status", "Sync status")
                {
                    From = "look", ReadLead = LookLead, Show = r => Bad(r) ?? Status(r["look"]),
                    Keywords = "look sync status helm quartz shared in sync", SearchLabel = "Look sync status",
                },
                new StatusRow(P + "look-desktop", "Desktop wallpaper")
                {
                    From = "look", ReadLead = LookLead, Show = r => Bad(r) ?? Desktop(r["look"]),
                    Keywords = "desktop wallpaper background shared helm quartz windows wallpaper match sync", SearchLabel = "Shared desktop wallpaper",
                },
                new SliderRow(P + "glass-dim", "Dim")
                {
                    From = "look", ReadLead = LookLead, Min = 20, Max = 90, Unit = "%", Start = 20,
                    Show = r => Bad(r) ?? Shut(r["look"], Pct(r["look"].Num("glass.dim") ?? Dim)) with
                    {
                        Help = IsLight(r["look"]) ? "How white the bar's glass is" : "How dark the bar's glass is",
                        Info = ReadOnly(r["look"]) != null ? null : Perso.Join(Which(r["look"]), Raised(r["look"])),
                    },
                    Write = Send("look.glass", (p, v) => Glass(p, "dim", (v.Number ?? 20) / 100), x => Pct(x.Num("glass.dim") ?? Dim)),
                    Keywords = "glass tint dim bar darkness whiteness transparency see-through dark light look",
                },
                new ToggleRow(P + "glass-check", "Dim more over a bright wallpaper")
                {
                    From = "look", ReadLead = LookLead, Help = "Mantle checks how bright your wallpaper is and dims the glass further where words would be hard to read",
                    Show = r => Bad(r) ?? Shut(r["look"], !r["look"].No("glass.dimAuto")),
                    Write = Send("look.glass", (p, v) => Glass(p, "dimAuto", v.On), x => !x.No("glass.dimAuto")),
                    Keywords = "brightness check automatic dim glass wallpaper readable",
                },
                new ButtonRow(P + "glass-reset", "Default glass")
                {
                    From = "look", ReadLead = LookLead, Text = "Reset glass", Help = "Dim 20%, and dim more over a bright wallpaper",
                    Show = r => Bad(r) ?? (ReadOnly(r["look"]) is { } ro ? Look.Off(ro)
                        : AtDefaults(r["look"]) ? new Look { Disabled = true, Info = "The glass is at its defaults (" + LookName(r["look"]) + " look)" } : new Look()),
                    Write = Send("look.glass", (p, _) => { var a = Glass(p, "dim", Dim); a["dimAuto"] = true; return a; }, null),
                    Keywords = "glass reset default blur tint transparency", SearchLabel = "Reset glass",
                },
                new ChoiceRow(P + "accent-mode", "Accent")
                {
                    From = "look", ReadLead = LookLead, Help = "Mantle's own accent, or one hue for all three apps", Style = ChoiceStyle.Segmented,
                    Options = [new("own", "Mantle's own"), new("custom", "Custom hue")],
                    Show = r => Bad(r) ?? Shut(r["look"], Own(r["look"]) ? "own" : "custom") with { Data = new AccentData(), Info = r["look"].Text("theme") == "light" ? "Applies to the dark look; light keeps its own colours" : null },
                    Write = Send("look.accent", (p, v) => new JsonObject { ["hue"] = v.Text == "own" ? null : (int)(p.Readings.ValueOf(P + "accent-hue").Number ?? Hue) }, x => Own(x) ? "own" : "custom"),
                    Keywords = "accent hue colour color custom mantle helm quartz look sync", SearchLabel = "Mantle accent",
                },
                new SliderRow(P + "accent-hue", "Accent hue")
                {
                    From = "look", ReadLead = LookLead, Help = "Around the colour wheel: 0° red, 120° green, 240° blue", Max = 360, Unit = "°", Start = Hue,
                    Show = r => Bad(r) ?? (Shut(r["look"], Own(r["look"]) ? r.ValueOf(P + "accent-hue") is { IsNone: false } was ? was : Hue : r["look"].Value("accent.hue")) is var l && Own(r["look"]) && !l.Disabled
                        ? l with { Disabled = true, Info = "Pick Custom hue to choose one" } : l),
                    Write = Send("look.accent", (_, v) => new JsonObject { ["hue"] = (int)Math.Round(v.Number ?? Hue) }, x => x.Value("accent.hue")),
                    Keywords = "accent hue colour color wheel custom helm quartz",
                }),
            new((string?)null, new NoteRow(P + "note", "The modes and colours below are Windows' own, for Windows and your apps. Mantle's look is the setting above (Match Windows follows your app mode)")),
            new("Mode",
                new ChoiceRow(P + "mode", "Choose your mode")
                {
                    From = "colors", ReadLead = Lead, Help = "Light or dark for Windows and your apps together", Style = ChoiceStyle.Segmented, Options = [.. LightDark, new("custom", "Custom")],
                    Show = r => Win(r, On(r, "systemLight") != On(r, "appsLight") ? "custom" : On(r, "systemLight") ? "light" : "dark"),
                    Write = Perso.Again(Both), Keywords = "dark mode light mode theme night", Uris = ["ms-settings:colors"],
                },
                new ChoiceRow(P + "windows-mode", "Choose your default Windows mode")
                {
                    From = "colors", ReadLead = Lead, Style = ChoiceStyle.Segmented, Options = LightDark, Show = r => Win(r, On(r, "systemLight") ? "light" : "dark"),
                    Write = Perso.Set("systemLight", v => v.Text == "light", Word), Keywords = "dark light windows mode",
                },
                new ChoiceRow(P + "apps-mode", "Choose your default app mode")
                {
                    From = "colors", ReadLead = Lead, Style = ChoiceStyle.Segmented, Options = LightDark, Show = r => Win(r, On(r, "appsLight") ? "light" : "dark"),
                    Write = Perso.Set("appsLight", v => v.Text == "light", Word), Keywords = "dark light app mode",
                },
                Flag("transparency", "transparency", "Transparency effects", "Windows and surfaces appear translucent", null, "transparent translucent acrylic mica")),
            new("Accent colour",
                Flag("auto-accent", "autoAccent", "Accent colour: automatic", "Windows picks the accent from its background picture", "Windows looks at its OWN background, not Mantle's wallpaper", "automatic accent color colour"),
                new StatusRow(P + "accent", "Accent colour")
                {
                    From = "colors", ReadLead = Lead, Keywords = "accent color colour highlight",
                    Show = r => new Look
                    {
                        Value = r["colors"].Text("accent") ?? "Windows' default", Reason = Locked(r) ?? (r["colors"].Has("accent") ? null : r["colors"].Text("accentWhy")),
                        Help = On(r, "autoAccent") ? "Automatic: Windows picked it from its background; choosing one below turns automatic off" : "Pick one of Windows' colours or type your own",
                    },
                },
                new ThemeCardsRow(P + "swatches", "Windows accent colours")
                {
                    From = "colors", ReadLead = Lead,
                    Show = r => Win(r, r["colors"].Value("accent")) with { Data = new TilesData([.. r["colors"].List("swatches").Select(x => x.Text("") ?? "").Select(hex => new Tile(hex, "Accent " + hex) { Colours = [hex] })]) },
                    Write = Perso.Set("accent"),
                },
                new TextRow(P + "custom", "Custom colour")
                {
                    From = "colors", ReadLead = Lead, Help = "Any colour like #0078D4", Placeholder = "#0078D4", Show = r => Win(r, null),
                    Write = Perso.Typed("perso.set", s => Perso.Pair("accent", s.ToUpperInvariant()), 15000), Keywords = "custom accent color colour hex",
                },
                Flag("accent-start", "accentOnStart", "Show accent colour on Start and taskbar", null, "Mantle replaces Start and the taskbar, so this colours only Windows' own, hidden ones", "accent start taskbar"),
                Flag("accent-titlebars", "accentOnTitleBars", "Show accent colour on title bars and window borders", null, null, "accent title bar window border")),
        ],
    };

    // ---- Windows' colours ----

    static bool On(Readings r, string key) => r["colors"].Yes("values." + key + ".on");
    static string? Locked(Readings r) => r["colors"].Text("locked") is { Length: > 0 } why ? Perso.ReadOnly(why) : null;
    static Look Win(Readings r, Val? value) => new() { Value = value, Disabled = Locked(r) != null, Reason = Locked(r) };
    static Val Word(Val light) => light.On ? "light" : "dark";

    static ToggleRow Flag(string id, string key, string label, string? help, string? info, string keywords) => new(P + id, label)
    {
        From = "colors", ReadLead = Lead, Help = help, Keywords = keywords, Show = r => Win(r, On(r, key)) with { Info = info }, Write = Perso.Set(key),
    };

    static async Task<Answer> Both(PageRun p, Val v)
    {
        if (v.Text == "custom") return Answer.Now(v);
        var a = await Perso.SetAsync(p, "systemLight", v.Text == "light").ConfigureAwait(true);
        if (!Steps.Took(a)) return a;
        var b = await Perso.SetAsync(p, "appsLight", v.Text == "light").ConfigureAwait(true);
        return b.Ok ? Answer.Now(v) : b;
    }

    // ---- Mantle's light and dark ----

    const string NoMode = "Mantle answered without a mode";
    static bool IsMode(string? m) => m is "light" or "dark" or "system";

    static Look Mode(Reading t)
    {
        if (!IsMode(t.Text("mode"))) return Look.Off("Mantle's appearance could not be read: " + NoMode);
        var windows = t.Text("windows");
        var follow = t.Text("mode") != "system" ? null
            : windows is "light" or "dark" ? "Following Windows: " + windows + " right now"
            : "Following Windows, but its mode could not be read (" + (Perso.Said(t.Text("windowsWhy")) ?? Perso.NoReason) + "), so Mantle shows " + (t.Text("theme") == "dark" ? "dark" : "light");
        return new Look { Value = t.Value("mode"), Info = Perso.Join(follow, Perso.Said(t.Text("pinned")), Perso.Said(t.Text("note"))) };
    }

    // ---- the shared look ----

    static bool IsView(Reading v) => v.Has("sync") && v.Num("glass.dim") != null && v.Has("accent");
    static Look? Bad(Readings r) => IsView(r["look"]) ? null : Look.Off(LookLead + " could not be read: Mantle answered without the shared look");

    static Write Send(string command, Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back) => new(async (p, v) =>
    {
        var x = await p.Road.CommandAsync(command, args(p, v)).ConfigureAwait(true);
        var a = Steps.Take(x, back);
        return Steps.Took(a) && !IsView(x) ? Answer.No("Mantle answered without the shared look") : a;
    });

    static bool IsLight(Reading v) => (v.Text("glassLook") ?? v.Text("theme")) == "light";
    static string LookName(Reading v) => IsLight(v) ? "light" : "dark";
    static JsonObject Glass(PageRun p, string key, JsonNode value) => new() { ["look"] = LookName(p.Readings["look"]), [key] = value };
    static double Pct(double d) => Math.Round(d * 100, MidpointRounding.AwayFromZero);
    static bool Own(Reading v) => v.Num("accent.hue") == null;
    static bool AtDefaults(Reading v) => Math.Abs((v.Num("glass.dim") ?? Dim) - Dim) < 0.005 && !v.No("glass.dimAuto");

    static string? SyncWhy(Reading v) => v.Text("sync.state") is "ok" or "off" ? null : Perso.Said(v.Text("sync.reason")) ?? Perso.NoReason;
    static string? ReadOnly(Reading v) => v.Text("sync.state") == "newer" ? Perso.ReadOnly(Perso.Said(v.Text("sync.reason")) ?? "a newer Helm or Quartz wrote the shared look") : null;
    static Look Shut(Reading v, Val value) => new() { Value = value, Disabled = ReadOnly(v) != null, Reason = ReadOnly(v) };

    static string Which(Reading v) => IsLight(v)
        ? "Editing the light look (Mantle is light now). In dark these edit the dark look"
        : "Editing the dark look (Mantle is dark now). In light these edit the light look";

    /// The shared darkening went above the slider so words can be read: which part, to what, and why.
    static string? Raised(Reading v)
    {
        if (!v.Yes("sync.on") || !v.Yes("guard.ok") || v.Num("glass.dim") is not { } dim) return null;
        if (!IsLight(v)) return v.Num("guard.alpha") is { } a && a > dim + 0.005 ? "Top bar raised to " + Pct(a) + "% over this wallpaper so text stays readable (Helm and Quartz use the same)" : null;
        return v.Yes("guard.light.ok") && v.Num("guard.light.alpha") is { } w && w > dim + 0.005
            ? "Helm's and Quartz's top strips raised to " + Pct(w) + "% white over this wallpaper so text stays readable (Mantle's light top bar keeps its own frost)" : null;
    }

    static string? Failed(Reading v, string part, string none) => v.No(part + ".ok") ? Perso.Said(v.Text(part + ".reason")) ?? none : null;

    static Look Status(Reading v)
    {
        const string none = "Mantle did not say why";
        string text = Perso.Said(v.Text("sync.text")) ?? (v.Yes("sync.on") ? "On" : "Off"), state = v.Text("sync.state") ?? "";
        string? why = SyncWhy(v), guard = Failed(v, "guard", none), light = v.Yes("guard.ok") ? Failed(v, "guard.light", none) : null, lk = Failed(v, "lock", "Windows did not say why");
        var worry = why != null || guard != null || light != null || lk != null;
        return new Look
        {
            Value = text, Tone = worry ? Tone.Warn : state == "ok" ? Tone.Ok : Tone.None,
            Help = v.Yes("guard.ok") ? Perso.Join(Perso.Said(v.Text("guard.text")), v.Yes("guard.light.ok") && v.Num("guard.light.alpha") is { } w ? "Light top band: white " + Pct(w) + "% for Helm and Quartz" : null) : null,
            Reason = Perso.Join(why != null && !text.Contains(why, StringComparison.Ordinal) ? why : null, guard == null ? null : "Top-band darkening not shared: " + guard,
                light == null ? null : "Light top band not shared: " + light, lk == null ? null : "Lock screen not changed: " + lk),
        };
    }

    static Look Desktop(Reading v)
    {
        string? d = Failed(v, "desktop", "Mantle did not say why"), w = Failed(v, "windows", "Windows did not say why");
        return new Look
        {
            Value = Perso.Said(v.Text("desktop.text")) ?? "Not shared", Tone = d != null ? Tone.Warn : Tone.None,
            Help = Perso.Join(Perso.Said(v.Text("windows.text")), Perso.Said(v.Text("lock.text"))), Reason = Perso.Join(d, w == null ? null : "Windows' wallpaper: " + w),
        };
    }
}
