using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// SETM, Keyboard shortcuts (settings.js V.shortcuts), and SNAP-104: the five snap keys are listed there with their words.
public class ShortcutsPageTests
{
    static PageTest Open(MantleFakes pc) => PageTest.Open("shortcuts", ShortcutsPage.Page, pc.Road);

    [Fact]
    public void Every_key_says_what_it_does_whose_it_is_and_whether_Mantle_has_it()
    {
        using var t = Open(new("notes", "snap"));
        var row = t["shortcuts.Win+Left"];
        Assert.Equal("Win+Left", row.Label);
        Assert.StartsWith("Snap the window left\nPart of Window snapping", row.Help);
        Assert.Equal((true, Tone.Ok, "Mantle has it", (string?)null), (row.Value.On, row.Tone, row.Info, row.Reason));
        var all = t.Page.View.Rows.Count(r => r.Def is ToggleRow);
        Assert.Equal($"{all} keys Mantle can own · {all} live now", t["shortcuts.list"].Label);
        Assert.Contains("Rebinding is not available yet", t["shortcuts.list"].Help);
    }

    [Fact]
    public void The_five_snap_keys_are_listed_in_their_own_words_and_share_the_features_switch()
    {
        var pc = new MantleFakes("snap");
        using var t = Open(pc);
        var snap = t.Page.View.Rows.Where(r => r.Def is ToggleRow && r.Help!.Contains("Part of Window snapping")).ToArray();
        Assert.Equal(
            ["Win+Left: Snap the window left", "Win+Right: Snap the window right", "Win+Up: Maximise or snap up", "Win+Down: Restore or minimise", "Win+Z: Snap layouts"],
            snap.Select(r => r.Label + ": " + r.Help!.Split('\n')[0]));

        t.Page.Change("shortcuts.Win+Z", false);
        Assert.Equal("""settings.enable {"feature":"snap","on":false}""", pc.Road.Last("settings.enable"));
        foreach (var r in snap) Assert.Equal((false, Tone.None, "Off"), (t[r.Id].Value.On, t[r.Id].Tone, t[r.Id].Info));
        t.Page.Change("shortcuts.Win+Left", true);
        foreach (var r in snap) Assert.Equal((true, Tone.Ok), (t[r.Id].Value.On, t[r.Id].Tone));
        Assert.Equal(2, pc.Road.Count("settings.enable"));
    }

    [Fact]
    public void Win_N_and_Win_A_are_one_switch()
    {
        var pc = new MantleFakes();
        using var t = Open(pc);
        Assert.Equal("Notifications\nPart of Mantle's panels", t["shortcuts.Win+N"].Help);
        Assert.Equal("Quick settings\nPart of Mantle's panels", t["shortcuts.Win+A"].Help);
        t.Page.Change("shortcuts.Win+N", false);
        Assert.Equal("""settings.switcher {"winKeys":false}""", pc.Road.Last("settings.switcher"));
        Assert.Equal((false, false, true), (t["shortcuts.Win+N"].Value.On, t["shortcuts.Win+A"].Value.On, t["shortcuts.Alt+Tab"].Value.On));
        t.Page.Change("shortcuts.Win+A", true);
        Assert.Equal((true, true), (t["shortcuts.Win+N"].Value.On, t["shortcuts.Win+A"].Value.On));
        t.Page.Change("shortcuts.Alt+Tab", false);
        Assert.Equal("""settings.switcher {"altTab":false}""", pc.Road.Last("settings.switcher"));
    }

    [Fact]
    public void A_key_that_is_on_but_not_Mantles_says_why()
    {
        var pc = new MantleFakes("notes", "snap");
        pc["snap"] = pc["snap"] with { Keys = false, KeysReason = "another program holds it" };
        pc["notes"] = pc["notes"] with { Keys = false, KeysReason = null! };
        using var t = Open(pc);
        Assert.Equal((true, Tone.Warn, "Another program holds it", (string?)null), (t["shortcuts.Win+Z"].Value.On, t["shortcuts.Win+Z"].Tone, t["shortcuts.Win+Z"].Reason, t["shortcuts.Win+Z"].Info));
        var notes = t.Page.View.Rows.First(r => r.Help?.Contains("Part of " + pc["notes"].Label) == true);
        Assert.Equal("Not live, and no reason came back", notes.Reason);
        Assert.EndsWith("· 3 live now", t["shortcuts.list"].Label);   // the switcher's three
    }

    [Fact]
    public void While_Mantle_rests_the_keys_are_Windows_own()
    {
        var pc = new MantleFakes("snap");
        pc["snap"] = pc["snap"] with { Keys = false, Resting = "a game runs" };
        using var t = Open(pc);
        Assert.Equal("Windows' own while Mantle rests (a game runs)", t["shortcuts.Win+Up"].Reason);
    }

    [Fact]
    public void A_switch_that_did_not_take_goes_back_and_says_why()
    {
        var pc = new MantleFakes("snap");
        pc.Road.Answer("settings.enable", """{"ok":false,"reason":"the settings file could not be saved"}""");
        using var t = Open(pc);
        t.Page.Change("shortcuts.Win+Down", false);
        Assert.True(t["shortcuts.Win+Down"].Value.On);
        Assert.Contains("the settings file could not be saved", t["shortcuts.Win+Down"].Reason, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void It_follows_a_change_made_elsewhere_and_an_unreadable_list_says_so()
    {
        var pc = new MantleFakes("snap");
        using var t = Open(pc);
        pc["snap"] = pc["snap"] with { Enabled = false, Keys = false };
        pc.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.False(t["shortcuts.Win+Left"].Value.On);

        pc.Road.Answer("settings.mantle", """{"ok":false,"reason":"it is off"}""");
        using var bad = Open(pc);
        Assert.Contains("it is off", bad["shortcuts.list"].Reason, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(bad.Page.View.Rows, r => r.Def is ToggleRow);
    }
}
