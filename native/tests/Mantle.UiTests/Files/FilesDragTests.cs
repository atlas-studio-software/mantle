using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// Dragging files in and out (files-taskmgr.md, FILES-040, 235-237), the column menu (132), item check boxes (121), small
/// windows (033) and a long copy's card. Drags come from <see cref="FilesDragSource"/>; results are read from the disk.
/// </summary>
[TestClass]
public class FilesDragTests
{
    const VirtualKeyShort Ctrl = VirtualKeyShort.CONTROL;

    static void Tree(FilesRun r)
    {
        r.Folder("Alpha");
        r.File("one.txt"); r.File("two.txt");
        r.File("Out/first.txt", "the first"); r.File("Out/second.txt", "the second"); r.File("Out/third.txt", "the third");
    }
    const string All = "Alpha,Out,one.txt,two.txt";
    static FilesRun Start(string name, string theme = "dark", bool plain = false)
    {
        var r = new FilesRun("drag-" + name, theme, Tree, plain: plain);
        r.Sees(All, "the test's folder");
        return r;
    }

    /// The empty part of the list, under the last row.
    static Point Empty(FilesRun r)
    {
        var b = r.El("files-list").BoundingRectangle;
        return new Point(b.X + b.Width / 2, b.Y + b.Height - 60);
    }

    [TestMethod]
    public void Files_dropped_on_the_list_move_here_and_Ctrl_copies_into_the_folder_under_the_pointer()
    {
        using var r = Start("in", plain: true);
        using (var d = new FilesDragSource(r, "Out/first.txt"))
        {
            d.CarryTo(Empty(r));
            r.Until(() => r.Try("files-drop-mark") is { } m && m.BoundingRectangle.Height > 100, "the folder on show is not marked as the drop target");
            r.Shot2("dark-drop");
            d.Drop();
            Assert.AreEqual(1u, d.Effect, "the source must be told copy: told move, it may delete the originals itself");
        }
        r.Until(() => File.Exists(r.In("first.txt")) && !File.Exists(r.In("Out/first.txt")), "a plain drop on the same drive moves");
        r.Sees("Alpha,Out,first.txt,one.txt,two.txt", "the list after the drop");
        r.Picks("first.txt", "what was dropped is chosen");

        using (var d = new FilesDragSource(r, "Out/second.txt"))
        {
            d.CarryTo(r.On("Alpha"));
            Keyboard.Press(Ctrl);
            try { d.Over(r.On("Alpha")); d.Drop(); } finally { Keyboard.Release(Ctrl); }
        }
        r.Until(() => File.Exists(r.In("Alpha/second.txt")), "a Ctrl drop on a folder's row copies into it");
        Assert.IsTrue(File.Exists(r.In("Out/second.txt")), "a Ctrl drop must leave the original");
        Assert.IsFalse(File.Exists(r.In("second.txt")), "the file belongs in the folder under the pointer, not in the one on show");
    }

    [TestMethod]
    public void Home_takes_no_files_and_the_Recycle_Bin_in_the_sidebar_does()
    {
        using var r = Start("places", plain: true);
        using (var d = new FilesDragSource(r, "Out/first.txt"))
        {
            d.CarryTo(r.Mid(r.El("files-place-home")));
            d.Drop();
        }
        r.Until(() => r.Toast().Contains("Home does not take files"), "a drop on Home must say why nothing happened: " + r.Toast());
        Assert.IsTrue(File.Exists(r.In("Out/first.txt")), "the file must stay where it was");
        Assert.AreEqual(All, r.Names(), "a drop on Home must not open it");
        using (var d = new FilesDragSource(r, "Out/second.txt"))
        {
            d.CarryTo(r.Mid(r.El("files-place-recycle-bin")));
            d.Drop();
        }
        r.Until(() => !File.Exists(r.In("Out/second.txt")), "a drop on the Recycle Bin recycles");
        r.Until(() => r.Toast().Contains("Undo") || r.Try("files-toast-undo") != null, "no way back offered: " + r.Toast());
        r.Click("files-toast-undo");
        r.Until(() => File.Exists(r.In("Out/second.txt")), "Undo did not bring it back");
    }

