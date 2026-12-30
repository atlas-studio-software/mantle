using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The example page's tests (docs/lanes/settings-kit.md): p01-p03 of ui/settings/sections/system-pages.test.js, and what they leave out.
public class PowerPageTests
{
    /// syspower.get of a made-up PC; <paramref name="edit"/> changes it.
    static string Power(bool battery, System.Action<JsonNode>? edit = null)
    {
        static JsonObject Side(int v) => new() { ["value"] = v, ["writable"] = true };
        static JsonObject Two(int ac, int dc) => new() { ["applies"] = true, ["ac"] = Side(ac), ["dc"] = Side(dc) };
        static JsonArray Choices() => new(new JsonObject { ["value"] = 0, ["label"] = "Do nothing" }, new JsonObject { ["value"] = 1, ["label"] = "Sleep" }, new JsonObject { ["value"] = 3, ["label"] = "Shut down" });
        static JsonObject With(JsonObject o, bool applies, string? why) { o["applies"] = applies; o["why"] = why; o["choices"] = Choices(); return o; }
        var p = new JsonObject
        {
            ["ok"] = true,
            ["caps"] = new JsonObject { ["battery"] = battery },
            ["hibernation"] = new JsonObject { ["on"] = false },
            ["fastStartup"] = new JsonObject { ["on"] = true, ["available"] = true },
            ["settings"] = new JsonObject
            {
                ["saverAt"] = Two(0, 30), ["saverBrightness"] = Two(100, 70), ["screenOff"] = Two(300, 180), ["sleep"] = Two(1800, 900), ["hibernate"] = Two(0, 2147483647),
                ["lid"] = With(Two(1, 1), battery, battery ? null : "this PC has no lid"), ["powerButton"] = With(Two(1, 3), true, null),
                ["sleepButton"] = With(Two(1, 1), false, "this PC has no sleep button"),
            },
        };
        edit?.Invoke(p);
        return p.ToJsonString();
    }
    static FakeRoad Pc(bool battery = true, System.Action<JsonNode>? edit = null) => new FakeRoad()
        .Answer("syspower.get", Power(battery, edit))
        .Answer("powermode.get", """{"ok":true,"available":true,"settable":true,"mode":"balanced","saver":false}""")
        .Answer("battery.get", battery ? """{"ok":true,"present":true,"percent":80,"charging":false,"ac":false}""" : """{"ok":true,"present":false}""");
    static PageTest Open(FakeRoad road) => PageTest.Open("system", PowerPage.Page, road);
    static string Shown(RowView r) => r.Options.Single(o => o.Value.ToString() == r.Value.ToString()).Label;

    [Fact]
    public void Without_a_battery_only_the_plugged_in_halves_are_drawn_and_not_named_so()
    {
        using var t = Open(Pc(false));
        foreach (var id in new[] { "screenOff.dc", "sleep.dc", "hibernate.dc", "lid.dc", "lid.ac", "powerButton.dc", "sleepButton.dc", "sleepButton.ac", "saverAt" })
            Assert.False(t.Has("system.power." + id), id);
        Assert.Equal("Turn my screen off after", t["system.power.screenOff.ac"].Label);
        Assert.Equal(("5 minutes", "30 minutes", "Never"), (Shown(t["system.power.screenOff.ac"]), Shown(t["system.power.sleep.ac"]), Shown(t["system.power.hibernate.ac"])));
        Assert.False(t["system.power.powerButton.ac"].Disabled);
        Assert.Equal("No battery in this PC", t["power.battery"].Value.ToString());
    }

