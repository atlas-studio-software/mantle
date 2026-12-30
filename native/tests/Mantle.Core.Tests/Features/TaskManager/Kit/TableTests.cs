using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Kit;

// TM-082..090: ui/taskmgr/taskmgr.js table(), as a model. The drawing is lane 2's.
public class TableTests
{
    internal sealed record Row(string Key, string Name, double? Mem = null, double? Cpu = null, string? Pub = null, IReadOnlyList<Row>? Kids = null, bool Reading = false, RowNote? Note = null);

    private static Table<Row> Make(int dir = 0, bool noSort = false, string? by = null) => new(new TableSpec<Row>("t", new[]
    {
        new Column<Row>("name", "Name") { Words = r => r.Name, Flex = true, Fixed = true, Width = 180, Narrow = 134 },
        new Column<Row>("pub", "Publisher") { Words = r => r.Pub, Shown = false, Width = 170, Why = _ => "Windows did not say" },
        new Column<Row>("cpu", "CPU") { Value = r => r.Cpu, Format = v => Fmt.Pct(v), Heat = r => Fmt.Heat(r.Cpu, 0.1, 5, 15, 40, 75), Total = () => new Total("31%", "All", true) },
        new Column<Row>("mem", "Memory") { Value = r => r.Mem, Format = v => Fmt.Mb(v), Why = r => r.Key.StartsWith('w') ? "" : null },
        new Column<Row>("gpu", "GPU memory") { Value = _ => 1, Shown = false, Menu = "GPU" },
        new Column<Row>("state", "State") { Words = r => r.Name, By = r => r.Key, Shown = false, Listed = false },
        new Column<Row>("own", "Own") { Value = _ => 1, Shown = false, Listed = false },
    }, r => r.Key)
    {
        SortBy = by, SortDir = dir, NoSort = noSort,
        CanOpen = r => r.Kids is { Count: > 0 } || r.Reading,
        Children = r => r.Reading ? null : r.Kids,
        Match = (r, q) => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase),
        Note = r => r.Note,
    });

    private static string Names(Table<Row> t) => string.Join(" ", t.Rows.Select(i => i.Row?.Name ?? i.Title));

    private static Row[] Abc() => new[] { new Row("1", "beta", 10), new Row("2", "Alpha", 30), new Row("3", "gamma", 20) };

    [Fact]
    public void Words_sort_a_to_z_numbers_biggest_first_and_the_same_heading_turns_it_round()
    {
        var t = Make();
        t.Update(Abc());
        Assert.Equal("Alpha beta gamma", Names(t));
        t.SortBy("mem");
        Assert.Equal("Alpha gamma beta", Names(t));
        Assert.Equal(-1, t.Heads.Single(h => h.Id == "mem").Sorted);
        t.SortBy("mem");
        Assert.Equal("beta gamma Alpha", Names(t));
        t.SortBy("name");
        Assert.Equal("Alpha beta gamma", Names(t));
        Assert.Equal(0, t.Heads.Single(h => h.Id == "mem").Sorted);
    }

    [Fact]
    public void A_row_without_the_value_is_last_both_ways_and_equal_ones_go_by_key()
    {
        var t = Make(by: "cpu");
        t.Update(new[] { new Row("4", "none"), new Row("3", "c", Cpu: 5), new Row("1", "a", Cpu: 5), new Row("2", "b", Cpu: 9) });
        Assert.Equal("b a c none", Names(t));
        t.SortBy("cpu");
        Assert.Equal("a c b none", Names(t));
    }

    [Fact]
    public void A_missing_value_is_a_dash_with_why_and_a_blank_one_is_blank()
    {
        var t = Make();
        t.SetShown("pub", true);
        t.Update(new[] { new Row("1", "a"), new Row("w1", "window") });
        Assert.Equal(new[] { "name", "pub", "cpu", "mem" }, t.Heads.Select(h => h.Id));
        Assert.Equal(("—", "Windows did not say", true), (t["1"]!.Cells[1].Text, t["1"]!.Cells[1].Tip, t["1"]!.Cells[1].Missing));
        Assert.Equal(("—", "Not reported"), (t["1"]!.Cells[2].Text, t["1"]!.Cells[2].Tip));
        Assert.Equal(Cell.Blank, t["w1"]!.Cells[3]);
        var c = t.Update(new[] { new Row("1", "a", Cpu: 5), new Row("w1", "window") });
        Assert.Equal("1", Assert.Single(c.Items).Key);
        Assert.Equal(("5.0%", 2, false), (t["1"]!.Cells[2].Text, t["1"]!.Cells[2].Heat, t["1"]!.Cells[2].Missing));
        t.Update(new[] { new Row("1", "a") });
        Assert.True(t["1"]!.Cells[2].Missing);
    }

    [Theory]
    [InlineData("Memory (private)", "Memory (private)", true, null, "Memory (private)")]     // the tooltip is the name already
    [InlineData("CPU time", "Time spent working", true, null, "CPU time\nTime spent working")]
    [InlineData("CPU time", "Time spent working", false, null, "Time spent working")]
    [InlineData("CPU time", "", true, "All of it", "CPU time\nAll of it")]
    [InlineData("CPU", "CPU, all cores", false, "All of it", "CPU, all cores\nAll of it")]
    public void A_heading_cut_off_by_its_column_has_its_whole_name_in_the_tooltip(string title, string tip, bool cut, string? total, string said) =>
        Assert.Equal(said, new Head("x", title, tip, 110, false, true, 0, total is null ? null : new Total("1", total)).TipFor(cut));

    [Fact]
    public void The_same_rows_again_change_nothing_and_a_line_stays_the_same_object()
    {
        var t = Make();
        t.Update(Abc());
        var line = t["2"];
        Assert.False(t.Update(Abc()).Any);
        var c = t.Update(new[] { new Row("1", "beta", 10), new Row("2", "Alpha", 31 * 1048576.0), new Row("3", "gamma", 20) });
        Assert.Same(line, Assert.Single(c.Items));
        Assert.False(c.Order);
        Assert.True(t.Update(Abc().Take(2).ToArray()).Order);
        Assert.Null(t["3"]);
    }

    [Fact]
    public void Groups_have_a_heading_with_a_count_and_an_empty_one_is_left_out_unless_kept()
    {
        var t = Make();
        t.Update(new[]
        {
            new RowGroup<Row>("app", "Apps", Abc()),
            new RowGroup<Row>("bg", "Background processes", Array.Empty<Row>()),
            new RowGroup<Row>("win", "Windows processes", Array.Empty<Row>()) { Keep = true },
        });
        Assert.Equal("Apps (3) Alpha beta gamma Windows processes (0)", Names(t));
        Assert.Equal(ItemKind.Group, t.Items[0].Kind);
        // a row that moves to the other part keeps its line
        var beta = t["1"];
        t.Update(new[] { new RowGroup<Row>("app", "Apps", Abc().Skip(1).ToArray()), new RowGroup<Row>("bg", "Background processes", Abc().Take(1).ToArray()) });
        Assert.Equal("Apps (2) Alpha gamma Background processes (1) beta", Names(t));
        Assert.Same(beta, t["1"]);
        t.Update(new[] { new RowGroup<Row>("app", "Apps", Abc()), new RowGroup<Row>("bg", "Background processes", Array.Empty<Row>()) });
        Assert.Equal("Apps (3) Alpha beta gamma", Names(t));
    }

    private static Row Parent(params Row[] kids) => new("p", "parent", 1, Kids: kids);

    [Fact]
    public void An_open_row_shows_its_children_sorted_the_same_way_or_that_they_are_loading()
    {
        var t = Make();
        var told = new List<string>();
        t.Opened += (r, open) => told.Add(r.Name + (open ? "+" : "-"));
        var rows = new[] { Parent(new Row("2", "z"), new Row("1", "y")), new Row("q", "zeta", Reading: true) };
        t.Update(rows);
        Assert.Equal("parent zeta", Names(t));
        t.OpenAll();
        Assert.Equal("parent y z zeta Loading...", Names(t));
        Assert.Equal(("p>1", 1, "p"), (t.Items[1].Key, t.Items[1].Depth, t.Items[1].Parent));
        Assert.False(t.Select("q>~"));
        t.CloseAll();
        Assert.Equal("parent zeta", Names(t));
        Assert.Equal(new[] { "parent+", "zeta+", "parent-", "zeta-" }, told);
    }

    [Fact]   // a page that reads a row's children when told must find the line it was told about
    public void A_page_is_told_of_an_open_row_when_its_children_are_already_there()
    {
        var t = Make();
        t.Update(new[] { Parent(new Row("2", "z"), new Row("1", "y")) });
        string? seen = null;
        t.Opened += (_, _) => seen = Names(t);
        t.OpenAll();
        Assert.Equal("parent y z", seen);
        t.CloseAll();
        Assert.Equal("parent", seen);
    }

    [Fact]   // a column may show one thing and sort by another
    public void A_column_may_sort_by_other_words_than_it_shows()
    {
        var t = Make(by: "state");
        t.Update(Abc());
        Assert.Equal("beta Alpha gamma", Names(t));
        t.SortBy("state");
        Assert.Equal("gamma Alpha beta", Names(t));
    }

    [Fact]
    public void Rows_keep_their_places_while_the_pointer_is_on_the_list_and_new_ones_go_last()
    {
        var t = Make(by: "mem");
        t.Update(Abc());
        Assert.Equal("Alpha gamma beta", Names(t));
        t.Held = true;
        t.Update(new[] { new Row("1", "beta", 99), new Row("2", "Alpha", 1), new Row("3", "gamma", 50), new Row("5", "small", 60), new Row("4", "big", 500) });
        Assert.Equal("Alpha gamma beta big small", Names(t));
        Assert.Equal("0.0 MB", t["2"]!.Cells[2].Text); // the numbers still move
        t.Update(new[] { new Row("1", "beta", 99), new Row("3", "gamma", 50), new Row("4", "big", 500) });
        Assert.Equal("gamma beta big", Names(t));
        t.SortBy("name"); // asked for: it moves
        Assert.Equal("beta big gamma", Names(t));
        t.SortBy("mem");
        var changes = 0;
        t.Changed += _ => changes++;
        t.Held = false;
        Assert.Equal("big beta gamma", Names(t));
        Assert.Equal(0, changes); // it was already in order
    }

    [Fact]
    public void Letting_go_sorts_at_once()
    {
        var t = Make(by: "mem");
        t.Update(Abc());
        t.Held = true;
        t.Update(new[] { new Row("1", "beta", 99), new Row("2", "Alpha", 1), new Row("3", "gamma", 50) });
        Assert.Equal("Alpha gamma beta", Names(t));
        t.Held = false;
        Assert.Equal("beta gamma Alpha", Names(t));
    }

    [Fact]
    public void Selection_is_by_key_and_goes_with_the_row()
    {
        var t = Make(by: "mem");
        t.Update(Abc());
        Assert.True(t.Select("2"));
        t.Update(new[] { new Row("1", "beta", 99), new Row("2", "Alpha", 1), new Row("3", "gamma", 50) });
        Assert.Equal("Alpha", t.SelectedRow!.Name);
        Assert.True(t["2"]!.Selected);
        TableChange? last = null;
        t.Changed += c => last = c;
        t.Select("1");
        Assert.Equal(new[] { "2", "1" }, last!.Items.Select(i => i.Key));
        Assert.False(last.Order);
        Assert.False(t.Select("nobody"));
        t.Update(Abc().Skip(1).ToArray());
        Assert.Null(t.Selected);
    }

    [Fact]
    public void Keys_move_the_selection_past_headings_and_open_and_close()
    {
        var t = Make();
        t.Update(new[] { new RowGroup<Row>("a", "A", new[] { Parent(new Row("1", "kid")), new Row("q", "quiet") }), new RowGroup<Row>("b", "B", new[] { new Row("z", "last") }) });
        Assert.Equal(TableAsk.None, t.Press(TableKey.Enter, 10));
        Assert.Equal(TableAsk.Moved, t.Press(TableKey.Down, 10));
        Assert.Equal("p", t.Selected!.Key);
        Assert.Equal(TableAsk.None, t.Press(TableKey.Up, 10)); // the heading above is no row
        t.Press(TableKey.Right, 10);
        Assert.Equal("A (2) parent kid quiet B (1) last", Names(t));
        Assert.Equal("p", t.Selected!.Key);
        t.Press(TableKey.Right, 10); Assert.Equal("p>1", t.Selected!.Key);
        Assert.Equal(TableAsk.None, t.Press(TableKey.Right, 10));
        t.Press(TableKey.Left, 10); Assert.Equal("p", t.Selected!.Key);
        t.Press(TableKey.Left, 10); Assert.Equal("A (2) parent quiet B (1) last", Names(t));
        t.Press(TableKey.End, 10); Assert.Equal("z", t.Selected!.Key);
        t.Press(TableKey.Up, 10); Assert.Equal("q", t.Selected!.Key);
        t.Press(TableKey.Home, 10); Assert.Equal("p", t.Selected!.Key);
        Assert.Equal((TableAsk.Enter, TableAsk.Delete, TableAsk.Menu), (t.Press(TableKey.Enter, 10), t.Press(TableKey.Delete, 10), t.Press(TableKey.Menu, 10)));
    }

    [Fact]
    public void Page_keys_go_a_screen_less_one()
    {
        var t = Make();
        t.Update(Enumerable.Range(0, 50).Select(i => new Row($"{i:00}", $"n{i:00}")).ToArray());
        t.Press(TableKey.Home, 11);
        t.Press(TableKey.PageDown, 11); Assert.Equal("10", t.Selected!.Key);
        t.Press(TableKey.PageDown, 11); t.Press(TableKey.PageUp, 11); Assert.Equal("10", t.Selected!.Key);
        t.Press(TableKey.PageUp, 99); Assert.Equal("00", t.Selected!.Key);
        t.Press(TableKey.PageDown, 99); Assert.Equal("49", t.Selected!.Key);
    }

    [Fact]
    public void Typing_goes_to_a_name_and_the_same_letter_goes_to_the_next()
    {
        var t = Make();
        t.Update(new[] { new Row("1", "apple"), new Row("2", "Avocado"), new Row("3", "banana") });
        Assert.True(t.Letter('a', 0)); Assert.Equal("1", t.Selected!.Key);
        Assert.True(t.Letter('v', 500)); Assert.Equal("2", t.Selected!.Key);
        Assert.False(t.Letter('x', 900)); Assert.Equal("2", t.Selected!.Key);
        Assert.True(t.Letter('a', 3000)); Assert.Equal("1", t.Selected!.Key); // round again
        Assert.True(t.Letter('a', 5000)); Assert.Equal("2", t.Selected!.Key);
    }

    [Fact]
    public void Search_leaves_the_rows_that_match_and_counts_both()
    {
        var t = Make();
        t.Update(new[] { new RowGroup<Row>("a", "Apps", Abc()) });
        t.Find = " BET ";
        Assert.Equal("Apps (1) beta", Names(t));
        Assert.Equal((3, 1), (t.Count, t.Found));
        t.Find = "zzz";
        Assert.Empty(t.Items);
        t.Find = "";
        Assert.Equal(4, t.Items.Count);
    }

    [Fact]
    public void Columns_are_chosen_in_their_own_order_and_the_name_always_stays()
    {
        var t = Make();
        var kept = 0;
        t.Kept += () => kept++;
        t.SetShown("name", false);
        Assert.True(t.IsShown("name"));
        t.SetShown("pub", true);
        Assert.Equal(new[] { "name", "pub", "cpu", "mem" }, t.Heads.Select(h => h.Id));
        Assert.Equal(1, kept);
        Assert.Equal(new[] { "pub", "cpu", "mem", "gpu" }, t.Choices().Select(c => c.Id));
        t.Choose(new HashSet<string> { "gpu", "own", "name" });
        Assert.Equal(new[] { "name", "gpu" }, t.Heads.Select(h => h.Id));
        t.Choose(new HashSet<string> { "gpu" });
        Assert.Equal(2, kept);
    }

    [Fact]
    public void The_heading_menu_ticks_what_is_shown_then_the_parts_then_select_columns()
    {
        var m = Make().HeadMenu();
        Assert.Equal(new[] { "Publisher", "CPU", "Memory", "GPU", "", "Select columns" }, m.Select(i => i.Label));
        Assert.Equal((false, true), (m[0].Checked, m[1].Checked));
        Assert.Equal("column:gpu", Assert.Single(m[3].Items).Do);
    }

    [Fact]
    public void Widths_have_a_floor_a_reset_and_a_narrow_size()
    {
        var t = Make();
        double W(string id) => t.Heads.Single(h => h.Id == id).Width;
        Assert.Equal((180, 90), (W("name"), W("cpu")));
        t.Narrow = true;
        Assert.Equal((134, 90), (W("name"), W("cpu")));
        t.Resize("cpu", 3); t.Resize("name", 3);
        Assert.Equal((70, 48), (W("name"), W("cpu")));
        t.ResetWidth("cpu");
        Assert.Equal(90, W("cpu"));
        t.Resize("cpu", double.NaN);
        Assert.Equal(90, W("cpu"));
    }

    [Fact]
    public void What_was_chosen_comes_back_and_junk_does_not()
    {
        var t = Make();
        t.SetShown("pub", true); t.Resize("cpu", 120); t.SortBy("cpu"); t.SortBy("cpu");
        var json = t.Saved.Write().ToJsonString();
        Assert.Equal("""{"vis":["name","pub","cpu","mem"],"w":{"cpu":120},"sort":{"by":"cpu","dir":1}}""", json);
        var u = Make();
        u.Restore(TableSave.Read(JsonNode.Parse(json)));
        Assert.Equal(t.Heads, u.Heads);

        u.Restore(TableSave.Read(JsonNode.Parse("""{"vis":["gone","mem",4],"w":{"gone":80,"mem":"x"},"sort":{"by":"gone","dir":7}}""")));
        Assert.Equal(new[] { "name", "mem" }, u.Heads.Select(h => h.Id));
        Assert.Equal((90, 1), (u.Heads[1].Width, u.Heads[0].Sorted));
        foreach (var junk in new[] { "[]", "4", "null", """{"vis":{},"w":[],"sort":"x"}""" })
        {
            u.Restore(TableSave.Read(JsonNode.Parse(junk)));
            Assert.Equal(new[] { "name", "cpu", "mem" }, u.Heads.Select(h => h.Id));
        }
    }

    [Fact]
    public void A_heading_carries_its_total()
    {
        Assert.Equal(new Total("31%", "All", true), Make().Heads.Single(h => h.Id == "cpu").Total);
    }

    [Fact]
    public void A_rows_outcome_is_a_line_under_it()
    {
        var t = Make();
        t.Update(Abc());
        var rows = Abc();
        rows[0] = rows[0] with { Note = new RowNote("Closing...") };
        Assert.Equal("Closing...", Assert.Single(t.Update(rows).Items).Note!.Text);
        Assert.Null(Assert.Single(t.Update(Abc()).Items).Note);
    }

    [Fact]
    public void A_page_may_keep_its_own_order()
    {
        var t = Make(noSort: true);
        t.Update(Abc());
        t.SortBy("mem");
        Assert.Equal("beta Alpha gamma", Names(t));
        t.Update(Abc().Reverse().ToArray());
        Assert.Equal("gamma Alpha beta", Names(t));
        Assert.All(t.Heads, h => Assert.Equal(0, h.Sorted));
    }

    [Fact]
    public void The_same_key_twice_is_one_line()
    {
        var t = Make();
        t.Update(new[] { new Row("1", "a"), new Row("1", "b") });
        Assert.Equal("a", Names(t));
    }

    // A note beside the name is cut off by the name's column and pushes the name out: only a short "being done" word goes there.
    [Fact]
    public void Only_a_short_word_on_what_is_being_done_stands_beside_the_name()
    {
        foreach (var beside in new[] { "Ending...", "Trimming memory...", "Setting affinity..." }) Assert.False(new RowNote(beside).Under, beside);
        foreach (var under in new[]
        {
            new RowNote("Test Mantle: SampleSvc would be started.", NoteLook.Good),
            new RowNote("Opening Sample Application Suite..."),
            new RowNote("Ending... it is still saving"),
            new RowNote("Not ended", NoteLook.Bad),
            new RowNote("Ending...", Do: "force", DoLabel: "Force close"),
            new RowNote("Ending...") { No = "keep", NoLabel = "Keep" },
        }) Assert.True(under.Under, under.Text);
    }

    // The budget is 400 rows under 4 ms on the laptop. Milliseconds depend on what else runs, so this counts the work instead:
    // each cell read once, only the changed ones written out again, and no full sort when nothing moved.
    [Fact]
    public void Four_hundred_rows_cost_one_read_a_cell_and_only_changed_cells_are_written()
    {
        var t = Make(by: "mem");
        Row[] Rows(int tick) => Enumerable.Range(0, 400).Select(i => new Row($"k{i:000}", $"app {i}", i * 1048576.0 + (i % 20 == 0 ? tick * 1048576.0 / 2 : 0), i % 7)).ToArray();
        t.Update(Rows(0));
        Assert.Equal(400, t.Work.Made);
        var first = t.Work;
        Assert.InRange(first.Compared, 399, 400 * 9 * 2);

        t.Update(Rows(0));
        Assert.Equal(new TableWork(0, 400 * 4, 0, 399), t.Work); // the sort value and three cells

        var c = t.Update(Rows(1));
        Assert.Equal(new TableWork(0, 400 * 4, 20, 399), t.Work);
        Assert.Equal(20, c.Items.Count);
        Assert.False(c.Order);

        t.Update(Rows(9)); // 20 rows jump: one sort, and still only 20 cells
        Assert.Equal((0, 20), (t.Work.Made, t.Work.Formatted));
        Assert.InRange(t.Work.Compared, 400, 400 * 9 * 2);

        t.Update(Rows(9)); // warm, then nothing to allocate for: no garbage per row per tick
        var rows = Rows(9);
        var before = GC.GetAllocatedBytesForCurrentThread();
        t.Update(rows);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8192);
    }
}
