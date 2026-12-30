using System.Drawing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Mantle.UiTests.TaskManager;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>Menus and questions with Windows' animation effects on and off: with them they move into place, without them they
/// fade and nothing on them is ever at another place.</summary>
[TestClass]
public class HandMotionTests
{
    static void Same(string what, List<double> on, List<double> off)
    {
        Console.WriteLine($"MOVES {what}: with animations {string.Join(" ", on.Select(t => t.ToString("0.00")))}, without {string.Join(" ", off.Select(t => t.ToString("0.00")))}");
        double a = on.Order().ElementAt(on.Count / 2), b = off.Order().ElementAt(off.Count / 2);
        Assert.IsTrue(a > 0.12, what + ": with animations on nothing moved, so this proves nothing");
        Assert.IsTrue(b < a / 2, what + ": it moved with animations off");
    }

    [TestMethod]   // FILES-034, 075
    public void Files_menus_and_questions_only_fade_with_animations_off_and_an_empty_Home_says_so()
    {
        var menus = new Dictionary<bool, List<double>>();
        var asks = new Dictionary<bool, List<double>>();
        foreach (bool on in new[] { true, false })
        {
            using var set = new WindowsAnimations(on);
            using var r = new FilesRun("hand-motion-" + (on ? "on" : "off"), make: x => { x.File("one.txt"); x.File("two.txt"); }, profile: ud =>
            {
                Directory.CreateDirectory(Path.Combine(ud, "features"));
                File.WriteAllText(Path.Combine(ud, "features", "files.json"), "{\"pins\":[],\"recent\":[]}");
            });
            menus[on] = []; asks[on] = [];
            var list = r.El("files-list").BoundingRectangle;
            var at = new Point(list.X + list.Width / 3, list.Y + list.Height / 2);
            Mouse.RightClick(at);
            var m = r.El("files-menu").BoundingRectangle;
            r.Key(VirtualKeyShort.ESCAPE);
            r.Until(() => r.Try("files-menu") == null, "Esc did not close the menu");
            Thread.Sleep(400);
            for (int i = 0; i < 3; i++)
            {
                menus[on].Add(Frames.Travel(Frames.Burst(new Rectangle(m.X + 12, m.Y + 12, Math.Min(150, m.Width - 24), m.Height - 24), 900, () => Mouse.RightClick(at))));
                r.El("files-menu");
                r.Key(VirtualKeyShort.ESCAPE);
                r.Until(() => r.Try("files-menu") == null, "Esc did not close the menu");
                Thread.Sleep(400);
            }
            r.ClickRow("one.txt");
            for (int i = 0; i < 4; i++)                                    // "delete for good" is asked about and never answered with yes
            {
                var b = r.Win.BoundingRectangle;
                var f = Frames.Burst(new Rectangle(b.X + b.Width / 2 - 100, b.Y + b.Height / 2 - 60, 200, 120), 900, () => Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.DELETE));
                if (i > 0) asks[on].Add(Frames.Travel(f));
                r.Key(VirtualKeyShort.ESCAPE);
                Thread.Sleep(500);
            }
            Assert.IsTrue(File.Exists(r.In("one.txt")), "Esc on the question deleted the file");
            if (on) continue;
            r.Click("files-place-home");
            r.Until(() => r.State().Contains("Nothing here yet", StringComparison.Ordinal), "an empty Home says: " + r.State());
            StringAssert.Contains(r.Text("files-state-sub"), "Pin to Home");         // the hint is a line of its own under the heading
            r.Shot("dark-home-empty");
        }
        Same("Files menu", menus[true], menus[false]);
        Same("Files question", asks[true], asks[false]);
    }

    [TestMethod]   // TM-053
    public void Task_Manager_menus_and_questions_only_fade_with_animations_off()
    {
        var menus = new Dictionary<bool, List<double>>();
        var asks = new Dictionary<bool, List<double>>();
        foreach (bool on in new[] { true, false })
        {
            using var set = new WindowsAnimations(on);
            using var own = new Host.Fixture("synthetic motion", 40, 40, Host.Fixture.Native);
            using var r = new TaskRun("hand-motion-" + (on ? "on" : "off"));
            r.Click("taskmgr.rail.details");
            r.Until(() => r.On("details"), "it did not go to Details");
            var head = TaskRun.Mid(r.El("taskmgr.head.name"));
            void Gone(string id) { r.Key(VirtualKeyShort.ESCAPE); r.Until(() => !r.Has(id), "Esc did not close " + id); Thread.Sleep(400); }
            menus[on] = []; asks[on] = [];
            Mouse.RightClick(head);
            var m = r.El("taskmgr.menu").BoundingRectangle;
            Gone("taskmgr.menu");
            for (int i = 0; i < 3; i++)
            {
                menus[on].Add(Frames.Travel(Frames.Burst(new Rectangle(m.X + 10, m.Y + 10, m.Width - 20, m.Height - 20), 900, () => Mouse.RightClick(head))));
                r.El("taskmgr.menu");
                Gone("taskmgr.menu");
            }
            // the question which columns to show. The menu it is asked from goes in one step and shows the list again, so only
            // the part of the question under the menu's lower edge is looked at; the page behind dims in one step as well
            Rectangle Menu() { Mouse.RightClick(head); r.El("taskmgr.menu.columns"); Thread.Sleep(400); return r.El("taskmgr.menu").BoundingRectangle; }
            int under = Menu().Bottom + 4;
            r.Click("taskmgr.menu.columns");
            var a = r.El("taskmgr.ask").BoundingRectangle;
            Gone("taskmgr.ask");
            int top = Math.Max(under, a.Bottom - 90), high = a.Bottom - 10 - top;
            Assert.IsTrue(high >= 16, $"the menu (to {under - 4}) lies over the question's buttons (the question ends at {a.Bottom}): nothing to measure");
            for (int i = 0; i < 3; i++)
            {
                Menu();
                asks[on].Add(Frames.TravelOverDim(Frames.Burst(new Rectangle(a.X + 14, top, a.Width - 28, high), 1500, () => r.Click("taskmgr.menu.columns"))));
                r.El("taskmgr.ask");
                Gone("taskmgr.ask");
            }
        }
        Same("Task Manager menu", menus[true], menus[false]);
        Same("Task Manager question", asks[true], asks[false]);
    }
}