    [TestMethod]
    public void Holding_files_over_a_tab_brings_it_forward()
    {
        using var r = Start("tab", "light", plain: true);
        r.Key(VirtualKeyShort.KEY_T, Ctrl);
        r.Until(() => r.Try("files-tab-1") != null && r.Crumbs() == "Home", "Ctrl+T did not open a tab at Home");
        using (var d = new FilesDragSource(r, "Out/third.txt"))
        {
            d.CarryTo(r.Mid(r.El("files-tab-0")));
            r.Sees(All, "the tab under the drag did not come forward");
            d.Over(Empty(r));
            d.Drop();
        }
        r.Until(() => File.Exists(r.In("third.txt")) && !File.Exists(r.In("Out/third.txt")), "the drop after the tab switch");
    }

    [TestMethod]
    public void A_drag_from_the_list_takes_the_selection_and_clicks_still_select()
    {
        using var r = Start("out");
        r.ClickRow("one.txt");
        Keyboard.Press(Ctrl); try { r.ClickRow("two.txt"); } finally { Keyboard.Release(Ctrl); }
        r.Picks("one.txt,two.txt", "Ctrl+click");
        var p = r.On("one.txt");
        FilesRun.MoveTo(p); Mouse.Down(MouseButton.Left);
        try
        {
            Thread.Sleep(80);
            FilesRun.MoveTo(new Point(p.X + 40, p.Y + 30));
            r.Until(() => r.Toast().StartsWith("test mode: an OS drag would start here"), "no drag began");
        }
        finally { Mouse.Up(MouseButton.Left); }
        r.Picks("one.txt,two.txt", "a drag must not narrow the selection");
        Thread.Sleep(700);
        r.ClickRow("two.txt");
        r.Picks("two.txt", "a click on one of several chosen rows");
    }