    [Fact]
    public void With_a_battery_both_halves_are_drawn_each_named()
    {
        using var t = Open(Pc());
        Assert.Equal(("Turn my screen off after (on battery)", "Turn my screen off after (plugged in)"), (t["system.power.screenOff.dc"].Label, t["system.power.screenOff.ac"].Label));
        Assert.Equal(("3 minutes", "30%", "Shut down"), (Shown(t["system.power.screenOff.dc"]), Shown(t["system.power.saverAt"]), Shown(t["system.power.powerButton.dc"])));
        Assert.True(t.Has("system.power.lid.dc"));
        Assert.False(t.Has("system.power.sleepButton.dc"));
        Assert.Equal("Custom: set outside Windows' list", Shown(t["system.power.hibernate.dc"]));   // its own odd value is shown, not put right
        Assert.Equal("80%, on battery", t["power.battery"].Value.ToString());
        Assert.Equal(["Power", "Battery", "Screen, sleep and hibernate timeouts", "Lid and power button controls", "Hibernation and start-up", "Game mode"], t.Page.View.Cards.Select(c => c.Title));
    }

    [Fact]
    public void Search_has_each_timeout_once_on_a_row_every_pc_draws()
    {
        var rows = PowerPage.Page.Rows.Where(r => r.Keywords != null).Select(r => r.Id).ToArray();
        Assert.Contains("system.power.screenOff.ac", rows);
        Assert.DoesNotContain(rows, id => id.EndsWith(".dc") && id != "system.power.lid.dc");
    }

    [Fact]
    public void A_change_asks_for_that_setting_that_half_and_that_value()
    {
        var road = Pc(false);
        // a PC remembers: the page reads again after every change, and that answer is what stays
        road.Answer("syspower.set", a => { var v = (int)a!["value"]!.GetValue<long>(); road.Answer("syspower.get", Power(false, p => p["settings"]!["screenOff"]!["ac"]!["value"] = v)); return $$"""{"ok":true,"setting":"screenOff","ac":{{v}},"dc":180}"""; });
        using var t = Open(road);
        t.Page.Change("system.power.screenOff.ac", 600);
        Assert.Equal("""syspower.set {"setting":"screenOff","source":"ac","value":600}""", road.Last("syspower.set"));
        Assert.Equal("10 minutes", Shown(t["system.power.screenOff.ac"]));
    }

