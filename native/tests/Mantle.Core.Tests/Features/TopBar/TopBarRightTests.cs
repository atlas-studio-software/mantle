using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// The top bar's right side keeps its buttons (the CEO t_f742ea via the EM t_e3d0ea): each stat cell, the timer and the
/// notes button is made once per key (KeptPool) and stays in its panel through every redraw trigger (TopBarRight.Steps
/// never takes a kept child out), so a press in flight is never lost to a redraw. The triggers: timer.state, notes.state,
/// a strip note set (SetNote), its 8 s clear, a timer face changing width (TickCell), stats paused and back (OnStats), and
/// a menu closing over a changed focus (CloseAll -> Render). Plus source pins on the App's RenderRight.
/// </summary>
public class TopBarRightTests
{
    static readonly string[] AllStats = { "cpu", "mem", "gpu", "net", "ping" };

    /// One redraw's wanted order for the new look (tools in their own host) or the electron face (tools in the panel).
    sealed record State(string? Note, string? Paused, string[] Stats);

    static List<string> Order(State s, bool toolsHere) => TopBarRight.Order(s.Note, s.Paused, s.Stats, toolsHere);

    /// The triggers in the order a day might bring them; each note / paused gets a new key, as the App makes them anew.
    static IEnumerable<(string Trigger, State S)> Day()
    {
        var plain = new State(null, null, AllStats);
        yield return ("timer.state", plain);
        yield return ("notes.state", plain);
        yield return ("SetNote", plain with { Note = "topbar.note#1" });
        yield return ("TickCell width change (with the note up)", plain with { Note = "topbar.note#2" });
        yield return ("the 8 s note clear", plain);
        yield return ("OnStats pause", plain with { Paused = "topbar.stats.paused#3" });
        yield return ("SetNote while paused", plain with { Note = "topbar.note#4", Paused = "topbar.stats.paused#5" });
        yield return ("OnStats resume", plain with { Note = "topbar.note#6" });
        yield return ("CloseAll -> Render", plain with { Note = "topbar.note#7" });
        yield return ("the 8 s note clear again", plain);
        yield return ("the GPU reading goes (nogpu)", plain with { Stats = new[] { "cpu", "mem", "net", "ping" } });
        yield return ("and comes back", plain);
    }

    [Theory]
    [InlineData(false)]   // the new look: the tools in their own host
    [InlineData(true)]    // the electron face: the tools in the same panel
    public void Every_redraw_trigger_keeps_the_timer_notes_and_stat_cells_the_same_instances_in_place(bool toolsHere)
    {
        var pool = new KeptPool<object>(k => new object());
        var now = new List<string>();
        var seen = new Dictionary<string, object>(StringComparer.Ordinal);
        // the first render: everything is made
        var first = Order(new State(null, null, AllStats), toolsHere);
        now = TopBarRight.Apply(now, TopBarRight.Steps(now, first, out _));
        foreach (var k in first) seen[k] = pool.Get(k);
        foreach (var k in new[] { TopBarRight.Timer, TopBarRight.Notes }) seen[k] = pool.Get(k);
        int made = pool.Made;
        foreach (var (trigger, s) in Day())
        {
            var want = Order(s, toolsHere);
            var steps = TopBarRight.Steps(now, want, out int moved);
            Assert.Equal(0, moved);
            var both = now.Intersect(want).ToHashSet(StringComparer.Ordinal);
            var removed = steps.Where(x => !x.Insert).Select(x => x.Key).ToList();
            Assert.False(removed.Any(both.Contains), $"{trigger}: a kept child was taken out: {string.Join(", ", removed.Where(both.Contains))}");
            now = TopBarRight.Apply(now, steps);
            Assert.Equal(want, now);
            // every button the redraw shows is the instance made the first time
            foreach (var k in want.Where(k => !k.Contains('#')).Concat(new[] { TopBarRight.Timer, TopBarRight.Notes }))
                Assert.Same(seen[k], pool.Get(k));
        }
        Assert.Equal(made, pool.Made);   // no trigger made a button
    }

    [Fact]
    public void Steps_insert_and_remove_only_what_comes_and_goes()
    {
        var now = new List<string> { "topbar.stat.cpu", "topbar.stat.mem", TopBarRight.Timer, TopBarRight.Notes };
        var want = new List<string> { "topbar.note#9", "topbar.stat.cpu", "topbar.stat.mem", TopBarRight.Timer, TopBarRight.Notes };
        var steps = TopBarRight.Steps(now, want, out int moved);
        Assert.Equal(0, moved);
        Assert.Equal(new[] { new RightStep(true, "topbar.note#9", 0) }, steps);
        var back = TopBarRight.Steps(want, now, out moved);
        Assert.Equal(new[] { new RightStep(false, "topbar.note#9", 0) }, back);
        Assert.Empty(TopBarRight.Steps(now, now, out moved));
        // a replaced note: the old one out, the new one in, the buttons untouched
        var again = TopBarRight.Steps(want, new List<string> { "topbar.note#10", "topbar.stat.cpu", "topbar.stat.mem", TopBarRight.Timer, TopBarRight.Notes }, out moved);
        Assert.Equal(new[] { new RightStep(false, "topbar.note#9", 0), new RightStep(true, "topbar.note#10", 0) }, again);
    }

