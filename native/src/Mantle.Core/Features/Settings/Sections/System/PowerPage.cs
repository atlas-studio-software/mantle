using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Power &amp; battery (ui/settings/sections/system.js renderPower). The example page of
/// docs/lanes/settings-kit.md: every part of it is data, and the kit does the rest.</summary>
[PageOf("system")]
public static class PowerPage
{
    static readonly TimeSpan Pace = TimeSpan.FromSeconds(10);

    public static PageDef Page => new("power", "Power & battery")
    {
        Order = 40, Icon = "power", Help = "Sleep, battery usage, energy saver", Replaces = ["power"],
        Reads =
        [
            Read.Verb("power", "syspower.get") with { Every = Pace },
            Read.Command("mode", "powermode.get") with { Every = Pace, On = ["powermode.state"] },
            Read.Command("battery", "battery.get") with { Every = Pace, On = ["battery"] },
            Read.Command("game", "gamemode.state") with { On = ["gamemode.state"] },
        ],
        Groups =
        [
            new("Power",
                new ChoiceRow("power.mode", "Power mode")
                {
                    From = "mode", ReadLead = "The power mode", Help = "How Windows trades battery life for speed", Style = ChoiceStyle.Segmented,
                    Options = [new("efficiency", "Best power efficiency"), new("balanced", "Balanced"), new("performance", "Best performance")],
                    Show = r => Mode(r["mode"]),
                    Write = Write.Command("powermode.set", v => new JsonObject { ["mode"] = v.Node }, r => InForce(r.At("state"))),
                    Keywords = "performance efficiency balanced", Uris = ["ms-settings:powersleep"],
                },
                new StatusRow("power.saver", "Energy saver")
                {
                    From = "mode", ReadLead = "Energy saver",
                    Show = r => r["mode"].Yes("saver") ? new Look { Value = "On: Windows is saving power", Tone = Tone.Warn } : new Look { Value = "Off", Tone = Tone.Ok },
                    Keywords = "battery saver", Uris = ["ms-settings:batterysaver"],
                },
                new ChoiceRow("system.power.saverAt", "Turn energy saver on automatically at")
                {
                    From = "power", Help = "On battery. \"Always\" keeps it on whenever the PC is unplugged", Style = ChoiceStyle.Dropdown,
                    Show = r => !HasBattery(r) ? Look.Hide : Side(r, "saverAt", "dc") with { Options = SaverAt(r["power"].At("settings.saverAt"), "dc") },
                    Write = Set("saverAt", "dc", v => v, a => a.Value("dc")),
                    Keywords = "battery saver threshold percent", SearchLabel = "Turn energy saver on automatically",
                },
                new ToggleRow("system.power.saverAlways", "Always use energy saver")
                {
                    From = "power", Help = "Plugged in too: energy saver never turns off",
                    Show = r => Side(r, "saverAt", "ac") with { Value = r["power"].Num("settings.saverAt.ac.value") == 100 && r["power"].Num("settings.saverAt.dc.value") == 100 },
                    Write = Set("saverAt", "both", v => v.On ? 100 : 0, a => a.Num("ac") == 100),
                },
                new SliderRow("system.power.saverBrightness", "Screen brightness while energy saver is on")
                {
                    From = "power", Help = "100% leaves the screen as it is", Step = 5, Unit = "%",
                    Show = r => Side(r, "saverBrightness", "dc"),
                    Write = Set("saverBrightness", "both", v => v, a => a.Value("dc")),
                }),
            new("Battery",
                new StatusRow("power.battery", "Battery")
                {
                    From = "battery", ReadLead = "The battery", Keywords = "charge percent",
                    Show = r => new Look { Value = Battery(r["battery"]), Tone = Tone.Info },
                }),
            new("Screen, sleep and hibernate timeouts",
            [
                .. Both("screenOff", "Turn my screen off after", Timeouts, "ac", null, "screen timeout display off monitor"),
                .. Both("sleep", "Make my device sleep after", Timeouts, "ac", null, "sleep timeout standby"),
                .. Both("hibernate", "Make my device hibernate after", Timeouts, "ac", null, "hibernate timeout"),
            ]),
            new("Lid and power button controls",
            [
                .. Both("lid", "Closing the lid will make my PC", Choices, "dc", "Closing the lid", "lid close laptop"),
                .. Both("powerButton", "Pressing the power button will make my PC", Choices, "ac", "Pressing the power button", "power button"),
                .. Both("sleepButton", "Pressing the sleep button will make my PC", Choices, null, null, null),
            ]),
            new("Hibernation and start-up",
                new ToggleRow("system.power.hibernation", "Hibernation")
                {
                    From = "power", Help = "Saves your session to disk so the PC uses no power; needs a hibernation file",
                    Show = r => Look.Of(r["power"].Yes("hibernation.on")),
                    Write = Write.Elevated("system.hibernate", "turn hibernation on or off", v => new JsonObject { ["on"] = v.On }, a => a.Value("on")),
                    Keywords = "hiberfil hibernate",
                },
                new ToggleRow("system.power.fastStartup", "Fast start-up")
                {
                    From = "power", Help = "Shut down saves the system (not your apps) so the next start is quicker",
                    Show = r => r["power"].No("fastStartup.available")
                        ? Look.Off(r["power"].Text("fastStartup.why") ?? NoWhy) with { Value = r["power"].Yes("fastStartup.on") }
                        : Look.Of(r["power"].Yes("fastStartup.on")),
                    Write = Write.Elevated("system.fastStartup", "turn fast start-up on or off", v => new JsonObject { ["on"] = v.On }, a => a.Value("on")),
                    Keywords = "fast boot hiberboot",
                }),
            new("Game mode",
                new ButtonRow("power.gamemode", "Game mode")
                {
                    Text = "Game mode options", Show = r => Game(r["game"]),
                    Go = new Place("mantle", null, SettingsSearch.FeatureRow("gamemode")),
                }),
        ],
    };

