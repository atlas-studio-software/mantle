using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

public class MultitaskingPageTests
{
    const string P = "system.multitasking.";
    static PageTest Open(SystemWorld w) => PageTest.Open("system", MultitaskingPage.Page, w.Road);

    [Fact]
    public void The_cards_are_Mantles_first_then_Windows()
    {
        using var t = Open(new());
        Assert.Equal(["Mantle", "Snap windows", "Title bar window shake", "Desktops", "Alt+Tab"], t.Page.View.Cards.Select(c => c.Title));
    }

    [Theory]
    [InlineData("snap"), InlineData("snapFlyout"), InlineData("snapBar"), InlineData("snapAssist"), InlineData("snapGroups"), InlineData("snapFill"), InlineData("jointResize"), InlineData("shake")]
    public void A_Windows_snap_switch_shows_writes_and_shows_again(string key)
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.True(t[P + key].Value.On);
        t.Page.Change(P + key, false);
        Assert.Equal($$"""sysmulti.set {"key":"{{key}}","value":false}""", w.Road.Last("sysmulti.set"));
        Assert.False(t[P + key].Value.On);
        Assert.Null(t[P + key].Reason);
        t.Page.Change(P + key, true);
        Assert.True(t[P + key].Value.On);
    }

    /// SNAP-103, 112-117: each switch says what the setting behind it does (two swapped names would each change the other's).
    [Theory]
    [InlineData("mantleSnap", "Mantle's snapping", "Win+Left / Right / Up / Down and Win+Z snap layouts, drawn by Mantle")]
    [InlineData("snap", "Snap windows (Windows)", "Windows' own snapping, used wherever Mantle's is off")]
    [InlineData("snapFlyout", "Show snap layouts when I hover over a window's maximise button", null)]
    [InlineData("snapBar", "Show snap layouts when I drag a window to the top of my screen", null)]
    [InlineData("snapAssist", "Show what I can snap next to it", null)]
    [InlineData("snapGroups", "Show my snapped windows when I hover over taskbar apps", null)]
    [InlineData("snapFill", "When I snap a window, size it to fill the available space", null)]
    [InlineData("jointResize", "When I resize a snapped window, resize the one next to it too", null)]
    [InlineData("shake", "Title bar window shake", "Shake a window's title bar to minimise all the others")]
    public void Every_snap_switch_is_named_for_what_it_does(string key, string label, string? help)
    {
        using var t = Open(new());
        Assert.Equal(label, t[P + key].Label);
        if (help != null) Assert.Equal(help, t[P + key].Help);
    }

    [Fact]
    public void A_refused_change_springs_back_with_Windows_reason()
    {
        var w = new SystemWorld();
        w.Road.Answer("sysmulti.set", """{"ok":false,"reason":"a policy forbids it"}""");
        using var t = Open(w);
        t.Page.Change(P + "snapBar", false);
        Assert.True(t[P + "snapBar"].Value.On);
        Assert.Contains("a policy forbids it", t[P + "snapBar"].Reason);
    }

    [Fact]
    public void A_switch_Windows_locks_keeps_its_value_and_says_why()
    {
        var w = new SystemWorld();
        w.Row("snapFlyout", true, "Your organisation manages this");
        using var t = Open(w);
        Assert.True(t[P + "snapFlyout"].Disabled);
        Assert.True(t[P + "snapFlyout"].Value.On);
        Assert.Equal("Your organisation manages this", t[P + "snapFlyout"].Reason);
        Assert.False(t[P + "snapBar"].Disabled);
    }

    [Fact]
    public void A_failed_read_greys_Windows_rows_and_leaves_Mantles()
    {
        var w = new SystemWorld();
        w.Road.Answer("sysmulti.get", """{"ok":false,"reason":"access denied"}""");
        using var t = Open(w);
        Assert.True(t[P + "snap"].Disabled);
        Assert.Contains("This setting could not be read", t[P + "snap"].Reason);
        Assert.False(t[P + "mantleSnap"].Disabled);
    }

    [Theory]
    [InlineData("desktopsTaskbar", 1, 0), InlineData("desktopsAltTab", 0, 1), InlineData("altTabTabs", 3, 2)]
    public void A_choice_shows_and_writes_Windows_number(string key, int was, int next)
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.Equal(was, t[P + key].Value.Number);
        t.Page.Change(P + key, next);
        Assert.Equal($$"""sysmulti.set {"key":"{{key}}","value":{{next}}}""", w.Road.Last("sysmulti.set"));
        Assert.Equal(next, t[P + key].Value.Number);
    }

    [Fact]
    public void The_choices_are_Windows_own_words()
    {
        using var t = Open(new());
        Assert.Equal([(1d, "Only the desktop I'm using"), (0d, "All desktops")], t[P + "desktopsTaskbar"].Options.Select(o => (o.Value.Number!.Value, o.Label)));
        Assert.Equal([(3d, "Don't show tabs"), (2d, "3 most recent tabs"), (1d, "5 most recent tabs"), (0d, "20 most recent tabs")], t[P + "altTabTabs"].Options.Select(o => (o.Value.Number!.Value, o.Label)));
        Assert.False(t[P + "altTabTabs"].Segmented);
    }

    [Theory]
    [InlineData("mantleSnap", "snap"), InlineData("mantleTaskView", "taskview")]
    public void A_Mantle_feature_switch_turns_the_feature_on_and_off(string row, string feature)
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.True(t[P + row].Value.On);
        t.Page.Change(P + row, false);
        Assert.Equal($$"""settings.enable {"feature":"{{feature}}","on":false}""", w.Road.Last("settings.enable"));
        Assert.False(t[P + row].Value.On);
        Assert.Null(t[P + row].Reason);
    }

    [Fact]
    public void An_unhealthy_feature_says_why_and_can_still_be_turned_off()
    {
        var w = new SystemWorld();
        w.FeatureNode("snap")["ok"] = false; w.FeatureNode("snap")["reason"] = "the keyboard hook did not start";
        using var t = Open(w);
        Assert.Contains("the keyboard hook did not start", t[P + "mantleSnap"].Reason);
        Assert.False(t[P + "mantleSnap"].Disabled);
        t.Page.Change(P + "mantleSnap", false);
        Assert.Null(t[P + "mantleSnap"].Reason);   // off is not a fault
    }

    [Fact]
    public void A_feature_that_is_not_there_is_greyed_with_that_reason()
    {
        var w = new SystemWorld();
        ((JsonArray)w.Mantle["features"]!).Clear();
        using var t = Open(w);
        Assert.True(t[P + "mantleSnap"].Disabled);
        Assert.Equal("Mantle's snap feature is not installed", t[P + "mantleSnap"].Reason);
    }

    [Fact]
    public void Mantles_AltTab_writes_the_switcher_and_warns_only_when_the_keys_are_lost()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.True(t[P + "mantleAltTab"].Value.On);
        Assert.Null(t[P + "mantleAltTab"].Reason);   // the good words of a live hook are not a warning
        t.Page.Change(P + "mantleAltTab", false);
        Assert.Equal("""settings.switcher {"altTab":false}""", w.Road.Last("settings.switcher"));
        Assert.False(t[P + "mantleAltTab"].Value.On);
        w.Mantle["switcher"]!["altTab"] = true; w.Mantle["switcher"]!["altTabLive"] = false; w.Mantle["switcher"]!["altTabReason"] = "another program took the keys";
        w.Road.Push("settings.changed");
        Assert.True(t[P + "mantleAltTab"].Value.On);
        Assert.Equal("another program took the keys", t[P + "mantleAltTab"].Reason);
    }

    [Fact]
    public void A_switcher_that_does_not_answer_greys_its_row()
    {
        var w = new SystemWorld();
        w.Mantle["switcher"] = SystemWorld.Parse("""{"ok":false,"reason":"it was stopped"}""");
        using var t = Open(w);
        Assert.True(t[P + "mantleAltTab"].Disabled);
        Assert.Equal("Mantle's switcher could not be read: it was stopped", t[P + "mantleAltTab"].Reason);
    }

    [Theory]
    [InlineData("""{"ok":false,"reason":"access denied"}""", "This setting could not be read: access denied")]
    [InlineData("""{"ok":true,"rows":{}}""", "This setting could not be read: ")]
    public void Every_Windows_row_that_was_not_read_is_off_and_says_so(string answer, string why)
    {
        var w = new SystemWorld();
        w.Road.Answer("sysmulti.get", answer);
        using var t = Open(w);
        foreach (var key in new[] { "snap", "snapFlyout", "snapBar", "snapAssist", "snapGroups", "snapFill", "jointResize", "shake", "desktopsTaskbar", "desktopsAltTab", "altTabTabs" })
        {
            Assert.True(t[P + key].Disabled, key);
            Assert.StartsWith(why, t[P + key].Reason);
        }
    }

    [Fact]
    public void Task_view_that_is_not_healthy_or_not_there_says_so()
    {
        var w = new SystemWorld();
        w.FeatureNode("taskview")["ok"] = false; w.FeatureNode("taskview")["reason"] = "another program took the keys";
        using var t = Open(w);
        Assert.Equal((false, "another program took the keys"), (t[P + "mantleTaskView"].Disabled, t[P + "mantleTaskView"].Reason));
        ((JsonArray)w.Mantle["features"]!).Clear();
        w.Road.Push("settings.changed");
        Assert.Equal((true, "Mantle's taskview feature is not installed"), (t[P + "mantleTaskView"].Disabled, t[P + "mantleTaskView"].Reason));
    }

    [Fact]
    public void Both_desktop_choices_have_the_same_two_words()
    {
        using var t = Open(new());
        Assert.Equal([(1d, "Only the desktop I'm using"), (0d, "All desktops")], t[P + "desktopsAltTab"].Options.Select(o => (o.Value.Number!.Value, o.Label)));
    }
}
