using System;
using System.Linq;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Generated;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The section the window's own tests open. It must hold every kind of row, and its made-up answers must work.
public class SettingsTestPagesTests
{
    static (PageTest T, FakeRoad Road) Open(string page)
    {
        var real = new FakeRoad { Test = true }.Answer("settings.mantle", """{"ok":true,"features":[{"name":"run","enabled":true,"options":[]},{"name":"screenshot","enabled":true,"options":[{"key":"mode","value":"window"},{"key":"autoSave","value":true}]},{"name":"screenrec","enabled":true,"options":[{"key":"fps","value":60}]}]}""");
        var def = SettingsTestPages.Source.Pages.First(p => p.Id == page).Make();
        long now = 1000;
        return (PageTest.Open(SettingsTestPages.Section, def, real, through: new SettingsTestPages.Road(real, () => now)), real);
    }

    [Fact]
    public void They_load_beside_the_real_ones_with_one_page_down_and_every_kind_in_them()
    {
        Assert.DoesNotContain(SettingsCatalog.All, s => s.Id == SettingsTestPages.Section);   // never in the app's own list
        var map = new SettingsMap([.. SettingsCatalog.All, SettingsTestPages.Source]);
        Assert.Contains("made to fail", Assert.Single(map.Faults));
        var rows = map.Sections.First(s => s.Id == SettingsTestPages.Section).Pages.SelectMany(p => p.Def.Rows).Select(r => r.GetType()).ToHashSet();
        var kinds = typeof(RowDef).Assembly.GetTypes().Where(k => k.IsSubclassOf(typeof(RowDef)) && k != typeof(HomeTilesRow));   // Home has the cards
        Assert.Empty(kinds.Except(rows).Select(k => k.Name));
    }

    [Fact]
    public void Its_rows_say_what_was_changed_and_the_refused_one_springs_back()
    {
        var (t, _) = Open("rows");
        using var _t = t;
        Assert.Equal(("window", 60d, true), (t["ex.shotmode"].Value.Text, t["ex.fps"].Value.Number, t["ex.feature"].Value.On));
        Assert.Equal(new UsedBar(0.42), t["ex.used"].Data);
        Assert.True(t["ex.admin"].Shield);
        t.Page.Change("ex.toggle", true); t.AdvanceMs(1000);
        Assert.True(t["ex.toggle"].Value.On);
        t.Page.Change("ex.refuse", true); t.AdvanceMs(1000);
        Assert.False(t["ex.refuse"].Value.On);
        Assert.Contains(SettingsTestPages.Refusal, t["ex.refuse"].Reason);
        Assert.False(t.Has("ex.keep"));   // nothing to keep: no row
        t.Page.Press("ex.start"); t.AdvanceMs(1000);
        Assert.True(t["ex.keep"].KeepOrBack);
    }

    [Fact]
    public void Its_lists_answer_and_the_read_that_fails_comes_back()
    {
        var (t, _) = Open("pictures");
        using (t)
        {
            Assert.Equal(["Example mouse", "Example headset"], t["ex.list"].Items!.Select(i => i.Item.Label));
            t.Page.Press("ex.nets", "open", "n1");
            t.Page.Change("ex.password", "wrong"); t.Page.Press("ex.join"); t.AdvanceMs(1000);
            Assert.Contains("the password is wrong", t["ex.join"].Reason);
            Assert.Equal(50d, t["ex.mixer.player_exe"].Value.Number);
            t.Page.Change("ex.walls", "lake"); t.AdvanceMs(1000);
            Assert.Equal("lake", t["ex.walls"].Value.Text);
        }
        var (l, _) = Open("late");
        using (l) Assert.NotNull(l["ex.late"].Reason);
    }

    [Fact]
    public void A_search_beside_the_real_pages_finds_the_made_up_slider()
    {
        var found = new SettingsSearch(new SettingsMap([.. SettingsCatalog.All, SettingsTestPages.Source]), Reading.Waiting, []).For("volume").All;
        Assert.Contains(found.Take(4), f => f.Id == "ex.slider");   // what the window's own test types, and then presses
    }
}