    [Fact]
    public void A_kept_child_is_moved_only_when_the_kept_order_changed_and_that_is_counted()
    {
        var now = new List<string> { "a", "b", "c" };
        var want = new List<string> { "c", "a", "b" };
        var steps = TopBarRight.Steps(now, want, out int moved);
        Assert.Equal(1, moved);
        Assert.Equal(want, TopBarRight.Apply(now, steps));
        Assert.Throws<SaidException>(() => TopBarRight.Apply(now, new[] { new RightStep(false, "b", 0) }));
    }

    [Fact]
    public void The_order_is_note_then_paused_or_stats_then_the_tools_where_they_live()
    {
        Assert.Equal(new[] { "n#1", "topbar.stat.cpu", "topbar.stat.mem", TopBarRight.Timer, TopBarRight.Notes },
            TopBarRight.Order("n#1", null, new[] { "cpu", "mem" }, toolsHere: true));
        Assert.Equal(new[] { "n#1", "p#2" }, TopBarRight.Order("n#1", "p#2", new[] { "cpu" }, toolsHere: false));   // paused: no cells
        Assert.Equal(new[] { "topbar.stat.cpu" }, TopBarRight.Order(null, null, new[] { "cpu" }, toolsHere: false));
        Assert.Equal("topbar.tool.timer", TopBarRight.Timer);
        Assert.Equal("topbar.tool.notes", TopBarRight.Notes);
    }

    [Fact]
    public void A_pool_makes_each_key_once()
    {
        int n = 0;
        var pool = new KeptPool<string>(k => k + "#" + (++n));
        Assert.Null(pool.Peek("timer"));
        string a = pool.Get("timer");
        Assert.Same(a, pool.Get("timer"));
        Assert.Same(a, pool.Peek("timer"));
        Assert.NotSame(a, pool.Get("notes"));
        Assert.Equal(2, pool.Made);
    }

    // ---- the App's RenderRight, read as source (no WinUI in this project)
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string Bar => File.ReadAllText(Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "..", "src", "Mantle.App", "Surfaces", "TopBar", "TopBarSurface.cs")));
    static string Body(string code, string head) => Regex.Match(code, Regex.Escape(head) + @".*?\n    \}", RegexOptions.Singleline).Value;

    [Fact]
    public void RenderRight_makes_no_button_and_never_clears_a_panel()
    {
        string bar = Regex.Replace(Bar, @"//[^\r\n]*", "");
        string render = Body(bar, "void RenderRight()");
        Assert.False(string.IsNullOrEmpty(render), "no RenderRight in TopBarSurface.cs");
        Assert.DoesNotContain("MakeButton(", render);
        Assert.DoesNotContain("Children.Clear()", render);
        Assert.DoesNotContain("Children.Add(", render);
        Assert.Contains("_cellPool.Get(c.Key)", render);
        Assert.Contains("_toolPool.Get(TopBarRight.Timer)", render);
        Assert.Contains("_toolPool.Get(TopBarRight.Notes)", render);
        Assert.Contains("Arrange(_right, \"right side\", _rightNow, TopBarRight.Order(", render);
        // Click and drag are wired where a button is made, never where it is restyled
        Assert.Contains("b.Click += (_, _) => OnStat(key);", Body(bar, "Cell MakeCell(string key)"));
        Assert.Contains("timer.Click += (_, _) => OnTimerPress();", Body(bar, "Button MakeTool(string key)"));
        Assert.Contains("notes.Click += (_, _) => OnNotesPress();", Body(bar, "Button MakeTool(string key)"));
        foreach (var style in new[] { "void StyleCell(Cell cell, TopBarCell c)", "void StyleTools(Button timer, Button notes)" })
        {
            string b = Body(bar, style);
            Assert.False(string.IsNullOrEmpty(b), "no " + style);
            Assert.DoesNotContain("Click +=", b);
            Assert.DoesNotContain("ArmDrag(", b);
            Assert.DoesNotContain("MakeButton(", b);
        }
        // the panel is changed only through TopBarRight.Steps (the left side through TopBarLeft.Steps: TopBarLeftTests)
        string arrange = Body(bar, "void Arrange(Panel p, string side, List<string> now, IReadOnlyList<string> want, bool left = false)");
        Assert.Contains("left ? TopBarLeft.Steps(now, want, out moved) : TopBarRight.Steps(now, want, out moved)", arrange);
    }
}