    const string NoWhy = "Windows gave no reason";

    /// What Mantle's game mode is doing (settings.js:1047). The button works whatever this says.
    static Look Game(Reading g)
    {
        if (g.IsWaiting) return new() { Help = "Reading…" };
        if (!g.Ok) return new() { Reason = "Game mode could not be read: " + g.Reason };
        var watching = !g.No("watching");
        return new()
        {
            Help = g.No("enabled") ? "Switched off in Mantle"
                : g.Yes("on") ? "On" + (Say.Words(g, "game.file") is { } file ? " · " + file : "") + (g.Text("how") == "manual" ? " · turned on by hand" : "")
                : "Off · " + (!watching ? "games are not being watched" : g.Yes("auto") ? "turns on by itself when a game starts" : "turns on only by hand"),
            Reason = watching ? null : Say.Cap(Say.Words(g, "reason") ?? "Mantle gave no reason"),
        };
    }

    static bool HasBattery(Readings r) => r["power"].Yes("caps.battery");

    static Val InForce(Reading s) => s.Text("inForce") is { Length: > 0 } now ? now : s.Text("mode");
    static Look Mode(Reading m) => m.No("available") || m.No("settable")
        ? Look.Off(m.Text("reason") is { Length: > 0 } why ? why : "Windows will not let the power mode be set right now") with { Value = InForce(m) }
        : Look.Of(InForce(m));

    static string Battery(Reading b) => Say.NoBattery(b) ? "No battery in this PC"
        : (b.Num("percent") is { } p ? Say.Percent(p) : "?") + (b.Yes("charging") ? ", charging" : b.Yes("plugged") || b.Yes("ac") ? ", plugged in" : ", on battery");

    /// One half (on battery, plugged in) of a setting of the power plan.
    static Look Side(Readings r, string key, string source)
    {
        var s = r["power"].At($"settings.{key}.{source}");
        return !s.Has("") ? Look.Off("not reported by Windows")
            : s.Yes("writable") ? Look.Of(s.Value("value"))
            : Look.Off(s.Text("why") ?? NoWhy) with { Value = s.Value("value") };
    }

    static Write Set(string key, string source, Func<Val, Val> value, Func<Reading, Val> back)
        => Write.Verb("syspower.set", v => new JsonObject { ["setting"] = key, ["source"] = source, ["value"] = value(v).Node }, back);

    /// The two rows of a setting. Without a battery only the plugged-in one is drawn, without "(plugged in)", so search has the half named by <paramref name="found"/>.
    static RowDef[] Both(string key, string label, Func<Reading, string, IReadOnlyList<Option>> options, string? found, string? foundAs, string? words)
    {
        return [One("dc", "on battery"), One("ac", "plugged in")];
        ChoiceRow One(string source, string when) => new($"system.power.{key}.{source}", $"{label} ({when})")
        {
            From = "power", Style = ChoiceStyle.Dropdown, Write = Set(key, source, v => v, a => a.Value(source)),
            Keywords = source == found ? words : null, SearchLabel = foundAs ?? label,
            Show = r =>
            {
                var s = r["power"].At("settings." + key);
                // a lid or a sleep button this PC does not have; every PC has a power button
                if ((source == "dc" && !HasBattery(r)) || (key is "lid" or "sleepButton" && s.No("applies"))) return Look.Hide;
                var look = Side(r, key, source) with { Label = HasBattery(r) ? null : label, Options = options(s, source) };
                return s.No("applies") ? look with { Disabled = true, Reason = s.Text("why") ?? NoWhy } : look;
            },
        };
    }

    static IReadOnlyList<Option> SaverAt(Reading s, string source)
        => Offered(s.Num(source + ".value"), new[] { 0, 10, 20, 30, 40, 50, 100 }.Select(n => new Option(n, n == 0 ? "Never" : n == 100 ? "Always" : n + "%")), n => n + "%");

    static readonly int[] Seconds = [60, 120, 180, 300, 600, 900, 1200, 1500, 1800, 2700, 3600, 7200, 10800, 14400, 18000, 0];
    static IReadOnlyList<Option> Timeouts(Reading s, string source)
        => Offered(s.Num(source + ".value"), Seconds.Select(n => new Option(n, Wait(n))), n => n > 86400 ? "Custom: set outside Windows' list" : "Custom: " + Wait(n));

    /// What Windows offers, with the PC's own value first when it is none of these: it is shown, never silently put right.
    static IReadOnlyList<Option> Offered(double? now, IEnumerable<Option> list, Func<double, string> name)
    {
        var all = list.ToList();
        if (now is { } n && all.All(o => o.Value.Number != n)) all.Insert(0, new Option(n, name(n)));
        return all;
    }

    static string Wait(double s) => s == 0 ? "Never" : s % 3600 == 0 ? Say.Plural((int)(s / 3600), "hour") : s % 60 == 0 ? Say.Plural((int)(s / 60), "minute") : s.ToString(CultureInfo.InvariantCulture) + " seconds";

    static IReadOnlyList<Option> Choices(Reading s, string source)
        => s.List("choices").Select(c => new Option(c.Value("value"), c.Text("label") ?? c.Value("value").ToString())).ToArray();
}
