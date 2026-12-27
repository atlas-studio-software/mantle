using FlaUI.Core.Definitions;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>Get ready to game on the real list of apps (files-taskmgr.md, TM-201..216). The test Mantle only tries a close dry.</summary>
[TestClass]
public class TaskGameTests
{
    const string Tick = "taskmgr.game.tick.", Reopen = "taskmgr.game.reopen.", Free = "taskmgr.cmd.free";

    static TaskRun At(string name, string theme = "dark")
    {
        var r = new TaskRun(name, theme);
        r.Click("taskmgr.rail.game");
        r.El("taskmgr.game");
        r.Until(() => Boxes(r).Count > 0 || r.Has("taskmgr.game.blank"), "neither a list nor the words for none", 10000);
        return r;
    }
    static List<string> Boxes(TaskRun r) => r.Ids().Where(i => i.StartsWith(Tick) && r.El(i).IsEnabled).ToList();
    static bool On(TaskRun r, string id) => r.Try(id)?.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault == ToggleState.On;

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void A_tick_makes_the_button_ready_and_a_dry_run_closes_nothing(string theme)
    {
        using var r = At("game-" + theme, theme);
        r.Shot("game-" + theme);
        var boxes = Boxes(r);
        Assert.IsTrue(boxes.Count > 0, "no app that can be ticked runs here");
        Assert.IsFalse(r.El(Free).IsEnabled, "Free up RAM is ready with nothing ticked");
        var (id, file) = (boxes[0], boxes[0][Tick.Length..]);
        r.Click(id);
        r.Until(() => On(r, id) && r.El(Free).IsEnabled && r.Text("taskmgr.extra").EndsWith("ticked"), "the tick does not show");
        r.Click(Reopen + file);
        r.Until(() => On(r, Reopen + file), "Reopen it does not show");
        r.Click(Free);
        r.Until(() => r.Has("taskmgr.game.lines") && r.El("taskmgr.game.lines").FindAllDescendants().Any(e => TaskRun.NameOf(e).StartsWith("Test Mantle: nothing was closed")), "it does not say it was a dry run", 12000);
        r.Shot("game-freed-" + theme);
        Assert.IsTrue(r.Has(id), "the app is gone");
        r.Click(id);
        r.Until(() => !On(r, id) && !r.El(Free).IsEnabled, "the tick did not come off");
    }

    [TestMethod]
    public void The_switch_and_a_tick_are_kept()
    {
        using var r = At("game-kept");
        Assert.IsFalse(On(r, "taskmgr.game.auto"), "the switch is on by itself");
        r.Click("taskmgr.game.auto");
        r.Until(() => On(r, "taskmgr.game.auto"), "the switch did not turn");
        var id = Boxes(r)[0];
        r.Click(id);
        r.Until(() => On(r, id), "the tick does not show");
        r.Click("taskmgr.close");
        Assert.IsTrue(Host.Until(() => !r.Up(), 5000), "the window stayed after its close button");
        r.Open();
        r.Click("taskmgr.rail.game");
        r.Until(() => On(r, "taskmgr.game.auto") && On(r, id), "the choices were not kept", 10000);
    }

    [TestMethod]
    public void The_space_bar_ticks_and_the_keys_stay_on_the_row()
    {
        using var r = At("game-keys");
        var id = Boxes(r)[0];
        r.El(id).Focus();
        r.Key(VirtualKeyShort.SPACE);
        r.Until(() => On(r, id), "Space did not tick");
        System.Threading.Thread.Sleep(3000);                                  // new numbers arrive meanwhile
        Assert.AreEqual(id, r.FocusedId(), "a new number took the focus away");
    }

    [TestMethod]
    public void A_search_that_finds_nothing_says_so()
    {
        using var r = At("game-search");
        r.Search("zzzz");
        r.Until(() => r.Text("taskmgr.game.blank").StartsWith("No results for"), "it does not say there is nothing");
        r.Shot("game-search");
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void A_small_window_cuts_nothing_off(string theme)
    {
        using var r = At("game-small-" + theme, theme);
        var id = Boxes(r)[0];
        r.Click(id);
        r.Resize(480, 420);
        r.Until(() => r.Has(id) && r.Has(Reopen + id[Tick.Length..]), "a small window lost the row");
        var win = r.Bounds();
        foreach (var part in new[] { id, Reopen + id[Tick.Length..], "taskmgr.game.frees." + id[Tick.Length..] })
        {
            var b = r.El(part).BoundingRectangle;
            Assert.IsTrue(b.Left >= win.Left && b.Right <= win.Right && b.Width > 0, $"{part} is cut off: {b} in {win}");
        }
        r.Shot("game-small-" + theme);
    }
}
