using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Kit;

public class ShellTests
{
    readonly ListPage _procs = new("Processes", 10), _details = new("Details", 60);
    readonly PlainPage _settings = new("Settings", 90, PagePlace.Foot);

    (string, Func<TaskPage>)[] Pages => new (string, Func<TaskPage>)[]
    { ("settings", () => _settings), ("details", () => _details), ("processes", () => _procs) };

    ShellRig Rig(ManualTime time, bool test = false, bool admin = false) => new ShellRig(time).Start(test, admin, null, Pages);

    static async Task Open(ShellRig r, string? page = null) { r.Shell.Open(page); r.Shell.View(true, true); await r.Settle(); }

    // ------------------------------------------------------------------ the first look

    [Fact]
    public void A_new_window_opens_with_the_last_list_and_memory_and_its_own_first_list_takes_their_place() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        Assert.False(r.Shell.World.Old);
        r.Shell.Close();
        Assert.NotNull(r.Kept);
        Assert.DoesNotContain(r.Saved, s => s.Value.ToJsonString().Contains("notes.exe"));    // names of programs: in memory only

        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.snapshot"] = _ => new(gate.Task);
        r.Start(false, false, null, Pages);
        Assert.Null(r.Kept);                                       // one copy: the new window has it now
        _procs.Samples = 0;
        r.Shell.Open();
        r.Shell.View(true, true);                                  // nothing has been read yet
        Assert.Equal((true, 1, StateKind.Ready), (r.Shell.World.Old, _procs.Samples, r.Shell.State.Kind));
        Assert.Equal((10, 4L, 16L), (r.Shell.World.Snap!.Procs.Single().Pid, (long)r.Shell.World.Mem!.Used, (long)r.Shell.World.Mem.Total));

