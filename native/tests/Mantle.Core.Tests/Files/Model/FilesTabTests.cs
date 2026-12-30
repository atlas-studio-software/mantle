using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Files.Model;
using Xunit;

namespace Mantle.Core.Tests.Files.Model;

/// <summary>One tab: history, streaming, refreshing and what is selected afterwards (ui/files/files.js 237-442, 469-604).</summary>
public sealed class FilesTabTests
{
    static JsonElement J(string s) { using var d = JsonDocument.Parse(s.Replace('\'', '"')); return d.RootElement.Clone(); }
    static JsonElement Files(params string[] names) => J("[" + string.Join(",", names.Select(n => $"{{'n':'{n}','d':{(n.Contains('.') ? 0 : 1)},'s':1,'m':5,'c':5,'a':32}}")) + "]");
    static string Shown(FilesTab t) => string.Join(",", t.Arr.Shown.Select(x => x.N));
    static string Selected(FilesTab t) => string.Join(",", t.Sel.Items.Select(x => x.N));
    static void Answer(FilesTab t, string job, long now, params string[] names)
    {
        Assert.True(t.OnList(t.Ask, true, null, J($"{{'path':{JsonSerializer.Serialize(t.Path)},'parent':null,'crumbs':[],'job':'{job}'}}"), now));
        t.OnItems(job, Files(names), true, null, now);
    }
    static FilesTab At(string path, params string[] names) { var t = new FilesTab("t1"); Assert.True(t.Go(path, 0)); Answer(t, "j1", 0, names); return t; }

    [Fact]
    public void Back_restores_scroll_and_the_old_row_forward_only_the_scroll()
    {
        var t = At(@"C:\a", "one", "two", "three");
        t.Scroll = 140;
        t.Sel.Only(1);
        string was = Selected(t);
        t.Go(@"C:\a\two", 100);
        Assert.True(t.CanBack); Assert.False(t.CanForward);
        Answer(t, "j2", 100, "x.txt");
        t.Scroll = 30; t.Sel.Only(0);
        Assert.True(t.Back(200));
        Assert.Equal((@"C:\a", 140d), (t.Path, t.TakeScroll()!.Value));
        Answer(t, "j3", 200, "one", "two", "three");
        Assert.Equal(was, Selected(t));
        Assert.True(t.Forward(300));
        Assert.Equal(30d, t.TakeScroll());
        Answer(t, "j4", 300, "x.txt");
        Assert.Equal("", Selected(t));
        Assert.False(t.CanForward);
    }

