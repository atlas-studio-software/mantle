using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>The Performance page on the real numbers of the machine it runs on (files-taskmgr.md, TM-167..200).</summary>
[TestClass]
public class TaskPerformanceTests
{
    const string Card = "taskmgr.perf.card.", Cpu = Card + "cpu", Mem = Card + "mem";

    static TaskRun At(string name, string theme = "dark") => new TaskRun(name, theme).Then(r =>
    {
        r.Click("taskmgr.rail.performance");
        r.El(Cpu, 15000);
        r.Until(() => r.Text("taskmgr.perf.title").StartsWith("CPU"), "the page does not open on the CPU");
    });
    static bool Chosen(TaskRun r, string id) => TaskRun.Status(r.Try(id)) == "chosen";
    static int Graphs(TaskRun r) => r.Ids().Count(i => i.StartsWith("taskmgr.perf.graph."));
    static void MenuOf(TaskRun r, string id) { Mouse.RightClick(TaskRun.Mid(r.El(id))); r.El("taskmgr.menu"); }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void Every_device_has_a_card_and_its_pane(string theme)
    {
        using var r = At("perf-" + theme, theme);
        var cards = r.Ids().Where(i => i.StartsWith(Card)).ToList();
        Assert.AreEqual(Cpu, cards[0]);
        Assert.AreEqual(Mem, cards[1]);
        StringAssert.Matches(r.Text(Cpu), new Regex(@"^CPU, \d+%"));
        StringAssert.Matches(r.Text(Mem), new Regex(@"^Memory, [\d.]+/[\d.]+ GB \(\d+%\)"));
        foreach (var id in cards)
        {
            r.Click(id);
            r.Until(() => Chosen(r, id) && r.Text(id).StartsWith(r.Text("taskmgr.perf.title")), id + " does not show its pane");
            Assert.IsTrue(Graphs(r) > 0, id + " has no graph");
            Assert.IsFalse(r.Ids().Any(i => i.StartsWith("taskmgr.perf.") && Regex.IsMatch(r.Text(i), @"\bNaN\b|\bundefined\b|\bnull\b")), "a broken word on " + id);
            r.Shot($"perf-{theme}-{Regex.Replace(id[Card.Length..], "[^A-Za-z0-9]", "_")}");
        }
    }

    [TestMethod]
    public void The_numbers_move_and_the_cards_are_not_made_again()
    {
        using var r = At("perf-live");
        r.El(Mem).Focus();
        r.Until(() => r.FocusedId() == Mem, "the card did not take the focus it was given");
        var up = r.Text("taskmgr.perf.big.Up time");
        r.Until(() => r.Text("taskmgr.perf.big.Up time") != up, "the numbers stand still", 8000);
        var on = r.FocusedId();
        Assert.AreEqual(Mem, on, "a new number took the focus away" + r.Tail());
    }

    [TestMethod]
    public void The_keys_choose_a_device_and_the_choice_is_kept()
    {
        using var r = At("perf-keys");
        r.Click(Cpu);
        r.Until(() => Chosen(r, Cpu) && r.FocusedId() == Cpu, "a click on the CPU did not give its card the keys");
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => Chosen(r, Mem) && r.FocusedId() == Mem, "Down did not choose Memory");
        r.Key(VirtualKeyShort.HOME);
        r.Until(() => Chosen(r, Cpu) && r.FocusedId() == Cpu, "Home did not choose the CPU");
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => Chosen(r, Mem), "Down did not choose Memory again");
        r.Click("taskmgr.close");
        Assert.IsTrue(Host.Until(() => !r.Up(), 5000), "the window stayed after its close button");
        r.Open();
        r.Click("taskmgr.rail.performance");
        r.El(Mem, 15000);
        r.Until(() => Chosen(r, Mem), "the choice was not kept");
    }

    [TestMethod]
    public void Hide_graphs_makes_the_cards_shorter()
    {
        using var r = At("perf-hide");
        int tall = r.El(Mem).BoundingRectangle.Height;
        MenuOf(r, Mem);
        r.Click("taskmgr.menu.hide");
        r.Until(() => r.El(Mem).BoundingRectangle.Height < tall, "the cards kept their height");
        r.Shot("perf-hide");
        r.El(Cpu).Focus();
        r.Key(VirtualKeyShort.F10, TaskRun.Shift);                            // the same menu, from the keyboard
        r.Click("taskmgr.menu.hide");
        r.Until(() => r.El(Mem).BoundingRectangle.Height == tall, "the graphs did not come back");
    }

    [TestMethod]
    public void The_processors_are_a_graph_each_and_back()
    {
        using var r = At("perf-logical");
        MenuOf(r, "taskmgr.perf.graph.u");
        r.Click("taskmgr.menu.kernel");
        r.Until(() => r.Try("taskmgr.menu") == null, "the menu stayed");
        r.El("taskmgr.perf.pane").Focus();
        r.Key(VirtualKeyShort.F10, TaskRun.Shift);
        r.El("taskmgr.menu");
        r.Key(VirtualKeyShort.HOME);
        r.Key(VirtualKeyShort.RIGHT);
        r.Click("taskmgr.menu.cpu:logical");
        r.Until(() => Graphs(r) == Environment.ProcessorCount, "not one graph for each logical processor");
        r.Shot("perf-logical");
    }

    [TestMethod]
    public void The_summary_views_fill_the_window_and_Esc_leaves_them()
    {
        using var r = At("perf-summary");
        Mouse.DoubleClick(TaskRun.Mid(r.El("taskmgr.perf.graph.u")));
        r.Until(() => !r.Has("taskmgr.rail") && !r.Has(Cpu) && !r.Has("taskmgr.perf.title"), "the graph is not alone");
        Assert.IsTrue(r.Has("taskmgr.close"), "the window cannot be closed in the graph summary view");
        r.Shot("perf-graph-summary");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Has("taskmgr.rail") && r.Has(Cpu), "Esc did not leave the graph summary view");
        Assert.IsTrue(r.Up(), "Esc closed the window");
        Mouse.DoubleClick(TaskRun.Mid(r.El(Cpu)));
        r.Until(() => r.Has(Cpu) && !r.Has("taskmgr.rail") && !r.Has("taskmgr.perf.title"), "the list is not alone");
        r.Shot("perf-summary");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Has("taskmgr.rail") && r.Has("taskmgr.perf.title"), "Esc did not leave the summary view");
    }

    [TestMethod]
    public void Ctrl_C_asks_for_a_copy()
    {
        using var r = At("perf-copy");
        r.Click(Mem);
        r.Until(() => Chosen(r, Mem), "Memory is not shown");
        r.Key(VirtualKeyShort.KEY_C, TaskRun.Ctrl);
        r.Until(() => r.Has("taskmgr.note.said"), "Ctrl+C did nothing");       // a test Mantle says it only tried it
        r.Shot("perf-copy");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void A_small_window_shows_the_whole_page(string theme)
    {
        using var r = At("perf-small-" + theme, theme);
        r.Resize(480, 420);
        r.Until(() => r.Has(Cpu) && r.Has("taskmgr.perf.title"), "a small window lost the page");
        var win = r.Bounds();
        foreach (var id in new[] { Cpu, "taskmgr.perf.pane", "taskmgr.perf.graph.u" })
        {
            var b = r.El(id).BoundingRectangle;
            Assert.IsTrue(b.Left >= win.Left && b.Right <= win.Right && b.Width > 60, $"{id} is cut off: {b} in {win}");
        }
        r.Shot("perf-small-" + theme);
    }
}