    [Theory]
    [InlineData("""{"ok":true,"dryRun":true,"note":"this is a test run, so nothing was changed","ac":300,"dc":180}""", "test run")]
    [InlineData("""{"ok":false,"reason":"the power plan is managed"}""", "the power plan is managed")]
    [InlineData("""{"ok":false,"reason":"that is not one of the choices Windows offers for this setting; nothing was changed"}""", "that is not one of the choices Windows offers for this setting; nothing was changed")]
    [InlineData("""{"ok":false,"reason":"the value cannot be negative; nothing was changed"}""", "the value cannot be negative; nothing was changed")]
    [InlineData("""{"ok":false,"reason":"the lowest value Windows allows is 60; nothing was changed"}""", "the lowest value Windows allows is 60; nothing was changed")]
    [InlineData("""{"ok":false,"reason":"the highest value Windows allows is 18000; nothing was changed"}""", "the highest value Windows allows is 18000; nothing was changed")]
    [InlineData("""{"ok":false,"reason":"a percentage goes up to 100; nothing was changed"}""", "a percentage goes up to 100; nothing was changed")]
    [InlineData("""{"ok":false,"reason":"syspower.set needs setting: one of screenOff, sleep, lid"}""", "screenOff, sleep, lid")]
    public void What_did_not_change_springs_back_and_says_why(string answer, string why)
    {
        using var t = Open(Pc(false).Answer("syspower.set", answer));
        t.Page.Change("system.power.screenOff.ac", 600);
        var row = t["system.power.screenOff.ac"];
        Assert.Equal("5 minutes", Shown(row));
        Assert.Contains(why, row.Reason + row.Info, System.StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("saverAt", "saverAt", "dc", 20)]
    [InlineData("screenOff.dc", "screenOff", "dc", 60)]
    [InlineData("sleep.dc", "sleep", "dc", 0)]
    [InlineData("sleep.ac", "sleep", "ac", 7200)]
    [InlineData("hibernate.dc", "hibernate", "dc", 3600)]
    [InlineData("hibernate.ac", "hibernate", "ac", 18000)]
    [InlineData("lid.dc", "lid", "dc", 0)]
    [InlineData("lid.ac", "lid", "ac", 3)]
    [InlineData("powerButton.dc", "powerButton", "dc", 1)]
    [InlineData("powerButton.ac", "powerButton", "ac", 3)]
    [InlineData("sleepButton.dc", "sleepButton", "dc", 3)]
    [InlineData("sleepButton.ac", "sleepButton", "ac", 0)]
    public void Every_dropdown_offers_and_writes_its_own_setting_and_half(string row, string setting, string source, int value)
    {
        System.Action<JsonNode> has = p => p["settings"]!["sleepButton"]!["applies"] = true;
        var road = Pc(true, has);
        road.Answer("syspower.set", a => { road.Answer("syspower.get", Power(true, p => { has(p); p["settings"]![setting]![source]!["value"] = value; })); return $$"""{"ok":true,"{{source}}":{{value}}}"""; });
        using var t = Open(road);
        Assert.Contains(t["system.power." + row].Options, o => o.Value.Number == value);
        t.Page.Change("system.power." + row, value);
        Assert.Equal($$"""syspower.set {"setting":"{{setting}}","source":"{{source}}","value":{{value}}}""", road.Last("syspower.set"));
        Assert.Equal(value, t["system.power." + row].Value.Number);
    }

    [Fact]
    public void The_lists_are_windows_own_in_words()
    {
        using var t = Open(Pc());
        Assert.Equal("1 minute|2 minutes|3 minutes|5 minutes|10 minutes|15 minutes|20 minutes|25 minutes|30 minutes|45 minutes|1 hour|2 hours|3 hours|4 hours|5 hours|Never", string.Join("|", t["system.power.sleep.ac"].Options.Select(o => o.Label)));
        Assert.Equal("Never|10%|20%|30%|40%|50%|Always", string.Join("|", t["system.power.saverAt"].Options.Select(o => o.Label)));
        Assert.Equal("Do nothing|Sleep|Shut down", string.Join("|", t["system.power.lid.ac"].Options.Select(o => o.Label)));
    }

    [Fact]
    public void A_lid_that_is_not_there_is_not_drawn_and_a_power_button_that_is_not_there_says_so()
    {
        using var t = Open(Pc(true, p =>
        {
            p["settings"]!["lid"]!["applies"] = false;
            p["settings"]!["powerButton"]!["applies"] = false; p["settings"]!["powerButton"]!["why"] = "Windows reports no power button on this PC";
        }));
        Assert.False(t.Has("system.power.lid.dc") || t.Has("system.power.lid.ac"));
        Assert.Equal((true, "Windows reports no power button on this PC"), (t["system.power.powerButton.ac"].Disabled, t["system.power.powerButton.ac"].Reason));
    }

    [Theory]
    [InlineData("""{"ok":true,"present":true,"percent":80,"charging":true,"ac":true}""", "80%, charging")]
    [InlineData("""{"ok":true,"present":true,"percent":80,"charging":false,"ac":true}""", "80%, plugged in")]
    [InlineData("""{"ok":true,"present":true,"percent":null,"charging":false,"ac":false}""", "?, on battery")]
    public void The_battery_in_words(string answer, string said)
    {
        using var t = Open(Pc().Answer("battery.get", answer));
        Assert.Equal(said, t["power.battery"].Value.ToString());
    }

    [Fact]
    public void Each_read_waits_and_fails_in_its_own_words()
    {
        var road = Pc().Answer("battery.get", """{"ok":false,"reason":"it is off"}"""); var mode = road.Hold("powermode.get");
        using var t = Open(road);
        Assert.Equal((true, true), (t["power.mode"].Waiting, t["power.saver"].Waiting));
        mode.Reply("""{"ok":false,"reason":"the power mode switch is turned off in Mantle's tray menu"}""");
        Assert.Equal((true, "The power mode could not be read: the power mode switch is turned off in Mantle's tray menu"), (t["power.mode"].Disabled, t["power.mode"].Reason));
        Assert.StartsWith("Energy saver could not be read: ", t["power.saver"].Reason);
        Assert.Equal("The battery could not be read: it is off", t["power.battery"].Reason);
    }

    [Fact]
    public void A_test_run_of_the_power_mode_springs_back()
    {
        using var t = Open(Pc().Answer("powermode.set", """{"ok":false,"dryRun":true,"reason":"this is a test run, so Windows was not changed"}"""));
        t.Page.Change("power.mode", "performance");
        Assert.Equal("Balanced", Shown(t["power.mode"]));
        Assert.Contains("test run", t["power.mode"].Reason + t["power.mode"].Info);
    }

    [Fact]
    public void Energy_savers_two_rows_that_set_both_halves()
    {
        var road = Pc().Answer("syspower.set", """{"ok":true,"ac":100,"dc":100}""");
        using var t = Open(road);
        Assert.False(t["system.power.saverAlways"].Value.On);
        t.Page.Change("system.power.saverAlways", true);
        Assert.Equal("""syspower.set {"setting":"saverAt","source":"both","value":100}""", road.Last("syspower.set"));
        t.Page.Change("system.power.saverBrightness", 55); t.AdvanceMs(1000);
        Assert.Equal("""syspower.set {"setting":"saverBrightness","source":"both","value":55}""", road.Last("syspower.set"));
    }

    [Fact]
    public void What_windows_locks_is_disabled_with_why()
    {
        using var t = Open(Pc(true, p =>
        {
            var s = p["settings"]!;
            s["screenOff"]!["ac"] = new JsonObject { ["value"] = 90, ["writable"] = false, ["why"] = "set by your organisation" };
            s["sleep"]!["dc"] = null;
            s["hibernate"]!["applies"] = false; s["hibernate"]!["why"] = "hibernation is off";
            p["fastStartup"] = new JsonObject { ["on"] = false, ["available"] = false, ["why"] = "it needs hibernation" };
        }));
        void Locked(string id, string why) { Assert.True(t[id].Disabled, id); Assert.Equal(why, t[id].Reason, ignoreCase: true); }
        Locked("system.power.screenOff.ac", "set by your organisation");
        Assert.Equal("Custom: 90 seconds", Shown(t["system.power.screenOff.ac"]));
        Locked("system.power.sleep.dc", "not reported by Windows");
        Locked("system.power.hibernate.ac", "hibernation is off");
        Locked("system.power.fastStartup", "it needs hibernation");
    }

    // the sidecar's own words (SysPower.cs, Policy and Side)
    [Theory]
    [InlineData("a policy set on this PC fixes this setting (access check: denied)")]
    [InlineData("could not be read (error 5)")]
    public void A_setting_fixed_by_policy_or_not_readable_is_off_with_the_sidecars_reason(string why)
    {
        using var t = Open(Pc(true, p => p["settings"]!["screenOff"]!["ac"] = new JsonObject { ["value"] = 300, ["writable"] = false, ["why"] = why }));
        var row = t["system.power.screenOff.ac"];
        Assert.True(row.Disabled);
        Assert.Equal(why, row.Reason, ignoreCase: true);
        Assert.False(t["system.power.screenOff.dc"].Disabled);
    }

    [Fact]
    public void A_change_that_was_saved_but_not_applied_stays_and_says_when_it_takes_effect()
    {
        const string Why = "saved, but Windows did not re-apply the plan (error 5); it takes effect at the next plan change";
        var road = Pc(false);
        road.Answer("syspower.set", _ => { road.Answer("syspower.get", Power(false, p => p["settings"]!["screenOff"]!["ac"]!["value"] = 600)); return $$"""{"ok":true,"applied":false,"why":"{{Why}}","ac":600,"dc":180}"""; });
        using var t = Open(road);
        t.Page.Change("system.power.screenOff.ac", 600);
        var row = t["system.power.screenOff.ac"];
        Assert.Equal(("10 minutes", (string?)null), (Shown(row), row.Reason));
        Assert.Equal(Why, row.Info, ignoreCase: true);
    }

    [Theory]
    [InlineData(true, "Windows did not turn hibernation on: this account may not change it")]
    [InlineData(true, "Windows did not turn hibernation on (status 0xC0000022)")]
    [InlineData(false, "Windows accepted the change but still reports hibernation on")]
    public void Hibernation_that_did_not_change_springs_back_and_says_why(bool to, string why)
    {
        var road = Pc(true, p => p["hibernation"]!["on"] = !to).Answer("system.hibernate", $$"""{"ok":false,"reason":"{{why}}"}""");
        using var t = Open(road);
        t.Page.Change("system.power.hibernation", to);
        var row = t["system.power.hibernation"];
        Assert.Equal(!to, row.Value.On);
        // the page leaves a status number out: it says nothing to a person
        Assert.Equal(why.Replace(" (status 0xC0000022)", ""), row.Reason, ignoreCase: true);
    }

    [Theory]
    [InlineData("hibernation", true, "system.hibernate")]
    [InlineData("fastStartup", false, "system.fastStartup")]
    public void Hibernation_and_fast_startup_go_through_the_prompt(string key, bool to, string action)
    {
        var (row, road) = ("system.power." + key, Pc());
        road.Answer(action, a => { road.Answer("syspower.get", Power(true, p => p[key]!["on"] = to)); return $$"""{"ok":true,"on":{{(to ? "true" : "false")}}}"""; });
        using var t = Open(road);
        Assert.True(t[row].Shield);
        t.Page.Change(row, to);
        Assert.Equal($$"""{{action}} {"on":{{(to ? "true" : "false")}}}""", road.Last(action));
        Assert.Equal(to, t[row].Value.On);
    }

    [Fact]
    public void The_power_mode()
    {
        var road = Pc();
        road.Answer("powermode.set", _ => { road.Answer("powermode.get", """{"ok":true,"available":true,"settable":true,"mode":"performance","inForce":"performance","saver":false}"""); return """{"ok":true,"state":{"mode":"performance","inForce":"performance"}}"""; });
        using var t = Open(road);
        Assert.Equal(("Balanced", "Off", Tone.Ok), (Shown(t["power.mode"]), t["power.saver"].Value.ToString(), t["power.saver"].Tone));
        t.Page.Change("power.mode", "performance");
        Assert.Equal("""powermode.set {"mode":"performance"}""", road.Last("powermode.set"));
        Assert.Equal("Best performance", Shown(t["power.mode"]));
        road.Answer("powermode.get", """{"ok":true,"available":true,"settable":false,"reason":"energy saver is on","mode":"performance","inForce":"efficiency","saver":true}""");
        road.Push("powermode.state"); t.AdvanceMs(1000);
        Assert.Equal(("Best power efficiency", true, Tone.Warn), (Shown(t["power.mode"]), t["power.mode"].Disabled, t["power.saver"].Tone));
        Assert.Equal("energy saver is on", t["power.mode"].Reason, ignoreCase: true);
    }

    [Fact]
    public void A_read_that_fails_greys_its_rows_and_only_those()
    {
        using var t = Open(Pc().Answer("syspower.get", """{"ok":false,"reason":"the plan is locked"}"""));
        foreach (var id in new[] { "system.power.saverAlways", "system.power.screenOff.ac", "system.power.hibernation" })
        {
            Assert.True(t[id].Disabled, id);
            Assert.Equal("This setting could not be read: the plan is locked", t[id].Reason);
        }
        Assert.False(t["power.mode"].Disabled);
    }

    [Fact]
    public void Reads_again_every_ten_seconds_and_not_while_hidden()
    {
        var road = Pc();
        using var t = Open(road);
        void Each(int times) => Assert.All(new[] { "syspower.get", "powermode.get", "battery.get" }, n => Assert.Equal(times, road.Count(n)));
        Each(1);
        t.AdvanceMs(10_500); Each(2);
        t.Page.Hide(); t.AdvanceMs(60_000); Each(2);
        t.Page.Show(); Each(3);
    }

    [Fact]
    public void Game_mode_is_one_press_away()
    {
        using var t = Open(Pc());
        t.Page.Press("power.gamemode");
        Assert.Equal([new Place("gaming", "game-mode")], t.Went);
    }

    [Theory]
    [InlineData("""{"ok":true,"state":{"mode":"performance","inForce":"efficiency"}}""", "Best power efficiency")]
    [InlineData("""{"ok":true,"state":{"mode":"performance"}}""", "Best performance")]
    [InlineData("""{"ok":true}""", "Best performance")]
    public void A_picked_mode_shows_what_is_in_force_else_what_was_set(string answer, string shown)
    {
        var road = Pc().Answer("powermode.set", answer);
        using var t = Open(road);
        Assert.True(t["power.mode"].Segmented);
        Assert.Equal("efficiency=Best power efficiency|balanced=Balanced|performance=Best performance", string.Join("|", t["power.mode"].Options.Select(o => o.Value + "=" + o.Label)));
        road.Hold("powermode.get");   // the row shows the answer itself, before the page has read again
        t.Page.Change("power.mode", "performance");
        Assert.Equal(shown, Shown(t["power.mode"]));
    }

    [Theory]
    [InlineData(""" "available":false,"settable":true,"reason":"Power mode works only on the Balanced power plan, and this PC is on \"Made-up plan\". Choose the Balanced plan to use it" """, "Power mode works only on the Balanced power plan, and this PC is on \"Made-up plan\". Choose the Balanced plan to use it")]
    [InlineData(""" "available":true,"settable":false,"reason":"Energy saver is on, so Windows runs Best power efficiency and the power mode can't be set" """, "Energy saver is on, so Windows runs Best power efficiency and the power mode can't be set")]
    [InlineData(""" "available":false,"settable":true """, "Windows will not let the power mode be set right now")]
    [InlineData(""" "available":true,"settable":false,"reason":"" """, "Windows will not let the power mode be set right now")]
    public void A_power_mode_that_cannot_be_set_is_off_with_why(string state, string why)
    {
        using var t = Open(Pc().Answer("powermode.get", $$"""{"ok":true,"mode":"balanced","saver":false,{{state}}}"""));
        Assert.Equal((true, why, "Balanced"), (t["power.mode"].Disabled, t["power.mode"].Reason, Shown(t["power.mode"])));
    }

    [Fact]
    public void Energy_saver_and_the_battery_wait_then_say_how_it_is()
    {
        var road = Pc(); var mode = road.Hold("powermode.get"); var battery = road.Hold("battery.get");
        using var t = Open(road);
        Assert.Equal((true, true), (t["power.saver"].Waiting, t["power.battery"].Waiting));
        mode.Reply("""{"ok":true,"available":true,"settable":true,"mode":"balanced","saver":true}""");
        battery.Reply("""{"ok":false,"reason":"it is off"}""");
        Assert.Equal(("On: Windows is saving power", Tone.Warn), (t["power.saver"].Value.ToString(), t["power.saver"].Tone));
        Assert.Equal("The battery could not be read: it is off", t["power.battery"].Reason);
    }

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(100, 30, false)]
    [InlineData(0, 100, false)]
    public void Energy_saver_is_always_on_only_when_both_halves_say_always(int ac, int dc, bool on)
    {
        var road = Pc(true, p => { p["settings"]!["saverAt"]!["ac"]!["value"] = ac; p["settings"]!["saverAt"]!["dc"]!["value"] = dc; }).Answer("syspower.set", """{"ok":true,"ac":0,"dc":0}""");
        using var t = Open(road);
        Assert.Equal(on, t["system.power.saverAlways"].Value.On);
        if (!on) return;
        t.Page.Change("system.power.saverAlways", false);
        Assert.Equal("""syspower.set {"setting":"saverAt","source":"both","value":0}""", road.Last("syspower.set"));
    }