    [Fact]
    public void Up_selects_the_folder_it_came_from_and_ends_at_this_pc()
    {
        var t = At(@"C:\a\Two", "x.txt");
        Assert.True(t.Up(10));
        Answer(t, "j2", 10, "one", "two");                      // the disk's own spelling wins
        Assert.Equal("two", Selected(t));
        Assert.True(t.Up(20));
        Assert.Equal(@"C:\", t.Path);
        Assert.True(t.Up(30));
        Assert.Equal((FilesModel.ThisPc, "place"), (t.Path, t.Kind));
        t.OnList(t.Ask, true, null, J(@"{'path':'mantle:thispc','drives':[{'path':'C:\\','label':'Disk','ready':true,'total':100,'free':50}],'known':[{'key':'music','path':'C:\\m'}],'network':[]}"), 30);
        Assert.Equal("Disk (C:)", Selected(t));
        Assert.Equal(new[] { "Folders", "Drives" }, t.Arr.Groups!.Select(g => g.Label));
        Assert.False(t.CanUp);
    }

    [Fact]
    public void Something_that_is_not_a_path_changes_nothing()
    {
        var t = At(@"C:\a", "one");
        Assert.False(t.Go("nonsense", 5));
        Assert.Equal((@"C:\a", "one", false), (t.Path, Shown(t), t.CanBack));
    }

    [Fact]
    public void Rows_that_come_before_the_answer_are_kept_and_strangers_are_not()
    {
        var t = new FilesTab("t1");
        t.Go(@"C:\a", 0);
        t.OnItems("j9", Files("b.txt"), false, null, 1);
        t.OnItems("other", Files("no.txt"), true, null, 1);
        Assert.Equal("", Shown(t));
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\a','job':'j9'}"), 2);
        Assert.Equal("b.txt", Shown(t));
        Assert.True(t.Loading);
        t.OnItems("j9", Files("a.txt"), true, null, 3);
        Assert.Equal(("a.txt,b.txt", false), (Shown(t), t.Loading));
    }

    [Fact]
    public void The_answer_of_an_earlier_folder_is_dropped()
    {
        var t = new FilesTab("t1");
        t.Go(@"C:\a", 0); int old = t.Ask;
        t.Go(@"C:\b", 1);
        Assert.False(t.OnList(old, true, null, J(@"{'path':'C:\\a','job':'j1'}"), 2));
        Assert.Equal(@"C:\b", t.Path);
    }

    [Fact]
    public void Streaming_shows_the_first_rows_at_once_then_at_most_every_150_ms()
    {
        var t = new FilesTab("t1");
        t.Go(@"C:\a", 0);
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\a','job':'j1'}"), 0);
        t.OnItems("j1", Files("c.txt"), false, null, 1000);
        Assert.Equal("c.txt", Shown(t));
        t.OnItems("j1", Files("b.txt"), false, null, 1050);
        Assert.Equal(("c.txt", 1150L), (Shown(t), t.DueAt));
        t.Due(1100); Assert.Equal("c.txt", Shown(t));
        t.Due(1150); Assert.Equal(("b.txt,c.txt", 0L), (Shown(t), t.DueAt));
    }

    [Fact]
    public void A_refresh_swaps_in_one_go_and_keeps_the_selection()
    {
        var t = At(@"C:\a", "a.txt", "b.txt", "c.txt");
        t.Sel.Range(1, 2, false);
        Assert.True(t.Refresh(10));
        Assert.Null(t.TakeScroll() is 0 ? null : "scrolled");
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\a','job':'j2'}"), 11);
        t.OnItems("j2", Files("a0.txt"), false, null, 12);
        Assert.Equal("a.txt,b.txt,c.txt", Shown(t));            // nothing flickers while it collects
        t.OnItems("j2", Files("b.txt", "c.txt", "d.txt"), true, null, 13);
        Assert.Equal(("a0.txt,b.txt,c.txt,d.txt", "b.txt,c.txt"), (Shown(t), Selected(t)));
    }

    [Fact]
    public void A_refresh_that_fails_keeps_the_rows_and_says_so_an_opening_that_fails_shows_why()
    {
        var t = At(@"C:\a", "a.txt");
        t.Refresh(10);
        t.OnList(t.Ask, false, "Access is denied. (0x80070005)", default, 11);
        Assert.Equal("a.txt", Shown(t));
        Assert.Null(t.Error);
        Assert.Contains("could not be refreshed. Windows did not allow this", t.TakeNotice());
        t.Go(@"C:\b", 20);
        t.OnList(t.Ask, false, "Access is denied. (0x80070005)", default, 21);
        Assert.StartsWith("Windows did not allow this", t.Error);
        Assert.False(t.Loading);
        Assert.True(t.Refresh(30));                             // try again starts over
        Assert.Equal((null, true), (t.Error, t.Loading));
    }

    [Fact]
    public void Wanted_rows_are_selected_when_they_appear_for_eight_seconds()
    {
        var t = At(@"C:\a", "a.txt");
        t.Want(new[] { "new.txt" }, 100);
        t.Refresh(200);
        Answer(t, "j2", 200, "a.txt", "new.txt");
        Assert.Equal(("new.txt", 1), (Selected(t), t.TakeReveal()));
        t.Want(new[] { "late.txt" }, 1000);
        t.Refresh(9500); Answer(t, "j3", 9500, "a.txt", "new.txt");
        t.Refresh(9600); Answer(t, "j4", 9600, "a.txt", "late.txt", "new.txt");
        Assert.Equal("new.txt", Selected(t));
    }

    [Fact]
    public void After_a_delete_the_next_row_is_selected()
    {
        var t = At(@"C:\a", "a.txt", "b.txt", "c.txt");
        t.Sel.Only(1);
        t.WantNeighbour(10);
        t.Refresh(20); Answer(t, "j2", 20, "a.txt", "c.txt");
        Assert.Equal("c.txt", Selected(t));
    }

    [Fact]
    public void Each_kind_of_place_starts_with_its_own_order_and_a_saved_view_wins()
    {
        var t = new FilesTab("t1");
        t.Go(FilesModel.Recycle, 0); Assert.Equal(("details", "deleted", true), (t.View, t.Sort, t.Desc));
        t.Go(FilesModel.Home, 0); Assert.Equal(("details", "date", true), (t.View, t.Sort, t.Desc));
        t.Go(@"C:\a", 0); Assert.Equal(("details", "name", false), (t.View, t.Sort, t.Desc));
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\a','job':'j1','view':{'view':'grid','sort':'size','dir':'desc','group':'type','size':'large'}}"), 1);
        Assert.Equal(("grid", "size", true, "type", "large"), (t.View, t.Sort, t.Desc, t.Group, t.Size));
        t.SortBy("size", 2); Assert.False(t.Desc);
        t.SortBy("date", 3); Assert.True(t.Desc);
        t.SortBy("name", 4); Assert.False(t.Desc);
        Assert.Equal("asc", (string?)t.ViewArgs()["dir"]);
    }

    [Fact]
    public void Home_shows_pins_then_recent_files()
    {
        var t = new FilesTab("t1");
        t.Go(FilesModel.Home, 0);
        t.OnList(t.Ask, true, null, J("{'path':'mantle:home'}"), 1);
        Assert.True(t.Loading);
        t.OnHome(t.Ask, true, null, J(@"{'pins':[{'path':'C:\\p','label':'Pics','d':1,'missing':true}],'recent':[{'path':'C:\\d\\r.txt','n':'r.txt','d':0,'m':9}],'recentWhy':'off'}"), 2);
        Assert.Equal(("Pics,r.txt", "off", false), (Shown(t), t.RecentWhy, t.Loading));
        Assert.True(t.Arr.Shown[0].Missing);
        Assert.Equal(new[] { "Pinned", "Recent" }, t.Arr.Groups!.Select(g => g.Label));
        Assert.Equal(@"C:\d\r.txt", t.PathOf(t.Arr.Shown[1]));
    }

    [Fact]
    public void A_pinned_folder_on_Home_is_never_what_is_cut_renamed_deleted_or_packed()
    {
        var t = new FilesTab("t1");
        t.Go(FilesModel.Home, 0);
        t.OnList(t.Ask, true, null, J("{'path':'mantle:home'}"), 1);
        t.OnHome(t.Ask, true, null, J(@"{'pins':[{'path':'C:\\docs','label':'Documents','d':1}],'recent':[{'path':'C:\\docs\\r.txt','n':'r.txt','d':0,'m':9}]}"), 2);
        t.Sel.Only(0);
        Assert.Equal((1, 0, false), (t.Sel.Count, t.Own.Count, t.AnyOwn));
        t.Sel.All();
        Assert.Equal((2, @"C:\docs\r.txt", true), (t.Sel.Count, string.Join(",", t.Own.Select(t.PathOf)), t.AnyOwn));
        // a drive is no file either; in a real folder everything chosen counts
        t.Go(FilesModel.ThisPc, 3);
        Assert.Empty(t.Own);
        t.Go(@"C:\docs", 4);
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\docs','job':'j1'}"), 5);
        t.OnItems("j1", Files("a.txt", "b.txt"), true, null, 6);
        t.Sel.All();
        Assert.Equal((2, true), (t.Own.Count, t.AnyOwn));
    }

    [Fact]
    public void A_change_shows_in_the_tabs_of_that_folder_and_one_at_a_drives_root_also_on_This_PC()
    {
        FilesTab At(string path) { var t = new FilesTab("t"); t.Go(path, 0); return t; }
        Assert.True(At(@"C:\Work").ShowsChangeIn(new[] { @"D:\x", @"c:\work" }));
        Assert.False(At(@"C:\Work").ShowsChangeIn(new[] { @"C:\Work\sub", @"C:\", null }));
        Assert.True(At(FilesModel.ThisPc).ShowsChangeIn(new[] { @"D:\" }));
        Assert.False(At(FilesModel.ThisPc).ShowsChangeIn(new[] { @"D:\x" }));
        Assert.False(At(FilesModel.Home).ShowsChangeIn(new[] { @"D:\" }));
    }

    [Fact]
    public void A_folder_in_the_cloud_gets_its_status_also_when_the_cloud_is_known_late()
    {
        var t = new FilesTab("t1");
        t.Go(@"C:\cloud\work", 0);
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\cloud\\work','job':'j1'}"), 1);
        t.OnItems("j1", Files("a.txt"), true, null, 2);
        Assert.Equal((false, false), (t.InCloud, t.Cols.Any(c => c.Id == "status")));
        t.CloudAt(@"c:\Cloud\", 3);
        Assert.Equal((true, true, true), (t.InCloud, t.Cols.Any(c => c.Id == "status"), t.Arr.Shown[0].Cloud));
        t.Go(@"C:\cloudy", 4);                                               // only the name starts the same
        Assert.Equal((false, false), (t.InCloud, t.Cols.Any(c => c.Id == "status")));
        t.Go(@"C:\cloud", 5);
        Assert.Equal((true, true), (t.InCloud, t.Cols.Any(c => c.Id == "status")));
    }

    [Fact]
    public void A_failure_that_something_newer_covered_comes_back_and_is_never_kept_twice()
    {
        var n = new FilesNews<int>();
        n.Say("Not copied", "in use", true, 1);
        n.Say("Copied 1 item", null, false, 2);
        n.Say("Copied 2 items", null, false, 3);
        Assert.Equal(("Not copied", 1), (n.Gone()!.Text, n.Now!.More));
        n.Say("Not deleted", null, true, 4);
        n.Say("Not copied", "in use", true, 5);                               // the same words again: once is enough
        Assert.Equal("Not deleted", n.Gone()!.Text);
        Assert.Null(n.Gone());
        Assert.Null(n.Now);
        for (int i = 0; i < 20; i++) n.Say("Failure " + i, null, true, i);
        int left = 0;
        while (n.Gone() != null) left++;
        Assert.Equal(FilesNews<int>.Kept, left);
    }

    [Fact]
    public void A_saved_view_shows_at_once_until_the_real_rows_are_complete()
    {
        var t = new FilesTab("t1");
        t.Go(@"C:\a", 0);
        t.ShowCache(J(@"{'path':'C:\\a','at':7,'items':[{'n':'old.txt','d':0,'s':1,'m':1,'c':1,'a':32}]}"), 1);
        Assert.Equal(("old.txt", true, true), (Shown(t), t.FromCache, t.Loading));
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\a','job':'j1'}"), 2);
        t.OnItems("j1", Files("new.txt"), false, null, 3);
        Assert.Equal("old.txt", Shown(t));
        t.OnItems("j1", Files("x.txt"), true, null, 4);
        Assert.Equal(("new.txt,x.txt", false, false), (Shown(t), t.FromCache, t.Loading));
    }

    [Fact]
    public void A_deleted_result_leaves_the_list_and_a_renamed_one_stays_chosen()
    {
        var t = At(@"C:\a", "a.txt");
        t.StartSearch("rep", false, 10);
        t.SearchStarted("s1", null, 11);
        t.OnFound("s1", J(@"[{'n':'rep1.txt','p':'C:\\a\\x\\rep1.txt'},{'n':'rep2.txt','p':'C:\\a\\x\\rep2.txt'}]"), true, false, 0, null, 400);
        t.Drop(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"c:\A\x\REP1.txt" }, 410);
        Assert.Equal("rep2.txt", Shown(t));
        t.Renamed(@"C:\a\x\rep2.txt", @"C:\a\x\new.txt", 420);
        Assert.Equal(("new.txt", @"C:\a\x\new.txt", 1), (Shown(t), t.PathOf(t.Arr.Shown[0]), t.Sel.Count));
    }

    [Fact]
    public void A_view_pressed_while_the_folder_is_read_stays_and_keeps_the_rest_of_the_saved_one()
    {
        var t = new FilesTab("t1");
        t.Go(@"C:\a", 1);
        t.SetView("grid", null, 2);
        Assert.True(t.ViewPressedEarly);
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\a','job':'j1','view':{'view':'details','sort':'date','dir':'desc'}}"), 3);
        Assert.Equal(("grid", "date", true, false), (t.View, t.Sort, t.Desc, t.ViewPressedEarly));
        t.Go(@"C:\b", 4);
        t.OnList(t.Ask, true, null, J(@"{'path':'C:\\b','job':'j2','view':{'view':'details'}}"), 5);
        Assert.Equal("details", t.View);
    }

    [Theory]
    [InlineData("grid", "grid")]
    [InlineData("list", "details")]
    [InlineData("details", "details")]
    public void A_search_keeps_the_grid_sorts_by_name_and_gives_the_folders_view_back(string folder, string results)
    {
        var t = At(@"C:\a", "a.txt");
        t.SetView(folder, "large", 5); t.SetSort("date", true, 6);
        t.StartSearch("rep", false, 10);
        Assert.Equal((results, "large", "name", false, "none"), (t.View, t.Size, t.Sort, t.Desc, t.Group));
        t.EndSearch(20);
        Assert.Equal((folder, "large", "date", true), (t.View, t.Size, t.Sort, t.Desc));
    }

    [Fact]
    public void Searching_shows_results_and_up_leads_back_to_the_folder()
    {
        var t = At(@"C:\a", "a.txt");
        t.Scroll = 50;
        Assert.True(t.StartSearch("rep", false, 10));
        t.OnFound("s1", J(@"[{'n':'rep.txt','d':0,'s':1,'m':1,'p':'C:\\a\\deep\\rep.txt'}]"), false, false, 0, null, 11);
        t.SearchStarted("s1", null, 12);
        t.OnFound("s1", default, true, true, 2, null, 400);
        Assert.Equal(("rep.txt", true, true, 2d), (Shown(t), t.SearchDone, t.Capped, t.Denied));
        Assert.Equal(@"C:\a\deep", t.Arr.Shown[0].Loc);
        Assert.False(t.Refresh(401));
        Assert.True(t.Up(500));
        Assert.Equal((false, @"C:\a", 50d), (t.Searching, t.Path, t.TakeScroll()!.Value));
        Answer(t, "j5", 501, "a.txt");
        Assert.Equal("a.txt", Shown(t));
        t.Go(FilesModel.Home, 600);
        Assert.False(t.StartSearch("x", false, 601));
    }
}
