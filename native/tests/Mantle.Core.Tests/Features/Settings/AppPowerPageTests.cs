using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM, App power (ui/settings/sections/apppower.js). FakeRoad gives the feature's answers; AppPowerFeatureTests asks
// the real feature too (The_Settings_page_shows_what_the_feature_answers).
public class AppPowerPageTests
{
    const string Two = """[{"key":"a.exe","label":"Paint","summary":"CPU 20 %","cpu":20},{"key":"b.exe","label":"Player","remembered":false,"mem":512}]""";
    static PageTest Open(FakeRoad road) => PageTest.Open("apppower", AppPowerPage.Page, road);
    static string List(string rules, string more = "") => $$"""{"ok":true,"on":true,"rules":{{rules}}{{more}}}""";

    /// A PC that remembers what was removed.
    static FakeRoad Pc(string rules = Two)
    {
        var now = JsonNode.Parse(rules)!.AsArray();
        var road = new FakeRoad();
        return road.Answer("apppower.rules", _ => List(now.ToJsonString()))
            .Answer("apppower.forget", a => { now.Remove(now.Single(x => x!["key"]!.GetValue<string>() == a!["key"]!.GetValue<string>())); return """{"ok":true}"""; })
            .Answer("apppower.resetAll", _ => { var was = now.ToJsonString(); now.Clear(); return $$"""{"ok":true,"removed":{{was}}}"""; })
            .Answer("apppower.restoreRules", a => { foreach (var x in a!["rules"]!.AsArray()) now.Add(x!.DeepClone()); return """{"ok":true}"""; });
    }

    [Fact]
    public void Each_app_with_its_limits()
    {
        using var t = Open(Pc());
        Assert.Equal(["Paint: CPU 20 %", "Player: Normal · Only until Mantle restarts"], t["apppower.rules"].Items.Select(i => i.Item.Label + ": " + i.Item.Help));
        Assert.False(t["apppower.reset"].Disabled);
        Assert.False(t.Has("apppower.undo") || t.Has("apppower.off") || t.Has("apppower.test"));
    }

    [Fact]
    public void Remove_takes_one_app_off_and_Undo_puts_exactly_that_back()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Press("apppower.rules", "forget", "a.exe");
        Assert.Equal("""apppower.forget {"key":"a.exe"}""", road.Last("apppower.forget"));
        Assert.Equal(["Player"], t["apppower.rules"].Items.Select(i => i.Item.Label));
        Assert.Equal(("Removed the limits for Paint", "It runs normally again"), (t["apppower.undo"].Label, t["apppower.undo"].Help));
        t.Page.Press("apppower.undo");
        Assert.Equal("""apppower.restoreRules {"rules":[{"key":"a.exe","label":"Paint","summary":"CPU 20 %","cpu":20}]}""", road.Last("apppower.restoreRules"));
        Assert.Equal(["Player", "Paint"], t["apppower.rules"].Items.Select(i => i.Item.Label));
        Assert.False(t.Has("apppower.undo"));
    }

    [Fact]
    public void Reset_all_removes_every_limit_and_Undo_puts_them_back()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Press("apppower.reset");
        Assert.Empty(t["apppower.rules"].Items);
        Assert.StartsWith("No app limits yet.", t["apppower.rules"].Empty);
        Assert.Equal((true, "Nothing to reset"), (t["apppower.reset"].Disabled, t["apppower.reset"].Info));
        Assert.Equal(("Removed 2 app limits", "Every app runs normally again"), (t["apppower.undo"].Label, t["apppower.undo"].Help));
        t.Page.Press("apppower.undo");
        Assert.Equal(2, t["apppower.rules"].Items.Count);
    }

    [Fact]
    public void What_did_not_take_says_why_and_offers_no_undo()
    {
        var road = Pc().Answer("apppower.forget", """{"ok":false,"reason":"the rules file is locked"}""").Answer("apppower.resetAll", """{"ok":false}""");
        using var t = Open(road);
        t.Page.Press("apppower.rules", "forget", "a.exe");
        Assert.Contains("the rules file is locked", t.ItemOf("apppower.rules", "a.exe").Reason ?? t["apppower.rules"].Reason, StringComparison.OrdinalIgnoreCase);
        t.Page.Press("apppower.reset");
        Assert.NotNull(t["apppower.reset"].Reason);
        Assert.False(t.Has("apppower.undo"));
        Assert.Equal(2, t["apppower.rules"].Items.Count);
    }

    [Fact]
    public void An_undo_that_failed_can_be_pressed_again()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Press("apppower.rules", "forget", "b.exe");
        road.Answer("apppower.restoreRules", """{"ok":false,"reason":"not now"}""");
        t.Page.Press("apppower.undo");
        Assert.Contains("not now", t["apppower.undo"].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Turned_off_and_a_test_copy_are_said()
    {
        using var t = Open(new FakeRoad().Answer("apppower.rules", """{"ok":true,"on":false,"test":true,"rules":[]}"""));
        Assert.StartsWith("App power is turned off", t["apppower.off"].Label);
        Assert.StartsWith("This is a test copy", t["apppower.test"].Label);
    }

    [Fact]
    public void An_unreadable_list_says_why_and_locks_Reset_all()
    {
        using var t = Open(new FakeRoad().Answer("apppower.rules", """{"ok":false,"reason":"it stopped"}"""));
        Assert.Contains("it stopped", t["apppower.rules"].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((true, "Reset all needs the list first"), (t["apppower.reset"].Disabled, t["apppower.reset"].Reason));
    }

    [Fact]
    public void A_command_that_is_missing_says_so_and_locks_Reset_all()
    {
        using var t = Open(new FakeRoad().Answer("apppower.rules", """{"ok":false,"reason":"Mantle has no command called \"apppower.rules\""}"""));
        Assert.False(string.IsNullOrEmpty(t["apppower.rules"].Reason));
        Assert.True(t["apppower.reset"].Disabled);
        Assert.False(t.Has("apppower.undo"));
    }

    [Fact]
    public void The_list_is_read_again_every_four_seconds()
    {
        var road = Pc();
        using var t = Open(road);
        t.AdvanceMs(4100);
        Assert.Equal(2, road.Count("apppower.rules"));
    }
}