    [TestMethod]
    public void Nine_hundred_files_are_ready_to_drag_and_the_window_answers_meanwhile()
    {
        using var r = new FilesRun("drag-many", "dark", x => { for (int i = 0; i < 900; i++) x.File($"many {i:000}.txt"); });
        r.Until(() => r.Try("files-item-0") != null || r.Rows().Count > 5, "the list");
        r.ClickRow("many 003.txt");
        r.Key(VirtualKeyShort.KEY_A, Ctrl);
        r.Until(() => r.Status().Contains("900 "), "Ctrl+A");
        var p = r.On("many 003.txt");
        FilesRun.MoveTo(p); Mouse.Down(MouseButton.Left);
        long worst = 0;
        var all = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Thread.Sleep(80);
            FilesRun.MoveTo(new Point(p.X + 40, p.Y + 30));
            for (bool there = false; !there && all.ElapsedMilliseconds < 15000; Thread.Sleep(20))
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                string t = r.Toast();                                       // answered by the window's own thread
                worst = Math.Max(worst, one.ElapsedMilliseconds);
                there = t.StartsWith("test mode: an OS drag would start here");
            }
        }
        finally { Mouse.Up(MouseButton.Left); }
        string line = r.AppLog().Split('\n').LastOrDefault(l => l.Contains("drag: 900 items ready in")) ?? "";
        Console.WriteLine($"{line.Trim()}; toast after {all.ElapsedMilliseconds} ms, slowest answer {worst} ms");
        Assert.IsTrue(line.Length > 0 && all.ElapsedMilliseconds < 15000, "the drag was never ready: " + r.Toast());
        Assert.IsTrue(worst < 1500, $"the window stood still for {worst} ms while the drag was made ready");
    }

    [TestMethod]
    public void The_column_menu_hides_and_shows_columns_but_never_the_name()
    {
        using var r = Start("cols");
        Mouse.Click(r.Mid(r.El("files-col-name")), MouseButton.Right);
        Assert.IsFalse(r.El("files-menu-name").IsEnabled, "the name column must not be offered for hiding");
        r.Click("files-menu-size");
        r.Until(() => r.Try("files-col-size") == null, "the Size column did not go");
        Mouse.Click(r.Mid(r.El("files-col-name")), MouseButton.Right);
        r.Click("files-menu-size");
        r.El("files-col-size");
    }

    [TestMethod]
    public void Item_check_boxes_tick_rows_without_a_key_held()
    {
        using var r = Start("checks", "light");
        r.Click("files-view");
        r.Click("files-menu-item-check-boxes");
        Thread.Sleep(500);
        Point Box(string name) { var b = r.Row(name).BoundingRectangle; double s = Win32.GetDpiForWindow(r.Hwnd) / 96.0; return new Point(b.X + (int)(18 * s), b.Y + b.Height / 2); }
        r.ClickRow("Alpha");
        Mouse.Click(Box("one.txt"));
        r.Picks("Alpha,one.txt", "a tick adds to what is chosen");
        Mouse.Click(Box("two.txt"));
        r.Picks("Alpha,one.txt,two.txt", "a second tick");
        r.Shot("light-checks");
        Mouse.Click(Box("one.txt"));
        r.Picks("Alpha,two.txt", "a second press unticks");
    }

    [TestMethod]
    public void A_small_window_keeps_every_command_within_reach()
    {
        using var r = Start("small");
        double s = Win32.GetDpiForWindow(r.Hwnd) / 96.0;
        Assert.IsTrue(SetWindowPos(r.Hwnd, IntPtr.Zero, 60, 80, (int)(570 * s), (int)(420 * s), 0x0014), "the window could not be resized");
        r.Until(() => r.Try("files-refresh") == null && r.Try("files-sort") == null, "Refresh, Sort and View should make room");
        r.Shot("dark-small");
        r.Click("files-more");
        r.El("files-menu-view"); r.El("files-menu-refresh");
        r.Click("files-menu-sort-by");
        r.Click("files-menu-descending");
        r.Until(() => r.Names().EndsWith("two.txt,one.txt"), "Sort from the More menu");
        var win = r.Win.BoundingRectangle;
        foreach (string id in new[] { "files-new", "files-more", "files-undo", "files-close", "files-search" })
        {
            var b = r.El(id).BoundingRectangle;
            Assert.IsTrue(win.Contains(b), $"{id} is cut off: {b} in {win}");
        }
        Assert.IsTrue(r.El("files-more").BoundingRectangle.Right <= r.El("files-undo").BoundingRectangle.Left, "the commands run under Undo");
    }

    [TestMethod]
    public void A_long_copy_shows_its_card_and_Cancel_stops_it()
    {
        using var r = Start("card");
        using (var f = new FileStream(r.In("one.txt"), FileMode.Create)) f.SetLength(4L << 30);   // zeros: big enough to watch
        r.ClickRow("one.txt");
        r.Key(VirtualKeyShort.KEY_C, Ctrl);
        r.Open("Alpha");
        r.Until(() => r.Crumbs().EndsWith("Alpha"), "opening Alpha");
        r.Key(VirtualKeyShort.KEY_V, Ctrl);
        r.El("files-job-cancel", 8000);
        r.Until(() => r.Text("files-job-sum").Length > 0, "the card says nothing about how far it is");
        r.Shot2("dark-job");
        Assert.IsFalse(r.Text("files-job-sum").Contains("KB"), "Windows' steps of work are shown as bytes: " + r.Text("files-job-sum"));
        r.Click("files-job-cancel");
        r.Until(() => r.Try("files-job") == null, "the card stayed after Cancel", 15000);
        r.Until(() => r.Toast().EndsWith(": cancelled"), "nothing says that it was cancelled: " + r.Toast());
        r.Until(() => !File.Exists(r.In("Alpha/one.txt")), "a cancelled copy left a part file", 8000);
        Assert.IsTrue(File.Exists(r.In("one.txt")), "the original must stay");
    }

    [TestMethod]
    public void A_copy_that_replaces_cannot_be_cancelled_and_says_so_while_its_card_goes_on()
    {
        using var r = Start("replace", "light");
        const long size = 6L << 30;
        using (var f = new FileStream(r.In("one.txt"), FileMode.Create)) f.SetLength(size);
        r.File("Alpha/one.txt", "the old one");
        r.ClickRow("one.txt");
        r.Key(VirtualKeyShort.KEY_C, Ctrl);
        r.Open("Alpha");
        r.Until(() => r.Crumbs().EndsWith("Alpha"), "opening Alpha");
        r.Key(VirtualKeyShort.KEY_V, Ctrl);
        r.El("files-dialog-replace", 8000);
        r.Click("files-dialog-replace");
        r.El("files-job-cancel", 20000);
        r.Until(() => r.El("files-job-cancel").IsEnabled, "Cancel never came alive", 20000);
        r.Click("files-job-cancel");
        r.Until(() => r.Toast().StartsWith("It could not be cancelled"), "a refused Cancel must be said", 8000);
        Assert.IsTrue(r.Text("files-toast-sub").Contains("replacing", StringComparison.OrdinalIgnoreCase), "the reason: " + r.Text("files-toast-sub"));
        Assert.IsNotNull(r.Try("files-job"), "the card of a copy that goes on must stay");
        r.Shot2("light-no-stop");
        r.Until(() => r.Try("files-job") == null, "the copy never ended", 180000);
        Assert.AreEqual(size, new FileInfo(r.In("Alpha/one.txt")).Length, "the copy did not go on to the end");
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
}