    [Fact]
    public void Energy_savers_rows_follow_the_half_they_stand_for()
    {
        var road = Pc(true, p => p["settings"]!["saverAt"]!["ac"] = new JsonObject { ["value"] = 0, ["writable"] = false, ["why"] = "set by your organisation" })
            .Answer("syspower.set", """{"ok":true,"ac":35,"dc":40}""");
        using var t = Open(road);
        Assert.Equal((true, "set by your organisation"), (t["system.power.saverAlways"].Disabled, t["system.power.saverAlways"].Reason?.ToLowerInvariant()));
        Assert.False(t["system.power.saverAt"].Disabled);
        Assert.Equal(70, t["system.power.saverBrightness"].Value.Number);
        var slider = (SliderRow)t["system.power.saverBrightness"].Def;
        Assert.Equal((0d, 100d, 5d, "%"), (slider.Min, slider.Max, slider.Step, slider.Unit));
        road.Hold("syspower.get");   // what the answer read back is what shows, not what was asked for
        t.Page.Change("system.power.saverBrightness", 45); t.AdvanceMs(1000);
        Assert.Equal(40, t["system.power.saverBrightness"].Value.Number);
    }

    [Fact]
    public void Without_hibernation_its_rows_say_what_to_turn_on()
    {
        const string Off = "hibernation is turned off on this PC (turn it on below first)", Fast = "fast start-up needs hibernation turned on";
        using var t = Open(Pc(true, p =>
        {
            p["settings"]!["hibernate"]!["applies"] = false; p["settings"]!["hibernate"]!["why"] = Off;
            p["fastStartup"] = new JsonObject { ["on"] = true, ["available"] = false, ["why"] = Fast };
        }));
        foreach (var (id, why) in new[] { ("hibernate.dc", Off), ("hibernate.ac", Off), ("fastStartup", Fast) })
        {
            Assert.True(t["system.power." + id].Disabled, id);
            Assert.Equal(why, t["system.power." + id].Reason, ignoreCase: true);
        }
        Assert.False(t["system.power.hibernation"].Disabled);   // the way out of it
    }

    [Theory]
    [InlineData("hibernation", true, "system.hibernate", "Hibernation is on; its file takes up disk space.")]
    [InlineData("fastStartup", false, "system.fastStartup", "Takes effect the next time you shut down.")]
    public void What_the_change_means_is_said_under_the_row(string key, bool to, string action, string note)
    {
        using var t = Open(Pc().Answer(action, $$"""{"ok":true,"on":{{(to ? "true" : "false")}},"note":"{{note}}"}"""));
        t.Page.Change("system.power." + key, to);
        Assert.Equal((note, (string?)null), (t["system.power." + key].Info, t["system.power." + key].Reason));
    }

    [Fact]
    public void A_plan_that_cannot_be_read_greys_every_row_it_feeds()
    {
        using var t = Open(Pc().Answer("syspower.get", """{"ok":false,"reason":"the plan is locked"}"""));
        var fed = t.Page.View.Rows.Where(r => r.Id.StartsWith("system.power.")).ToArray();
        Assert.True(fed.Length >= 8, string.Join(" ", fed.Select(r => r.Id)));
        Assert.All(fed, r => Assert.Equal((true, "This setting could not be read: the plan is locked"), (r.Disabled, r.Reason)));
    }
}