        gate.SetResult(ShellRig.Ok(ShellRig.Snap(9_000_000, ShellRig.Proc(10, "notes.exe", cpu: 90_000_000), ShellRig.Proc(11, "draw.exe"))));
        await r.Settle();
        Assert.Equal((false, 2), (r.Shell.World.Old, r.Shell.World.Snap!.Procs.Count));
        Assert.Null(r.Shell.World.Prev);                           // and no rate is counted over the gap
    });

    [Fact]
    public void A_total_without_the_memory_in_use_is_no_number_and_not_0() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(1000, ShellRig.Proc(10, "notes.exe")).Replace("\"used\":4,", ""));
        await Open(r);
        Assert.Single(r.Shell.World.Snap!.Procs);
        Assert.Null(r.Shell.World.Mem);
    });

    // ------------------------------------------------------------------ pages

    [Fact]
    public void The_rail_goes_by_place_then_order_and_a_page_that_cannot_be_made_is_named_on_itself_only() => HostLoop.Run(async (loop, time) =>
    {
        var r = new ShellRig(time).Start(false, false, null, Pages.Append(("services", () => throw new SaidException("no list"))).ToArray());
        Assert.Equal(new[] { "processes", "details", "services", "settings" }, r.Shell.Rail.Select(e => e.Id));
        Assert.Equal(new[] { true, false, false, false }, r.Shell.Rail.Select(e => e.Here));
        await Open(r, "services");
        Assert.Equal("The Services page did not build (no list).", r.Shell.State.Text);
        Assert.Equal("Services", r.Shell.Title);
        r.Shell.Go("details");
        await r.Settle();
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Id == "page");
        Assert.DoesNotContain(r.Log, l => l.Contains("no list"));
    });

    [Fact]
    public void Opening_goes_to_the_page_asked_for_else_the_start_page_and_an_unknown_one_is_Processes() => HostLoop.Run(async (loop, time) =>
    {
        var r = new ShellRig(time);
        r.Saved["tm"] = new JsonObject { ["startPage"] = "details" };
        r.Start(false, false, null, Pages);
        Assert.Equal("details", r.Shell.PageId);
        await Open(r, "settings");
        Assert.Equal("settings", r.Shell.PageId);
        r.Shell.Open(); Assert.Equal("details", r.Shell.PageId);
        r.Shell.Open("apps"); Assert.Equal("processes", r.Shell.PageId);
        r.Shell.Open("nowhere"); Assert.Equal("processes", r.Shell.PageId);
        Assert.Equal("processes", r.Saved["lastView"].GetValue<string>());
    });

    [Fact]
    public void A_page_is_told_when_it_comes_and_goes_and_what_it_was_opened_with() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Shell.Open("details", new PageArg(10, "70"));
        Assert.Empty(_details.Did);                 // not on screen yet
        r.Shell.View(true, true);
        await r.Settle();
        Assert.Equal(new[] { "shown" }, _details.Did);
        Assert.Equal(10, _details.Arg!.Pid);
        r.Shell.Go("processes");
        Assert.Equal(new[] { "shown", "hidden" }, _details.Did);
        r.Shell.View(false, false);
        Assert.Equal(new[] { "shown", "hidden" }, _procs.Did);
        r.Shell.View(true, true);
        Assert.Equal("shown", _procs.Did[^1]);
        Assert.Null(_procs.Arg);
    });

    // ------------------------------------------------------------------ the rail and the width

    [Fact]
    public void The_rail_folds_to_icons_when_the_window_is_narrow_and_opens_over_the_page_there() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await r.Settle();
        Assert.Equal(RailLook.Open, r.Shell.RailLook);
        r.Shell.ToggleRail();
        Assert.Equal((RailLook.Icons, "Open navigation", "closed"), (r.Shell.RailLook, r.Shell.RailTip, r.Saved["rail"].GetValue<string>()));
        r.Shell.ToggleRail();
        r.Shell.Width = 899;
        Assert.Equal(RailLook.Icons, r.Shell.RailLook);
        r.Shell.ToggleRail();
        Assert.Equal((RailLook.Over, "open"), (r.Shell.RailLook, r.Saved["rail"].GetValue<string>()));
        r.Shell.Go("details");
        Assert.Equal(RailLook.Icons, r.Shell.RailLook);
        r.Shell.Width = 719;
        Assert.True(_details.List.Narrow);
        r.Shell.Width = 900;
        Assert.Equal((RailLook.Open, false), (r.Shell.RailLook, _details.List.Narrow));
    });

    // ------------------------------------------------------------------ the search box and the keys

    [Fact]
    public void The_search_stays_from_page_to_page_and_is_greyed_where_there_is_no_list() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        r.Shell.SetSearch("fabrikam");
        Assert.Equal(1, _procs.List.Found);
        r.Shell.Go("settings");
        Assert.Equal((false, "Search works on the list pages"), (r.Shell.CanSearch, r.Shell.SearchTip));
        Assert.Equal(ShellAsk.Handled, r.Shell.Press(new("F", Ctrl: true)));
        r.Shell.Go("details");
        await r.Settle();
        Assert.Equal((true, "Search (Ctrl+F)", 1), (r.Shell.CanSearch, r.Shell.SearchTip, _details.List.Found));
        r.Shell.SetSearch("zzz");
        Assert.Equal(new PageState(StateKind.NoResults, "No results for “zzz”.", TaskShell.ClearDo, "Clear search"), r.Shell.State);
        await r.Shell.PickAsync(r.Shell.State.Do!);
        Assert.Equal(("", 2), (r.Shell.Search, _details.List.Found));
    });

    [Fact]
    public void Every_key_of_Windows_task_manager_works() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        Assert.Equal(ShellAsk.FocusSearch, r.Shell.Press(new("F", Ctrl: true)));
        Assert.Equal(ShellAsk.FocusSearch, r.Shell.Press(new("F3")));
        Assert.Equal(ShellAsk.FocusTable, r.Shell.Press(new("Tab", Ctrl: true)));
        Assert.Equal("details", r.Shell.PageId);
        r.Shell.Press(new("Tab", Ctrl: true, Shift: true)); r.Shell.Press(new("Tab", Ctrl: true, Shift: true));
        Assert.Equal("settings", r.Shell.PageId);
        r.Shell.Press(new("Tab", Ctrl: true));
        Assert.Equal("processes", r.Shell.PageId);
        await r.Settle();
        var asked = r.Count("taskmgr.snapshot");
        Assert.Equal(ShellAsk.Handled, r.Shell.Press(new("F5")));
        Assert.Equal(asked + 1, r.Count("taskmgr.snapshot"));
        await r.Settle();
        Assert.Equal(ShellAsk.Handled, r.Shell.Press(new("E", Alt: true)));
        Assert.Contains("end", _procs.Did);
        Assert.Equal(ShellAsk.Handled, r.Shell.Press(new("C", Ctrl: true)));   // the page's own
        Assert.Equal(ShellAsk.None, r.Shell.Press(new("Q")));
    });

    [Fact]
    public void Esc_closes_the_menu_then_the_rail_then_empties_the_search() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        r.Shell.SetSearch("co");
        r.Shell.Width = 700;
        r.Shell.ToggleRail();
        r.Shell.ShowRowMenu("1");
        Assert.NotNull(r.Shell.Menu);
        r.Shell.Press(new("Escape"));
        Assert.Null(r.Shell.Menu);
        Assert.Equal((RailLook.Over, "co"), (r.Shell.RailLook, r.Shell.Search));
        r.Shell.Press(new("Escape"));
        Assert.Equal((RailLook.Icons, "co"), (r.Shell.RailLook, r.Shell.Search));
        Assert.Equal(ShellAsk.Handled, r.Shell.Press(new("Escape")));
        Assert.Equal("", r.Shell.Search);
        Assert.Equal(ShellAsk.None, r.Shell.Press(new("Escape")));
    });

    [Fact]
    public void In_the_search_box_down_goes_to_the_first_row_and_Esc_empties_it_and_then_leaves() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        r.Shell.SetSearch("draw");
        Assert.Equal(ShellAsk.FocusTable, r.Shell.SearchDown());
        Assert.Equal("2", _procs.List.Selected!.Key);
        Assert.Equal(ShellAsk.Handled, r.Shell.SearchEscape());
        Assert.Equal("", r.Shell.Search);
        Assert.Equal(ShellAsk.FocusTable, r.Shell.SearchEscape());
        r.Shell.SetSearch("zzz");
        Assert.Equal(ShellAsk.None, r.Shell.SearchDown());
    });

    // ------------------------------------------------------------------ the bar and the menus

    [Fact]
    public void The_bar_follows_the_chosen_row_at_once() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        var told = new List<ShellPart>();
        r.Shell.Changed += told.Add;
        ShellPart Of(Action a) { told.Clear(); a(); return told.Aggregate((ShellPart)0, (x, y) => x | y); }

        Assert.True(Of(() => _procs.List.Select("2")).HasFlag(ShellPart.Bar), "the buttons do not hear of the chosen row");
        Assert.False(Of(() => _procs.List.Select("2")).HasFlag(ShellPart.Bar), "the same row again makes the buttons again");
        Assert.True(Of(() => _procs.List.Select(null)).HasFlag(ShellPart.Bar), "the buttons do not hear that no row is chosen");
    });

    [Fact]
    public void The_bar_starts_with_Run_new_task_and_the_rest_is_under_See_more() => HostLoop.Run(async (loop, time) =>
    {
        _procs.Buttons = new[] { new PageCommand("end", "End task", "M0 0") { Keys = "Delete", Off = "Choose a process first." }, new PageCommand("svc", "Open Services", "M0 0") { More = true, Tip = "Windows' own" } };
        var r = Rig(time);
        await Open(r);
        Assert.Equal(new[] { "Run new task", "End task" }, r.Shell.Commands.Select(c => c.Label));
        Assert.Equal("Choose a process first.", r.Shell.Commands[1].Hint);
        Assert.Equal("End task (Delete)", (r.Shell.Commands[1] with { Off = null }).Hint);
        Assert.Equal(("svc", "Windows' own"), (r.Shell.More.Single().Do, r.Shell.More.Single().Tip));
        r.Shell.Go("settings");
        Assert.Single(r.Shell.Commands);
        Assert.Empty(r.Shell.More);
    });

    [Fact]
    public void A_row_menu_chooses_the_row_holds_the_order_and_does_what_is_lit() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        r.Shell.ShowRowMenu("2");
        Assert.Equal(("row", "2", "2"), (r.Shell.Menu!.Owner, r.Shell.Menu.Row!.Key, _procs.List.Selected!.Key));
        Assert.True(_procs.List.Held);
        r.Shell.Menu.Model.Point(1);
        await r.Shell.PressMenuAsync();             // into the submenu
        Assert.Equal(1, r.Shell.Menu.Model.Depth);
        r.Shell.Menu.Model.Point(0);
        await r.Shell.PressMenuAsync();
        Assert.Null(r.Shell.Menu);
        Assert.False(_procs.List.Held);
        Assert.Equal("do in 2", _procs.Did[^1]);
        r.Shell.ShowMenu("cmd:x", new[] { new MenuItem("A", "a") });
        r.Shell.ShowMenu("cmd:x", new[] { new MenuItem("A", "a") });
        Assert.Null(r.Shell.Menu);                  // the button again closes it
    });

    [Fact]
    public void The_heading_menu_hides_a_column_and_Select_columns_changes_nothing_until_OK() => HostLoop.Run(async (loop, time) =>
    {
        var page = new WidePage();
        var r = new ShellRig(time).Start(false, false, null, ("processes", () => page));
        await Open(r);
        r.Shell.ShowHeadMenu();
        Assert.Contains(r.Shell.Menu!.Model.Items, i => i.Do == TableDo.Column + "pid" && i.Checked == true);
        r.Shell.CloseMenu();
        await r.Shell.PickAsync(TableDo.Column + "pid");
        Assert.False(page.List.IsShown("pid"));
        Assert.NotNull(r.Saved["tbl.processes"]);
        var choosing = r.Shell.PickAsync(TableDo.Columns);
        var body = Assert.IsType<ColumnsBody>(r.Shell.Asks.Now!.Question.Body);
        Assert.Equal("body", r.Shell.Asks.Now.Focus);
        body.Set("pid", true);
        Assert.False(page.List.IsShown("pid"));
        await r.Shell.Asks.Now.PressAsync("ok");
        await choosing;
        Assert.True(page.List.IsShown("pid"));
        choosing = r.Shell.PickAsync(TableDo.Columns);
        ((ColumnsBody)r.Shell.Asks.Now!.Question.Body!).Set("pid", false);
        r.Shell.Asks.Now.Cancel();
        await choosing;
        Assert.True(page.List.IsShown("pid"));
        // the next window starts with what was kept
        await r.Shell.PickAsync(TableDo.Column + "pid");
        var again = new WidePage();
        var r2 = new ShellRig(time);
        r2.Saved["tbl.processes"] = r.Saved["tbl.processes"];
        r2.Start(false, false, null, ("processes", () => again));
        Assert.False(again.List.IsShown("pid"));
    });

    sealed class WidePage : TaskPage
    {
        public override string Title => "Processes";
        public override string Icon => "M0 0";
        public override int Order => 1;
        public readonly Table<Row> List = new(new TableSpec<Row>("w", new[]
        { new Column<Row>("name", "Name") { Words = r => r.Name, Fixed = true }, new Column<Row>("pid", "PID") { Words = r => r.Id } }, r => r.Id));
        public override ITaskTable Table => List;
        public override void Sampled() => List.Update(new[] { new Row("1", "Contoso Notes") });
    }

    // ------------------------------------------------------------------ samples

    [Theory]
    [InlineData("high", 500, 3000)]
    [InlineData("normal", 1000, 3000)]
    [InlineData("low", 4000, 4000)]
    public void It_samples_at_the_chosen_speed_and_no_faster_than_3_s_behind_other_windows(string speed, int front, int behind) => HostLoop.Run(async (loop, time) =>
    {
        var r = new ShellRig(time);
        r.Saved["tm"] = new JsonObject { ["updateSpeed"] = speed };
        r.Start(false, false, null, Pages);
        await Open(r);
        await r.Pass(300);                          // the early second one
        Assert.Equal(2, r.Count("taskmgr.snapshot"));
        await r.Pass(front - 1); Assert.Equal(2, r.Count("taskmgr.snapshot"));
        await r.Pass(1); Assert.Equal(3, r.Count("taskmgr.snapshot"));
        r.Shell.View(true, false);
        await r.Pass(behind - 1); Assert.Equal(3, r.Count("taskmgr.snapshot"));
        await r.Pass(1); Assert.Equal(4, r.Count("taskmgr.snapshot"));
    });

    static async Task Next(ShellRig r, int ms)
    {
        var n = r.Count("taskmgr.snapshot");
        await r.Pass(ms - 1); Assert.Equal(n, r.Count("taskmgr.snapshot"));
        await r.Pass(1); Assert.Equal(n + 1, r.Count("taskmgr.snapshot"));
    }

    [Fact]
    public void The_second_list_comes_300_ms_after_the_first_so_the_rates_are_there_and_then_the_normal_beat() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        for (var i = 0; i < 2; i++)
        {
            Assert.Null(r.Shell.World.Prev);
            await Next(r, 300);
            Assert.NotNull(r.Shell.World.Prev);
            await Next(r, 1000);
            await Next(r, 1000);
            r.Shell.View(false, false);
            await r.Pass(60000);
            r.Shell.View(true, true);               // and the same when it is shown again
            await r.Settle();
        }
    });

    [Fact]
    public void A_list_read_while_it_was_being_hidden_is_nothing_to_compare_the_next_opening_with() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        var late = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.snapshot"] = _ => new(late.Task);
        await Open(r);
        r.Shell.View(false, false);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(61000, ShellRig.Proc(10, "notes.exe")));
        late.SetResult(ShellRig.Ok(ShellRig.Snap(1000, ShellRig.Proc(10, "notes.exe"))));
        await r.Settle();
        await r.Pass(60000);
        Assert.Equal((1, false), (r.Count("taskmgr.snapshot"), r.Shell.Ticking));

        r.Shell.View(true, true);
        await r.Settle();
        Assert.Equal(2, r.Count("taskmgr.snapshot"));
        Assert.Null(r.Shell.World.Prev);            // no rate over the minute nobody watched
        await Next(r, 300);
        Assert.NotNull(r.Shell.World.Prev);
        await Next(r, 1000);
    });

    [Fact]
    public void A_second_list_that_is_not_read_is_asked_for_again_at_the_normal_beat() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        r.Fail("taskmgr.snapshot", "it broke");
        await Next(r, 300);
        await Next(r, 1000);
        await Next(r, 1000);
    });

    [Fact]
    public void A_first_list_that_is_not_read_is_asked_for_again_at_the_normal_beat_and_the_one_after_it_comes_soon() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Fail("taskmgr.snapshot", "it broke");
        await Open(r);
        await Next(r, 1000);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(1000, ShellRig.Proc(10, "notes.exe")));
        await Next(r, 1000);
        await Next(r, 300);
        await Next(r, 1000);
    });

    [Fact]
    public void Paused_there_is_no_second_list_and_a_change_of_focus_keeps_the_short_wait() => HostLoop.Run(async (loop, time) =>
    {
        var r = new ShellRig(time);
        r.Saved["tm"] = new JsonObject { ["updateSpeed"] = "paused" };
        r.Start(false, false, null, Pages);
        await Open(r);
        await r.Pass(60000);
        Assert.Equal((1, false), (r.Count("taskmgr.snapshot"), r.Shell.Ticking));

        r = Rig(time);
        await Open(r);
        await r.Pass(100);
        r.Shell.View(true, false);
        await Next(r, 300);
        await Next(r, 3000);
    });

    [Fact]
    public void Nothing_is_asked_while_it_is_hidden_minimised_or_closed() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        r.Shell.Open();
        await r.Pass(10000);
        Assert.Empty(r.Calls);
        r.Shell.View(true, true); await r.Settle();
        r.Shell.View(true, false, minimized: true);
        var n = r.Calls.Count;
        await r.Pass(20000);
        await r.Shell.RefreshAsync();
        Assert.Equal((n, false, 0), (r.Calls.Count, r.Shell.Ticking, time.PendingTimers));
        r.Shell.View(true, true); await r.Settle();
        Assert.True(r.Calls.Count > n);
        Assert.Null(r.Shell.World.Prev);            // no rate over the time away
        await r.Pass(1000);
        Assert.NotNull(r.Shell.World.Prev);
        r.Shell.Close();
        n = r.Calls.Count;
        await r.Pass(20000);
        Assert.Equal(n, r.Calls.Count);
    });

    [Fact]
    public void Paused_stops_the_samples_says_so_and_F5_reads_once() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r);
        Assert.True((await r.Shell.SetAsync("updateSpeed", "paused")).Ok);
        var n = r.Count("taskmgr.snapshot");
        await r.Pass(60000);
        Assert.Equal(n, r.Count("taskmgr.snapshot"));
        var note = r.Shell.Notes.Single(x => x.Id == "paused");
        Assert.Equal(("Updates are paused (Settings > Real time update speed). F5 refreshes once.", true), (note.Text, note.Quiet));
        r.Shell.Press(new("F5"));
        await r.Pass(60000);
        Assert.Equal(n + 1, r.Count("taskmgr.snapshot"));
        await r.Shell.SetAsync("updateSpeed", "normal");
        await r.Pass(1000);
        Assert.Equal(n + 2, r.Count("taskmgr.snapshot"));
        Assert.DoesNotContain(r.Shell.Notes, x => x.Id == "paused");
    });

    [Fact]
    public void Only_the_page_on_screen_reads_each_at_its_own_pace_and_after_the_list_when_it_needs_it() => HostLoop.Run(async (loop, time) =>
    {
        _details.Asks = new[]
        {
            new PageRead("d", "x.details") { AfterList = true },
            new PageRead("slow", "x.slow") { Every = TimeSpan.FromSeconds(5) },
            new PageRead("not", "x.not") { Args = _ => null },
        };
        var r = Rig(time);
        foreach (var v in new[] { "x.details", "x.slow" }) r.Answer(v, "{}");
        await Open(r);
        Assert.Equal(0, r.Count("x.details") + r.Count("x.slow"));
        r.Shell.Go("details"); await r.Settle();
        Assert.Equal((1, 1, 0), (r.Count("x.details"), r.Count("x.slow"), r.Count("x.not")));
        Assert.True(r.Calls.FindLastIndex(c => c.Is("taskmgr.snapshot")) < r.Calls.FindLastIndex(c => c.Is("x.details")));
        Assert.True(r.Calls.FindLastIndex(c => c.Is("x.slow")) < r.Calls.FindLastIndex(c => c.Is("x.details")));
        for (var i = 0; i < 4; i++) await r.Pass(1000);
        Assert.Equal((5, 1), (r.Count("x.details"), r.Count("x.slow")));
        await r.Pass(1000);
        Assert.Equal(2, r.Count("x.slow"));
        r.Shell.Press(new("F5")); await r.Settle();
        Assert.Equal(3, r.Count("x.slow"));
        r.Shell.Go("processes"); await r.Settle();
        var n = r.Count("x.details");
        await r.Pass(1000);
        Assert.Equal(n, r.Count("x.details"));
    });

    [Fact]
    public void A_slow_read_beside_the_sample_does_not_hold_it_up_and_an_answer_for_a_page_left_is_dropped() => HostLoop.Run(async (loop, time) =>
    {
        _details.Asks = new[] { new PageRead("h", "x.history") { Beside = true, Every = TimeSpan.FromSeconds(60) } };
        var r = Rig(time);
        var late = new TaskCompletionSource<PlatformReply>();
        r.Own["x.history"] = _ => new(late.Task);
        await Open(r, "details");
        await r.Pass(1000); await r.Pass(1000);
        Assert.Equal((3, 1), (r.Count("taskmgr.snapshot"), r.Count("x.history")));
        Assert.Equal(ReadState.Waiting, r.Shell.ReadOf("h").State);
        r.Shell.Go("processes");
        late.SetResult(ShellRig.Ok("{}"));
        await r.Settle();
        Assert.DoesNotContain("take h", _details.Did);
        r.Own["x.history"] = _ => new(ShellRig.Ok("{}"));
        r.Shell.Go("details"); await r.Settle();
        Assert.Contains("take h", _details.Did);
        Assert.Equal(ReadState.Ready, r.Shell.ReadOf("h").State);
    });

    [Fact]
    public void Two_samples_never_run_at_once() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        var late = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.snapshot"] = _ => new(late.Task);
        await Open(r);
        for (var i = 0; i < 5; i++) { r.Shell.Press(new("F5")); await r.Pass(1000); }
        Assert.Equal(1, r.Count("taskmgr.snapshot"));
        Assert.Equal((StateKind.Reading, "Reading..."), (r.Shell.State.Kind, r.Shell.State.Text));
        r.Answer("taskmgr.snapshot", ShellRig.Snap(2000, ShellRig.Proc(10, "notes.exe")));
        late.SetResult(ShellRig.Ok(ShellRig.Snap(1000, ShellRig.Proc(10, "notes.exe"))));
        await r.Settle();
        Assert.Equal((2, StateKind.Ready), (r.Count("taskmgr.snapshot"), r.Shell.State.Kind));
    });

    // ------------------------------------------------------------------ states and notes

    [Fact]
    public void A_list_that_cannot_be_read_says_why_and_old_rows_stay_with_a_note() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        _procs.Rows = () => Array.Empty<Row>();
        r.Fail("taskmgr.snapshot", "it broke");
        await Open(r);
        Assert.Equal((StateKind.Failed, "Mantle could not read the list of running apps (it broke). Trying again."), (r.Shell.State.Kind, r.Shell.State.Text));
        Assert.Contains("task manager: the list was not read (Failed)", r.Log);
        r.Fail("taskmgr.snapshot", "no answer", PlatformOutcome.TimedOut);
        await r.Pass(1000);
        Assert.Equal("Mantle could not read the list of running apps: Windows took too long to answer. Trying again.", r.Shell.State.Text);
        r.Fail("taskmgr.snapshot", "unknown command taskmgr.snapshot");
        await r.Pass(1000);
        Assert.Equal((StateKind.TooOld, TaskShell.WindowsDo, "Open Windows Task Manager"), (r.Shell.State.Kind, r.Shell.State.Do, r.Shell.State.DoLabel));
        Assert.Equal("Mantle's helper program is an older version without the task manager: restart Mantle to update it", r.Shell.State.Text);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(3000, ShellRig.Proc(10, "notes.exe")));
        await r.Pass(1000);
        Assert.Equal((StateKind.Empty, "Nothing to show."), (r.Shell.State.Kind, r.Shell.State.Text));
        _procs.Rows = () => new[] { new Row("1", "Contoso Notes") };
        await r.Pass(1000);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        r.Fail("taskmgr.snapshot", "it broke");
        await r.Pass(1000);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.Contains("(it broke)", r.Shell.Notes.Single(n => n.Id == "read").Text);
        Assert.DoesNotContain(r.Log, l => l.Contains("it broke"));
    });

    [Fact]
    public void A_page_that_waits_for_its_own_read_has_that_reads_state() => HostLoop.Run(async (loop, time) =>
    {
        _details.Needs = "d";
        _details.Rows = () => Array.Empty<Row>();
        _details.Asks = new[] { new PageRead("d", "x.details") };
        var r = Rig(time);
        r.Fail("x.details", "unknown command x.details");
        await Open(r, "details");
        Assert.Equal((StateKind.TooOld, "This Mantle doesn't read this page yet: its helper needs updating.", TaskShell.WindowsDo), (r.Shell.State.Kind, r.Shell.State.Text, r.Shell.State.Do));
        r.Fail("x.details", "Windows was busy");
        await r.Pass(1000);
        Assert.Equal((StateKind.Failed, "Windows was busy"), (r.Shell.State.Kind, r.Shell.State.Text));
        Assert.Contains("failed d: Windows was busy", _details.Did);
        await r.Shell.PickAsync(TaskShell.WindowsDo);
        Assert.Equal(Outside.Run, r.Opened.Single().What);
        r.Shell.Go("settings"); await r.Settle();
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
    });

    [Fact]
    public void A_page_that_throws_says_so_on_itself_and_the_samples_go_on() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        _procs.Rows = () => throw new SaidException("bad row");
        await Open(r);
        Assert.Equal("The Processes page could not draw (bad row).", r.Shell.State.Text);
        _procs.Rows = () => new[] { new Row("1", "Contoso Notes") };
        await r.Pass(1000);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Id == "page");
    });

    [Fact]
    public void A_no_stays_on_the_note_line_until_the_next_yes_and_a_refusal_offers_the_set_up() => HostLoop.Run(async (loop, time) =>
    {
        var set = 0;
        var r = new ShellRig(time).Start(false, false, () => { set++; return new(OpAnswer.No("the prompt was closed")); }, Pages);
        await Open(r);
        _procs.Do = _ => OpAnswer.No("It would not close.");
        await r.Shell.PickAsync("end");
        await r.Pass(1000);
        Assert.Equal("It would not close.", r.Shell.Notes.Single().Text);
        _procs.Do = _ => OpAnswer.Cancel;
        await r.Shell.PickAsync("end");
        Assert.Single(r.Shell.Notes);
        _procs.Do = _ => OpAnswer.Yes;
        await r.Shell.PickAsync("end");
        Assert.Empty(r.Shell.Notes);
        _procs.Do = _ => new OpAnswer(false) { NeedsAdmin = true };
        await r.Shell.PickAsync("end");
        var note = r.Shell.Notes.Single();
        Assert.Equal(("Windows needs administrator rights for this.", TaskShell.SetUpDo, "Set up administrator access"), (note.Text, note.Do, note.DoLabel));
        Assert.Equal("One Windows prompt, once: Mantle then does admin tasks without asking again", note.DoTip);
        await r.Shell.PickAsync(note.Do!);
        Assert.Equal((1, "Administrator access was not set up: the prompt was closed"), (set, r.Shell.Notes.Single().Text));
        await r.Shell.PickAsync("nothing here knows this");
        r.Shell.SetNote("glass", "The glass is off."); r.Shell.SetNote("glass", null);
        Assert.DoesNotContain(r.Shell.Notes, n => n.Id == "glass");
    });

    [Fact]
    public void A_command_nobody_has_and_one_that_throws_are_said() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        await Open(r, "settings");
        await r.Shell.PickAsync("fly");
        Assert.Equal("This Mantle can't do that yet (no \"fly\" command).", r.Shell.Notes.Single().Text);
        r.Shell.Go("processes");
        _procs.Do = _ => throw new SaidException("oh");
        await r.Shell.PickAsync("end");
        Assert.Equal("That did not work (oh).", r.Shell.Notes.Single().Text);
    });

    [Fact]
    public void A_choice_that_is_not_saved_says_so_and_a_setting_then_stays_as_it_was() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time, test: true);
        await Open(r);
        Assert.Equal("Test Mantle: every action only says what it would do.", r.Shell.Notes.Single().Text);
        r.SaveWhy = "the disk is full";
        Assert.False((await r.Shell.SetAsync("alwaysOnTop", true)).Ok);
        Assert.False(r.Shell.Settings.AlwaysOnTop);
        Assert.Equal("not saved: the disk is full", r.Shell.Notes[0].Text);
        r.SaveWhy = null;
        Assert.True((await r.Shell.SetAsync("alwaysOnTop", true)).Ok);
        Assert.True(r.Shell.Settings.AlwaysOnTop);
        Assert.True(r.Saved["tm"]["alwaysOnTop"]!.GetValue<bool>());
        Assert.Equal("\"nope\" is not a Task Manager setting", (await r.Shell.SetAsync("nope", true)).Reason);
    });

    // ------------------------------------------------------------------ the shared numbers

    [Fact]
    public void The_network_trace_runs_only_while_a_page_that_shows_it_is_on_screen() => HostLoop.Run(async (loop, time) =>
    {
        _procs.Asks = new[] { PageRead.Net };
        var none = Rig(time);
        await Open(none);
        Assert.Equal(World.NetNeedsAdmin, none.Shell.World.NetWhy);
        Assert.Equal(0, none.Count("taskmgr.netsample"));

        var r = Rig(time, admin: true);
        r.Admin["taskmgr.netsample"] = a => new(ShellRig.Ok(a["action"]!.GetValue<string>() == "read"
            ? """{"running":true,"rows":[{"pid":10,"sendBps":100,"recvBps":50},{"pid":10,"sendBps":1,"recvBps":null}]}""" : "{}"));
        await Open(r);
        string[] Did() => r.Calls.Where(c => c.Is("taskmgr.netsample")).Select(c => c.Args["action"]!.GetValue<string>()).ToArray();
        Assert.Equal(new[] { "start", "read" }, Did());
        Assert.Equal(151, r.Shell.World.Net![10]);
        await r.Pass(1000);
        Assert.Equal(new[] { "start", "read", "read" }, Did());
        r.Shell.Go("details"); await r.Settle();
        Assert.Equal("stop", Did()[^1]);
        Assert.Null(r.Shell.World.Net);
        r.Shell.Go("processes"); await r.Settle();
        r.Shell.Close(); await r.Settle();
        Assert.Equal(new[] { "start", "read", "read", "stop", "start", "read", "stop" }, Did());
    });

    [Fact]
    public void A_trace_that_does_not_start_is_tried_again_after_half_a_minute() => HostLoop.Run(async (loop, time) =>
    {
        _procs.Asks = new[] { PageRead.Net };
        var r = Rig(time, admin: true);
        r.Admin["taskmgr.netsample"] = _ => new(PlatformReply.Fail(PlatformOutcome.Failed, "Windows is busy"));
        await Open(r);
        for (var i = 0; i < 29; i++) await r.Pass(1000);
        Assert.Equal((1, "Windows is busy"), (r.Count("taskmgr.netsample"), r.Shell.World.NetWhy));
        await r.Pass(1300);                         // the beat runs from the early second sample
        Assert.Equal(2, r.Count("taskmgr.netsample"));
    });

    [Fact]
    public void Icons_are_read_a_few_at_a_time_once_each_and_a_missing_one_says_so() => HostLoop.Run(async (loop, time) =>
    {
        var r = Rig(time);
        for (var i = 0; i < 8; i++) r.Shell.Icons.Of($"C:\\Apps\\a{i}.exe");
        Assert.Equal(new IconLook(null, null), r.Shell.Icons.Of("C:\\Apps\\A0.exe"));
        await Open(r);
        Assert.Equal("Windows had no icon for it", r.Shell.Icons.Of("C:\\Apps\\a5.exe").Why);
        Assert.Null(r.Shell.Icons.Of("C:\\Apps\\a6.exe").Why);
        await r.Pass(1000);
        Assert.NotNull(r.Shell.Icons.Of("C:\\Apps\\a7.exe").Why);
        Assert.NotNull(r.Shell.Icons.Of(null).Why);
    });

    [Fact]
    public void The_network_trace_stops_when_the_window_is_put_away() => HostLoop.Run(async (loop, time) =>
    {
        _procs.Asks = new[] { PageRead.Net };
        var r = Rig(time, admin: true);
        r.Admin["taskmgr.netsample"] = a => new(ShellRig.Ok(a["action"]!.GetValue<string>() == "read" ? """{"running":true,"rows":[]}""" : "{}"));
        await Open(r);
        string Last() => r.Calls.Last(c => c.Is("taskmgr.netsample")).Args["action"]!.GetValue<string>();
        Assert.Equal("read", Last());
        r.Shell.View(false, false); await r.Settle();
        Assert.Equal("stop", Last());
        var sent = r.Count("taskmgr.netsample");
        for (var i = 0; i < 5; i++) await r.Pass(1000);
        Assert.Equal(sent, r.Count("taskmgr.netsample"));
        r.Shell.View(true, true); await r.Pass(1000); await r.Pass(1000);
        Assert.Equal("read", Last());
    });
}
