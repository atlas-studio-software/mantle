using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.Search;
using Mantle.Core.Features.LauncherIndex;
using Xunit;

namespace Mantle.Core.Tests.Launcher;

public sealed class LauncherDecisionTests
{
    // ---- keys (LAU-048..050) ----
    [Fact]
    public void Down_and_Up_wrap_and_pages_stop_at_the_ends()
    {
        Assert.Equal(0, LauncherKeys.Move(3, 1, 4));
        Assert.Equal(3, LauncherKeys.Move(0, -1, 4));
        Assert.Equal(0, LauncherKeys.Move(0, 1, 0));
        Assert.Equal(11, LauncherKeys.Page(9, 1, 7, 12));
        Assert.Equal(0, LauncherKeys.Page(3, -1, 7, 12));
        Assert.Equal(8, LauncherKeys.PageSize(360, 40));
        Assert.Equal(1, LauncherKeys.PageSize(0, 40));
        Assert.Equal(1, LauncherKeys.PageSize(40, 40));
    }

    // ---- query memory (LAU-007, 009, 010, 058, 059) ----
    [Fact]
    public void Closed_without_acting_the_text_comes_back_for_ninety_seconds()
    {
        var m = new LauncherMemory();
        Assert.Equal(new LauncherMemory.Start("apps", "", false), m.Open(0));
        m.Closed("apps", "zeph", 1_000);
        Assert.Equal(new LauncherMemory.Start("apps", "zeph", true), m.Open(90_999));
        m.Closed("apps", "zeph", 100_000);
        Assert.Equal("", m.Open(190_000).Query);
    }

    [Fact]
    public void After_an_action_the_next_open_is_clean_unless_he_typed_again()
    {
        var m = new LauncherMemory();
        m.Acted(); m.Closed("apps", "zeph", 0);
        Assert.Equal("", m.Open(10).Query);
        m.Closed("apps", "zeph", 20);
        Assert.Equal("zeph", m.Open(30).Query);                                // the clean open was for once only
        m.Acted(); m.Typed(); m.Closed("apps", "zephy", 40);
        Assert.Equal("zephy", m.Open(50).Query);
    }

    [Fact]
    public void Quick_links_and_Run_keep_nothing_and_search_keeps_its_mode()
    {
        var m = new LauncherMemory();
        m.Closed("quick", "zeph", 0);
        Assert.Equal(new LauncherMemory.Start("apps", "", false), m.Open(10));
        m.Closed("search", "zeph", 20);
        Assert.Equal(new LauncherMemory.Start("search", "zeph", true), m.Open(30));
        m.Closed("search", "", 40);
        Assert.Equal(new LauncherMemory.Start("apps", "", false), m.Open(50));   // nothing typed: no mode to keep either
    }

    [Fact]
    public void An_open_with_its_own_mode_wins_for_two_seconds()
    {
        var m = new LauncherMemory();
        m.Closed("apps", "old", 0);
        m.Pend("search", "new", 100);
        Assert.Equal(new LauncherMemory.Start("search", "new", false), m.Open(200));
        m.Closed("apps", "old", 300);
        m.Pend("search", null, 400);
        Assert.Equal(new LauncherMemory.Start("apps", "old", true), m.Open(2_401));
    }

    // ---- one launch per decision (LAU-095) ----
    [Fact]
    public void The_same_action_on_the_same_row_fires_once()
    {
        var f = new FireOnce();
        Assert.True(f.Take("a", "open", 0));
        Assert.False(f.Take("a", "open", 5_000));                              // still on its way
        f.Done("a", "open");
        Assert.True(f.Take("a", "open", 5_100));
        f.Done("a", "open");
        Assert.False(f.Take("a", "open", 5_599));                              // answered at once, still the same double-click
        Assert.True(f.Take("a", "reveal", 5_599));                             // another action
        Assert.True(f.Take("b", "open", 5_599));                               // another row
    }

    // ---- ask first (LAU-098, 099) ----
    [Fact]
    public void The_first_Enter_arms_and_the_second_confirms()
    {
        var a = new ArmState();
        Assert.Equal(ArmState.Press.Armed, a.Enter("p", 1_000));
        Assert.True(a.Is("p"));
        Assert.Equal(ArmState.Press.TooSoon, a.Enter("p", 1_249));
        Assert.True(a.Is("p"));
        Assert.Equal(ArmState.Press.Confirmed, a.Enter("p", 1_250));
        Assert.Null(a.Id);
    }

    [Fact]
    public void An_arm_ends_by_time_by_Esc_and_by_leaving_the_row()
    {
        var a = new ArmState();
        a.Enter("p", 0);
        Assert.False(a.Expire(4_999));
        Assert.True(a.Expire(5_000));
        a.Enter("p", 0);
        Assert.Equal(ArmState.Press.Armed, a.Enter("p", 5_000));               // too late: it asks again
        Assert.False(a.Leave("p"));
        Assert.True(a.Leave("q"));
        a.Enter("p", 0);
        Assert.Equal(ArmState.Press.Armed, a.Enter("q", 300));                 // another row never inherits a yes
        Assert.True(a.Disarm());
        Assert.False(a.Disarm());
        Assert.False(a.Is("q"));
    }

    // ---- group headings (LAU-048) ----
    static LauncherItem App(string name) => new() { Id = "app:" + name, Kind = "app", Name = name };

    [Fact]
    public void A_groups_first_row_brings_its_heading()
    {
        var v = LauncherGroups.Build("zephyr", [new SearchHit(App("Zephyr Notes"), 900), new SearchHit(App("Zephyr Paint"), 890)], null, null, false, null);
        Assert.Equal(3, v.Flat.Count);                                         // two apps and the web row
        Assert.True(LauncherKeys.FirstOfGroup(v.Groups, 0, out int g0)); Assert.Equal(0, g0);
        Assert.False(LauncherKeys.FirstOfGroup(v.Groups, 1, out _));
        Assert.True(LauncherKeys.FirstOfGroup(v.Groups, 2, out int g2)); Assert.Equal("web", v.Groups[g2].Rows[0].Item.Kind);
        Assert.False(LauncherKeys.FirstOfGroup(v.Groups, 9, out _));
        Assert.Equal(1, LauncherKeys.Keep("app:Zephyr Paint", v.Flat));
        Assert.Equal(0, LauncherKeys.Keep("app:gone", v.Flat));
    }
}
