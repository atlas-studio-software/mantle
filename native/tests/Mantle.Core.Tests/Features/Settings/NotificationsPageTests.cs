using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

public class NotificationsPageTests
{
    const string P = "system.notifications.", B = "notifications.banners";
    static PageTest Open(SystemWorld w) => PageTest.Open("system", NotificationsPage.Page, w.Road);

    [Theory]
    [InlineData("toasts", true), InlineData("sound", true), InlineData("lockScreen", false), InlineData("criticalLock", true)]
    public void A_global_switch_shows_writes_and_shows_again(string key, bool was)
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.Equal(was, t[P + key].Value.On);
        t.Page.Change(P + key, !was);
        Assert.Equal($$"""sysnotify.set {"key":"{{key}}","on":{{(was ? "false" : "true")}}}""", w.Road.Last("sysnotify.set"));
        Assert.Equal(!was, t[P + key].Value.On);
    }

    [Fact]
    public void Do_not_disturb_writes_and_a_locked_one_says_why()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        t.Page.Change("notifications.dnd", true);
        Assert.Equal("""sysnotify.dnd {"on":true}""", w.Road.Last("sysnotify.dnd"));
        Assert.True(t["notifications.dnd"].Value.On);
        w.Notify["dnd"] = SystemWorld.Parse("""{"on":true,"writable":false,"why":"Windows did not open its switch"}""");
        t.AdvanceMs(10_000);
        Assert.True(t["notifications.dnd"].Disabled);
        Assert.True(t["notifications.dnd"].Value.On);
        Assert.Equal("Windows did not open its switch", t["notifications.dnd"].Reason);
    }

    [Fact]
    public void The_page_reads_again_every_ten_seconds()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        w.Notify["dnd"]!["on"] = true;   // changed in Windows
        t.AdvanceMs(9_000);
        Assert.False(t["notifications.dnd"].Value.On);
        t.AdvanceMs(1_000);
        Assert.True(t["notifications.dnd"].Value.On);
    }

    [Fact]
    public void The_automatic_rules_say_why_they_are_not_here()
    {
        using var t = Open(new());
        Assert.Equal("the rules are kept where Mantle cannot read them", t[P + "rules"].Value.Text, ignoreCase: true);
        Assert.Equal(Tone.Info, t[P + "rules"].Tone);
    }

    [Fact]
    public void A_focus_session_runs_for_the_length_above_and_stops()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.Equal(30, t[P + "focusLength"].Value.Number);
        Assert.Equal(["15 minutes", "20 minutes", "25 minutes", "30 minutes", "45 minutes", "1 hour", "1.5 hours", "2 hours", "3 hours", "4 hours"], t[P + "focusLength"].Options.Select(o => o.Label));
        t.Page.Change(P + "focus", true);
        Assert.Equal("""sysnotify.focus {"on":true,"minutes":30}""", w.Road.Last("sysnotify.focus"));
        t.Page.Change(P + "focus", false);
        Assert.Equal("""sysnotify.focus {"on":false}""", w.Road.Last("sysnotify.focus"));
        t.Page.Change(P + "focusLength", 90);
        t.AdvanceMs(10_000);   // a read does not take the picked length back
        t.Page.Change(P + "focus", true);
        Assert.Equal("""sysnotify.focus {"on":true,"minutes":90}""", w.Road.Last("sysnotify.focus"));
        Assert.True(t[P + "focus"].Value.On);
    }

    [Fact]
    public void Mantles_panels_switch_writes_winKeys_and_warns_only_when_the_keys_are_lost()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.True(t["notifications.panels"].Value.On);
        Assert.Null(t["notifications.panels"].Reason);
        t.Page.Change("notifications.panels", false);
        Assert.Equal("""settings.switcher {"winKeys":false}""", w.Road.Last("settings.switcher"));
        Assert.False(t["notifications.panels"].Value.On);
        w.Mantle["switcher"]!["winKeys"] = true; w.Mantle["switcher"]!["winKeysLive"] = false; w.Mantle["switcher"]!["winKeysReason"] = "another program took the keys";
        w.Road.Push("settings.changed");
        Assert.Equal("another program took the keys", t["notifications.panels"].Reason);
    }

    [Fact]
    public void The_banners_switch_can_be_turned_off_and_on_again()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.True(t[B].Value.On);
        w.Toasts = """{"ok":false,"reason":"toasts is not running: switched off"}""";   // what a feature that is off answers
        t.Page.Change(B, false);
        Assert.Equal("""settings.enable {"feature":"toasts","on":false}""", w.Road.Last("settings.enable"));
        Assert.False(t[B].Value.On);
        Assert.False(t[B].Disabled);
        Assert.Equal("Off", t[B + ".state"].Value.Text);
        Assert.Equal("Banners: Windows' own (Mantle's style is off)", t[B + ".status"].Help);
        Assert.Null(t[B + ".status"].Reason);
        w.Toasts = """{"ok":true,"on":true,"accessOk":true,"covered":0}""";
        t.Page.Change(B, true);
        Assert.Equal("On", t[B + ".state"].Value.Text);
        Assert.Equal("Banners: Mantle", t[B + ".status"].Help);
        var before = w.Road.Count("toasts.state");
        t.AdvanceMs(400);   // the banners settle a moment after the switch
        Assert.True(w.Road.Count("toasts.state") > before);
    }

    [Theory]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"covered":1}""", "On for 1 app", "Mantle shows their pop-ups", Tone.Ok)]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"covered":2,"quiet":"a game was running"}""", "On for 2 apps", "The last one waited because a game was running.", Tone.Ok)]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"covered":0}""", "On", "an app is covered from its first notification on", Tone.Ok)]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"reason":"the listener stopped"}""", "Needs a look", "the listener stopped", Tone.Warn)]
    [InlineData("""{"ok":true,"on":true,"accessOk":false}""", "Waiting for access", "Windows is not letting Mantle read notifications", Tone.Warn)]
    [InlineData("""{"ok":true,"on":false,"accessOk":true}""", "Off", "Windows shows its own pop-ups", Tone.Info)]
    [InlineData("""{"ok":false,"reason":"it crashed"}""", "Not running", "it crashed", Tone.Warn)]
    public void The_banners_line_says_what_is_shown_now(string state, string value, string help, Tone tone)
    {
        using var t = Open(new() { Toasts = state });
        Assert.Equal(value, t[B + ".state"].Value.Text);
        Assert.Contains(help, t[B + ".state"].Help, System.StringComparison.OrdinalIgnoreCase);
        Assert.Equal(tone, t[B + ".state"].Tone);
    }

    [Theory]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"status":{"line":"Banners: paused","why":"a game is running. ","tone":"info"}}""", "Banners: paused (a game is running)", null)]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"status":{"line":"Banners: Windows' own","why":"access was refused","tone":"warn"}}""", "", "Banners: Windows' own (access was refused)")]
    [InlineData("""{"ok":true,"on":false,"accessOk":true,"status":{"line":"Banners: Windows' own","why":"turned off in Settings","tone":"info"}}""", "Banners: Windows' own (turned off in Settings)", null)]
    [InlineData("""{"ok":true,"on":false,"accessOk":true}""", "Banners: Windows' own (Mantle's style is off)", null)]
    [InlineData("""{"ok":true,"on":true,"accessOk":true,"reason":"the listener stopped"}""", "", "Banners: Windows' own (the listener stopped)")]
    public void The_status_line_is_quiet_or_a_warning(string state, string help, string? reason)
    {
        using var t = Open(new() { Toasts = state });
        Assert.Equal(help, t[B + ".status"].Help ?? "", ignoreCase: true);
        Assert.Equal(reason, t[B + ".status"].Reason, ignoreCase: true);
    }

    [Fact]
    public void The_way_to_Windows_access_setting_is_there_only_when_it_is_needed()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        Assert.False(t.Has(B + ".access"));
        w.Toasts = """{"ok":true,"on":true,"accessOk":false}""";
        t.AdvanceMs(10_000);
        t.Page.Press(B + ".access");
        Assert.Equal("""settings.openWindows {"uri":"ms-settings:privacy-notifications"}""", w.Road.Last("settings.openWindows"));
        w.Toasts = """{"ok":true,"on":true,"accessOk":false,"fixUri":"ms-settings:notifications"}""";
        t.AdvanceMs(10_000);
        t.Page.Press(B + ".access");
        Assert.Equal("""settings.openWindows {"uri":"ms-settings:notifications"}""", w.Road.Last("settings.openWindows"));
        // a page that did not open is said on its row, once, and goes when it does open
        w.Road.Answer("settings.openWindows", """{"ok":false,"reason":"it is blocked here"}""");
        t.Page.Press(B + ".access");
        Assert.Equal("Windows Settings did not open: it is blocked here", t[B + ".access"].Reason);
        w.Road.Answer("settings.openWindows", """{"ok":true}""");
        t.Page.Press(B + ".access");
        Assert.Null(t[B + ".access"].Reason);
    }

    [Fact]
    public void Each_sender_says_what_it_may_do()
    {
        using var t = Open(new());
        Assert.Equal(["Mail", "vendor.unnamed"], t[P + "apps"].Items.Select(i => i.Item.Label));
        Assert.Equal("On · banners · in notification center · priority Normal · sound on (Windows-only)", t.ItemOf(P + "apps", "Vendor.Mail").Item.Help);
        var bare = t.ItemOf(P + "apps", "vendor.unnamed");
        Assert.Equal("Off · no banners · not in notification center · priority Top", bare.Item.Help);
        Assert.True(bare.Item.Mono);
        Assert.Equal([("enabled", false), ("banner", true), ("center", true), ("priority", true)], bare.Actions.Select(a => (a.Id, a.Disabled)));
    }

    [Theory]
    [InlineData("enabled", "Turn off", "Turn on"), InlineData("banner", "Hide banners", "Show banners"), InlineData("center", "Hide in center", "Show in center")]
    public void A_senders_switch_turns_and_its_button_with_it(string key, string now, string then)
    {
        var w = new SystemWorld();
        using var t = Open(w);
        string Text() => t.ItemOf(P + "apps", "Vendor.Mail").Actions.First(a => a.Id == key).Text;
        Assert.Equal(now, Text());
        t.Page.Press(P + "apps", key, "Vendor.Mail");
        Assert.Equal($$"""sysnotify.app {"app":"Vendor.Mail","key":"{{key}}","value":false}""", w.Road.Last("sysnotify.app"));
        Assert.Equal(then, Text());
    }

    [Fact]
    public void A_senders_priority_goes_round()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        foreach (var (value, words) in new[] { (1, "Priority: High"), (99, "Priority: Top"), (0, "Priority: Normal") })
        {
            t.Page.Press(P + "apps", "priority", "Vendor.Mail");
            Assert.Equal($$"""sysnotify.app {"app":"Vendor.Mail","key":"priority","value":{{value}}}""", w.Road.Last("sysnotify.app"));
            Assert.Equal(words, t.ItemOf(P + "apps", "Vendor.Mail").Actions.First(a => a.Id == "priority").Text);
        }
    }

    [Fact]
    public void A_priority_Mantle_has_no_word_for_is_its_number_and_goes_to_Normal()
    {
        var w = new SystemWorld();
        w.App("Vendor.Mail")["priority"] = 7;
        using var t = Open(w);
        Assert.Equal("Priority: 7", t.ItemOf(P + "apps", "Vendor.Mail").Actions.First(a => a.Id == "priority").Text);
        t.Page.Press(P + "apps", "priority", "Vendor.Mail");
        Assert.Equal("""sysnotify.app {"app":"Vendor.Mail","key":"priority","value":0}""", w.Road.Last("sysnotify.app"));
    }

    [Fact]
    public void A_sender_that_left_the_list_is_never_written()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        ((JsonArray)w.Notify["apps"]!).Remove(w.App("Vendor.Mail"));
        t.AdvanceMs(10_000);
        t.Page.Press(P + "apps", "enabled", "Vendor.Mail");
        Assert.Equal(0, w.Road.Count("sysnotify.app"));
    }

    [Fact]
    public void No_senders_yet_and_no_answer_are_not_the_same_words()
    {
        var w = new SystemWorld();
        w.Notify["apps"] = new JsonArray();
        using var t = Open(w);
        Assert.Equal("No app has sent a notification yet", t[P + "apps"].Empty);
        Assert.False(t.Has(P + "appsWhy"));
        w.Notify["appsWhy"] = "Windows keeps no list for this account";
        t.AdvanceMs(10_000);
        Assert.False(t.Has(P + "apps"));
        Assert.Equal("Windows keeps no list for this account", t[P + "appsWhy"].Label);
    }

    [Fact]
    public void A_failed_read_greys_every_Windows_switch_with_why()
    {
        var w = new SystemWorld();
        w.Road.Answer("sysnotify.get", """{"ok":false,"reason":"access denied"}""");
        using var t = Open(w);
        foreach (var id in new[] { P + "toasts", "notifications.dnd", P + "focus", P + "sound" })
        {
            Assert.True(t[id].Disabled, id);
            Assert.Contains("This setting could not be read", t[id].Reason);
        }
        Assert.False(t["notifications.panels"].Disabled);
    }

    // the sidecar's own words (SysNotify.cs)
    [Theory]
    [InlineData("notifications.dnd", "sysnotify.dnd", "the change was sent but could not be read back: it did not answer")]
    [InlineData("notifications.dnd", "sysnotify.dnd", "Windows still reports Do not disturb off")]
    [InlineData(P + "focus", "sysnotify.focus", "Windows did not start a focus session (another may be running)")]
    [InlineData(P + "sound", "sysnotify.set", "access denied")]
    public void A_refused_switch_springs_back_with_Windows_reason(string row, string verb, string why)
    {
        var w = new SystemWorld();
        w.Road.Answer(verb, $$"""{"ok":false,"reason":"{{why}}"}""");
        using var t = Open(w);
        var was = t[row].Value.On;
        t.Page.Change(row, !was);
        Assert.Equal((was, false), (t[row].Value.On, t[row].Disabled));
        Assert.Equal(why, t[row].Reason, ignoreCase: true);
    }

    [Theory]
    [InlineData("Windows says focus sessions are not supported on this PC")]
    [InlineData("Windows' focus sessions did not answer: it timed out")]
    public void A_focus_session_this_pc_cannot_start_is_off_with_why(string why)
    {
        var w = new SystemWorld();
        w.Notify["focus"] = new JsonObject { ["active"] = false, ["writable"] = false, ["why"] = why };
        using var t = Open(w);
        Assert.Equal((true, why), (t[P + "focus"].Disabled, t[P + "focus"].Reason));
        Assert.False(t["notifications.dnd"].Disabled);
    }

    [Fact]
    public void A_failed_read_greys_the_lock_screen_switches_too()
    {
        var w = new SystemWorld();
        w.Road.Answer("sysnotify.get", """{"ok":false,"reason":"access denied"}""");
        using var t = Open(w);
        foreach (var id in new[] { P + "toasts", "notifications.dnd", P + "focus", P + "sound", P + "lockScreen", P + "criticalLock" })
            Assert.Equal((true, "This setting could not be read: access denied"), (t[id].Disabled, t[id].Reason));
    }

    [Fact]
    public void Banners_that_are_not_running_leave_the_switch_and_hide_the_way_to_the_access_setting()
    {
        using var t = Open(new() { Toasts = """{"ok":false,"reason":"it crashed"}""" });
        Assert.Equal("Windows shows its own pop-ups. Mantle's banners could not be read: it crashed", t[B + ".state"].Help);
        Assert.False(t.Has(B + ".access"));
        Assert.Equal((true, false), (t[B].Value.On, t[B].Disabled));   // it can still be turned off
    }

    [Fact]
    public void Mantles_panels_and_its_switches_that_did_not_answer()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        t.Page.Change("notifications.panels", false);
        Assert.Equal("""settings.switcher {"winKeys":false}""", w.Road.Last("settings.switcher"));
        Assert.False(t["notifications.panels"].Value.On);
        w.Mantle["switcher"] = SystemWorld.Parse("""{"ok":false,"reason":"it was stopped"}""");
        t.AdvanceMs(10_000);
        Assert.Equal((true, "Mantle's switches could not be read: it was stopped"), (t["notifications.panels"].Disabled, t["notifications.panels"].Reason));
    }

    [Fact]
    public void The_senders_wait_then_stand_by_name_with_their_picture()
    {
        var w = new SystemWorld();
        w.Notify["apps"] = new JsonArray(
            new JsonObject { ["app"] = "a.last", ["name"] = "zebra", ["enabled"] = true, ["priority"] = 0 },
            new JsonObject { ["app"] = "z.first", ["name"] = "Apple pie", ["enabled"] = true, ["priority"] = 0, ["icon"] = "data:made-up" },
            new JsonObject { ["app"] = "m.middle", ["name"] = "mango", ["enabled"] = true, ["priority"] = 0 });
        var read = w.Road.Hold("sysnotify.get");
        using var t = Open(w);
        Assert.True(t[P + "apps"].Waiting);
        read.Reply(w.Notify.ToJsonString());
        Assert.Equal(["Apple pie", "mango", "zebra"], t[P + "apps"].Items.Select(i => i.Item.Label));
        Assert.Equal("data:made-up", t.ItemOf(P + "apps", "z.first").Item.Icon);
    }

    [Fact]
    public void All_three_reads_go_out_together_and_again_every_ten_seconds()
    {
        var w = new SystemWorld();
        using var t = Open(w);
        void Each(int times) => Assert.All(new[] { "sysnotify.get", "settings.mantle", "toasts.state" }, n => Assert.Equal((n, times), (n, w.Road.Count(n))));
        Each(1);
        t.AdvanceMs(10_500); Each(2);
        t.Page.Hide(); t.AdvanceMs(60_000); Each(2);
        Assert.Equal(["Notifications", "Focus", "Sounds and lock screen", "Mantle", "Notifications from apps and other senders"], t.Page.View.Cards.Select(c => c.Title));
        // the quiet line stands right under what the banners do now
        var ids = t.Page.View.Rows.Select(r => r.Id).ToList();
        Assert.Equal(ids.IndexOf(B + ".state") + 1, ids.IndexOf(B + ".status"));
    }
}
