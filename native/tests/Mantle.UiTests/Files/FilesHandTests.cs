using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>What only a hand on the mouse had checked in Mantle Files (parity/files-taskmgr.md): the window itself, its
/// tabs, tips, menus, columns and questions. Few starts, many rows in each.</summary>
[TestClass]
public partial class FilesHandTests
{
    const VirtualKeyShort Ctrl = VirtualKeyShort.CONTROL, Shift = VirtualKeyShort.SHIFT;
    const int Restored = 9;                                                    // SW_RESTORE
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);

    static double Scale(FilesRun r) => Win32.GetDpiForWindow(r.Hwnd) / 96.0;
    static Rectangle Place(IntPtr h) => Host.Uia.FromHandle(h).BoundingRectangle;
    static void Near(double want, double got, double off, string what) => Assert.IsTrue(Math.Abs(want - got) <= off, $"{what}: wanted {want:0}, got {got:0}");

    /// The tips on screen now.
    static List<string> Tips(FilesRun r)
    {
        var said = new List<string>();
        foreach (var w in Host.Uia.GetDesktop().FindAllChildren(cf => cf.ByProcessId(r.App.Proc.Id)))
        {
            try
            {
                foreach (var t in w.FindAllDescendants(cf => cf.ByControlType(ControlType.ToolTip)))
                {
                    if (t.Properties.IsOffscreen.ValueOrDefault) continue;
                    said.Add(FilesRun.NameOf(t));
                    said.AddRange(t.FindAllDescendants().Select(FilesRun.NameOf));
                }
            }
            catch (Exception e) when (e is COMException or TimeoutException) { }
        }
        return said.Where(s => s.Length > 0).Distinct().ToList();
    }
    static void PointAt(Point p) { FilesRun.MoveTo(new Point(p.X + 9, p.Y + 5), 4); FilesRun.MoveTo(p, 4); }
    /// Rests the pointer on something and waits for its tip.
    static void Tip(FilesRun r, Point at, Func<string, bool> says, string what)
    {
        FilesRun.MoveTo(r.Mid(r.El("files-status")), 3);                    // a pointer that already rests on it has had its tip
        PointAt(at);
        r.Until(() => Tips(r).Any(says), what + "; tips on screen: [" + string.Join(" | ", Tips(r)) + "]", 6000);
    }

    /// How strongly a row is drawn: how far its most different pixel is from the page behind it.
    static int Ink(FilesRun r, string name)
    {
        var b = r.Row(name).BoundingRectangle;
        double s = Scale(r);
        int w = (int)(180 * s), h = b.Height - 6;
        var px = Win32.Grab(b.X + (int)(4 * s), b.Y + 3, w, h);
        int Lum(int i) => (px[i] * 114 + px[i + 1] * 587 + px[i + 2] * 299) / 1000;
        int back = Lum(4 * (w * (h / 2) + w - 2)), most = 0;
        for (int i = 0; i + 3 < px.Length; i += 4) most = Math.Max(most, Math.Abs(Lum(i) - back));
        return most;
    }

    static void Tree(FilesRun r)
    {
        r.Folder("Alpha"); r.Folder("Beta");
        r.File("notes.md", "nothing here"); r.File("one.txt", "one"); r.File("two.txt", "two");
    }
    const string All = "Alpha,Beta,notes.md,one.txt,two.txt";

    [TestMethod]
    public void Windows_step_aside_and_minimize_maximize_and_the_strip_move_them()
    {
        using var r = new FilesRun("hand-win", make: Tree);
        r.Sees(All, "the test's folder");
        double s = Scale(r);

        // three windows: each a step right of and below the last
        var hs = new List<IntPtr> { r.Hwnd };
        for (int i = 0; i < 2; i++) { r.Open(); hs.Add(r.Hwnd); }
        r.Shot2("dark-three-windows");
        for (int i = 1; i < 3; i++)
        {
            var a = Place(hs[i - 1]); var b = Place(hs[i]);
            Near(28 * s, b.X - a.X, 2, $"window {i + 1} to the right"); Near(28 * s, b.Y - a.Y, 2, $"window {i + 1} below");
            Assert.AreEqual(a.Size, b.Size, "the windows are not the same size");
        }
        for (int i = 0; i < 2; i++) { var gone = hs[2 - i]; r.Click("files-close"); r.Until(() => !Win32.IsWindow(gone) || !Win32.IsWindowVisible(gone), "the close button left the window"); r.Look(hs[1 - i]); }

        // the strip of tabs carries the window
        var was = Place(r.Hwnd);
        Assert.AreEqual("Maximize", FilesRun.NameOf(r.El("files-max")));
        var from = new Point((r.El("files-newtab").BoundingRectangle.Right + r.El("files-min").BoundingRectangle.Left) / 2, r.Mid(r.El("files-min")).Y);
        FilesRun.MoveTo(from);
        Mouse.Down(MouseButton.Left);
        try { FilesRun.MoveTo(new Point(from.X + 60, from.Y + 40), 16); Thread.Sleep(150); } finally { Mouse.Up(MouseButton.Left); }
        r.Until(() => Place(r.Hwnd) is var p && Math.Abs(p.X - was.X - 60) <= 8 && Math.Abs(p.Y - was.Y - 40) <= 8, $"the strip did not carry the window: {was} -> {Place(r.Hwnd)}");
        Assert.AreEqual(was.Size, Place(r.Hwnd).Size, "a drag by the strip changed the size");
        was = Place(r.Hwnd);

        // maximize = the whole work area less a little air; the same button then puts it back
        r.Click("files-max");
        r.Until(() => Place(r.Hwnd).Width > was.Width + 100, "Maximize did not make it bigger");
        r.Until(() => FilesRun.NameOf(r.El("files-max")) == "Restore", "the button does not say Restore");
        Tip(r, r.Mid(r.El("files-max")), t => t == "Restore", "the button's tip does not say Restore");
        r.Shot2("dark-maximized");
        r.Click("files-max");
        r.Until(() => Place(r.Hwnd) == was, $"Restore did not give the size back: {was} -> {Place(r.Hwnd)}");
        r.Until(() => FilesRun.NameOf(r.El("files-max")) == "Maximize", "the button does not say Maximize again");

        r.Click("files-min");
        r.Until(() => Win32.IsIconic(r.Hwnd), "Minimize did not minimize");
        ShowWindow(r.Hwnd, Restored);
        r.Until(() => !Win32.IsIconic(r.Hwnd) && Place(r.Hwnd) == was, "it did not come back where it was");
        r.Front();

        // maximized, closed, opened: the size from before the maximize
        r.Click("files-max");
        r.Until(() => Place(r.Hwnd).Width > was.Width + 100, "the second Maximize");
        Thread.Sleep(1600);                                                    // longer than the wait before a place is saved
        r.Click("files-close");
        r.Until(() => r.Windows().Count == 0, "the window did not close");
        r.Open();
        r.Until(() => Place(r.Hwnd).Size == was.Size, $"the size from before the maximize did not come back: {was} -> {Place(r.Hwnd)}");
    }

    [TestMethod]
    public void A_start_folder_that_is_gone_is_said_in_the_window()
    {
        string gone = Path.Combine(Path.GetTempPath(), "mantle-files-uitest-gone", "sandbox", "gone");
        Directory.CreateDirectory(Path.GetDirectoryName(gone)!);
        try
        {
            using var r = new FilesRun("hand-gone", open: false, profile: ud =>
            {
                Directory.CreateDirectory(Path.Combine(ud, "features"));
                File.WriteAllText(Path.Combine(ud, "features", "files.json"), "{\"lastFolder\":\"" + gone.Replace("\\", "\\\\") + "\"}");
            });
            r.Open();
            r.Until(() => r.Toast() == "Your last folder is gone, so Mantle Files opened the folder it was in.", "nothing says that the folder is gone: " + r.Toast());
            r.Until(() => r.Crumbs().EndsWith("sandbox"), "it is not the folder above: " + r.Crumbs());
            r.Shot2("dark-start-gone");
        }
        finally { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(gone))!, true); }
    }

    static void Many(FilesRun r)
    {
        Tree(r);
        for (int i = 0; i < 120; i++) r.File($"Lots/item {i:000}.txt", "word " + i);
        r.File("Deep/1st level of twelve/2nd level of twelve/3rd level of twelve/4th level/5th level/6th level/7th level/8th level/9th level/last but one/the last one/found.txt");
    }

    [TestMethod]
    public void Tabs_keep_their_place_their_icon_their_name_and_their_tip()
    {
        using var r = new FilesRun("hand-tabs", make: Many);
        r.Until(() => r.Rows().Count == 7, "the test's folder");
        r.Go(r.In("Lots"));
        r.Until(() => r.Rows().Count > 10, "the long folder");
        r.Key(VirtualKeyShort.END);
        r.Until(() => r.Picked() == "item 119.txt", "End did not go to the last item");
        int top = r.Rows().Keys.First();
        Assert.IsTrue(top > 60, "End did not scroll: the first row drawn is " + top);

        r.Click("files-newtab");
        r.Until(() => FilesRun.NameOf(r.El("files-tab-1")) == "Home", "a new tab is not Home");
        r.Click("files-newtab");
        r.Click("files-place-this-pc");
        r.Until(() => FilesRun.NameOf(r.El("files-tab-2")) == "This PC", "the third tab is not named This PC");
        r.Until(() => r.Names().Contains("(C:)"), "This PC does not list the C: drive");
        Assert.IsTrue(r.Status().EndsWith(" drive") || r.Status().EndsWith(" drives"), "the status bar does not count drives: " + r.Status());
        r.Click("files-newtab");
        r.Go(r.Dir);
        r.Key(VirtualKeyShort.KEY_F, Ctrl); r.El("files-search").AsTextBox().Text = "found";
        r.Until(() => FilesRun.NameOf(r.El("files-tab-3")) == "Search: found", "the tab of a search is named " + FilesRun.NameOf(r.El("files-tab-3")));
        r.Until(() => r.Rows().Count == 1, "the search found nothing");
        r.Shot2("dark-four-tabs");
        Tip(r, r.Mid(r.El("files-tab-0")), t => t == r.In("Lots"), "a folder's tab does not say the whole path");
        Tip(r, r.Mid(r.El("files-tab-1")), t => t == "Home", "Home's tab has no tip");

        // a result's place, then the folder it was found in
        Mouse.RightClick(r.Mid(r.Rows()[0]));
        r.Click("files-menu-open-file-location");
        r.Until(() => r.Crumbs().EndsWith("the last one"), "Open file location did not go to the file's folder: " + r.Crumbs());
        r.Picks("found.txt", "the file is not chosen in its folder");

        // twelve levels deep in the smallest window: the last folders stay in view
        var b = Place(r.Hwnd);
        var corner = new Point(b.Right - 3, b.Bottom - 3);                  // the edges are 5 deep, as Electron's are
        FilesRun.MoveTo(corner);
        Mouse.Down(MouseButton.Left);
        try { FilesRun.MoveTo(new Point(b.X + 200, b.Y + 200), 16); Thread.Sleep(150); } finally { Mouse.Up(MouseButton.Left); }
        r.Until(() => Place(r.Hwnd).Width < b.Width - 100, "the corner did not make the window smaller");
        var small = Place(r.Hwnd);
        Near(b.Width * 560 / 1080.0, small.Width, 3, "the smallest width"); Near(b.Height * 380 / 700.0, small.Height, 3, "the smallest height");
        Assert.AreEqual((b.X, b.Y), (small.X, small.Y), "a corner dragged past the smallest size pushed the window along");
        r.Until(() => r.Crumbs().EndsWith("the last one") && r.Try("files-crumb-more") != null, "the path is not cut at its start: " + r.Crumbs());
        var bar = r.El("files-crumbs").BoundingRectangle;
        var last = r.Win.FindAllDescendants().Last(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("files-crumb-") && FilesRun.NameOf(e) == "the last one").BoundingRectangle;
        Assert.IsTrue(last.Width > 20 && last.Right <= bar.Right + 2 && last.X >= bar.X, $"the last folder is not in view: {last} in {bar}");
        r.Shot2("dark-deep-path");

        // the left edge alone: wider, no higher, and the right edge stays
        FilesRun.MoveTo(new Point(small.X + 2, small.Y + small.Height / 2));
        Mouse.Down(MouseButton.Left);
        try { FilesRun.MoveTo(new Point(small.X - 158, small.Y + small.Height / 2 + 40), 12); Thread.Sleep(150); } finally { Mouse.Up(MouseButton.Left); }
        r.Until(() => Place(r.Hwnd).Width > small.Width + 100, "the left edge did not make the window wider");
        var wide = Place(r.Hwnd);
        Near(small.Right, wide.Right, 2, "the right edge while the left one is dragged"); Assert.AreEqual(small.Height, wide.Height, "the left edge changed the height");

        // back in the first tab everything is as it was
        r.Click("files-tab-0");
        r.Until(() => r.Picked() == "item 119.txt", "the first tab forgot what was chosen: " + r.Picked());
        r.Until(() => r.Rows().Keys.First() > 60, "the first tab forgot how far it was scrolled");
    }

    [TestMethod]
    public void This_PC_and_the_empty_places_say_what_they_are()
    {
        using var r = new FilesRun("hand-places", "light", Tree);
        r.Sees(All, "the test's folder");
        r.Click("files-place-this-pc");
        r.Until(() => r.Names().Contains("(C:)"), "This PC does not list the C: drive");
        r.Shot2("light-this-pc-drives");
        AutomationElement C() => r.Rows().Values.First(e => FilesRun.NameOf(e).Contains("(C:)"));
        Mouse.Click(r.Mid(C()));
        r.Until(() => FilesRun.IsPicked(C()), "a click does not choose the drive");
        Assert.IsTrue(r.Crumbs().EndsWith("This PC"), "one click opened the drive");
        r.Key(VirtualKeyShort.RETURN, VirtualKeyShort.ALT);
        r.Until(() => r.Win.FindAllDescendants().Any(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("files-pane-title")), "no properties of the drive");
        r.Click("files-pane-close");
        Mouse.RightClick(r.Mid(C()));
        r.El("files-menu-open-in-new-tab"); r.El("files-menu-copy-path");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "Esc did not close the drive's menu");
        FilesRun.MoveTo(r.Mid(C()));
        Mouse.Click(MouseButton.Middle);
        r.Until(() => r.Try("files-tab-1") != null, "a middle click opened no tab");
        Assert.IsTrue(r.Crumbs().EndsWith("This PC"), "the drive's tab came to the front");
        r.Key(VirtualKeyShort.KEY_F, Ctrl); Keyboard.Type("x"); r.Key(VirtualKeyShort.RETURN);
        r.Until(() => r.Toast() == "Search works inside a folder: open one first", "a search on This PC is not answered: " + r.Toast());
        r.Shot2("light-search-refused");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Click("files-toast-close");
        r.Until(() => r.Toast() == "", "Dismiss did not take the message away");
        Mouse.DoubleClick(r.Mid(C()));
        r.Until(() => !r.Crumbs().EndsWith("This PC") && r.Rows().Count > 0 && !r.Names().Contains("(C:)"), "a double click did not open the drive");
        r.Key(VirtualKeyShort.BACK);
        r.Until(() => r.Crumbs().EndsWith("This PC"), "Backspace did not go back to This PC: " + r.Crumbs());
    }

    [TestMethod]
    public void Rows_show_what_is_hidden_what_is_cut_and_the_whole_of_a_long_name()
    {
        const string Long = "a name so long that no column of an ordinary width will ever have the room to show all of it at one time.txt";
        using var r = new FilesRun("hand-rows", make: x =>
        {
            Tree(x);
            File.SetAttributes(x.File("secret.txt"), FileAttributes.Hidden);
            x.File(Long);
        });
        r.Until(() => r.Rows().Count == 6 && r.Status() == "6 items (1 hidden)", "the status bar does not count what is hidden: " + r.Status());
        Tip(r, r.On(Long), t => t == Long, "a cut-off name has no tip");
        r.Shot2("dark-long-name");
        PointAt(r.On("one.txt"));
        Thread.Sleep(2500);
        Assert.IsFalse(Tips(r).Contains("one.txt"), "a name that fits has a tip");

        r.Click("files-view"); r.Click("files-menu-show-hidden-items");
        r.Until(() => r.Names().Contains("secret.txt") && r.Status() == "7 items", "hidden items are not shown: " + r.Status());
        FilesRun.MoveTo(r.Mid(r.El("files-status")));
        Thread.Sleep(500);
        int plain = Ink(r, "one.txt"), hidden = Ink(r, "secret.txt");
        r.Shot2("dark-hidden-shown");
        Assert.IsTrue(hidden < plain * .8, $"a hidden file is not dimmer: {hidden} against {plain}");

        // the edge of a column head
        double s = Scale(r);
        var date = r.El("files-col-date").BoundingRectangle; var size = r.El("files-col-size").BoundingRectangle;
        var edge = new Point(date.Right, date.Y + date.Height / 2);
        FilesRun.MoveTo(edge);
        Mouse.Down(MouseButton.Left);
        try { FilesRun.MoveTo(new Point(edge.X + (int)(50 * s), edge.Y), 12); Thread.Sleep(100); } finally { Mouse.Up(MouseButton.Left); }
        r.Until(() => Math.Abs(r.El("files-col-date").BoundingRectangle.Width - date.Width - 50 * s) <= 6, $"the column did not follow: {date.Width} -> {r.El("files-col-date").BoundingRectangle.Width}");
        int wide = r.El("files-col-date").BoundingRectangle.Width;
        Near(size.X + (wide - date.Width), r.El("files-col-size").BoundingRectangle.X, 4, "the next column did not make room");
        Thread.Sleep(1200);
        r.Click("files-close");
        r.Until(() => r.Windows().Count == 0, "the window did not close");
        r.Open(); r.Go(r.Dir);
        r.Until(() => Math.Abs(r.El("files-col-date").BoundingRectangle.Width - wide) <= 2, $"the column's width was not kept: {wide} -> {r.El("files-col-date").BoundingRectangle.Width}");

        // cut in one window, dim in both, until it is pasted
        var first = r.Hwnd;
        r.Open(); r.Go(r.Dir);
        var second = r.Hwnd;
        r.Until(() => r.Names().Contains("two.txt"), "the second window");
        r.ClickRow("two.txt"); r.Key(VirtualKeyShort.KEY_X, Ctrl); r.Key(VirtualKeyShort.HOME);
        FilesRun.MoveTo(r.Mid(r.El("files-status")));
        r.Until(() => Ink(r, "two.txt") < plain * .8, "a cut file is not dim where it was cut");
        r.Look(first); r.Front(); r.Key(VirtualKeyShort.HOME);
        FilesRun.MoveTo(r.Mid(r.El("files-status")));
        r.Until(() => Ink(r, "two.txt") < plain * .8, "a cut file is not dim in the other window");
        r.Shot2("dark-cut-dim");
        r.Go(r.In("Alpha"));
        r.Key(VirtualKeyShort.KEY_V, Ctrl);
        r.Sees("two.txt", "the cut file did not move", 10000);
        r.Key(VirtualKeyShort.HOME, Ctrl); r.Key(VirtualKeyShort.SPACE, Ctrl);
        r.Look(second); r.Front();
        r.Until(() => !r.Names().Contains("two.txt"), "the other window still lists what moved away");
    }

    [TestMethod]
    public void Menus_open_by_hand_stay_on_screen_and_leave_with_the_window()
    {
        using var r = new FilesRun("hand-menus", make: x => { Tree(x); x.File("odd"); });
        r.Until(() => r.Rows().Count == 6, "the test's folder");

        // the Menu key: at the chosen row
        r.ClickRow("one.txt");
        r.Key(VirtualKeyShort.APPS);
        var row = r.Row("one.txt").BoundingRectangle;
        var menu = r.El("files-menu").BoundingRectangle;
        Assert.IsTrue(menu.Y <= row.Bottom + 12 && menu.Bottom >= row.Y, $"the menu is not at the row: {menu} for {row}");
        r.Shot2("dark-menu-key");

        // Open with: real apps with their own pictures, and Windows' own list at the end
        r.Click("files-menu-open-with");
        r.El("files-menu-choose-another-app", 10000);
        Thread.Sleep(400);
        r.Shot2("dark-open-with");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu-choose-another-app") == null, "Esc did not close Open with");
        Assert.IsNotNull(r.Try("files-menu"), "Esc in Open with closed the whole menu");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "the second Esc did not close the menu");
        // a file with no ending: for an ending nobody knows Windows still offers its general apps (Notepad, Paint)
        Mouse.RightClick(r.On("odd"));
        r.Click("files-menu-open-with");
        var none = r.El("files-menu-windows-lists-no-apps-for-this-kind-of-file", 10000);
        Assert.IsFalse(none.IsEnabled, "a line of news in the menu can be pressed");
        r.El("files-menu-choose-another-app");
        r.Shot2("dark-open-with-none");
        r.Key(VirtualKeyShort.ESCAPE); Thread.Sleep(400); r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "Esc twice did not close the second Open with");

        // the pointer rests on Sort by: its list opens; the pointer goes on: another one does
        var list = r.El("files-list").BoundingRectangle;
        var low = new Point(list.Right - 30, list.Bottom - 12);
        FilesRun.MoveTo(low);
        Mouse.RightClick(low);
        menu = r.El("files-menu").BoundingRectangle;
        var win = Place(r.Hwnd);
        Assert.IsTrue(menu.Right <= win.Right && menu.Bottom <= win.Bottom && menu.X >= win.X && menu.Y >= win.Y, $"the menu leaves the window: {menu} in {win}");
        r.Shot2("dark-menu-corner");
        FilesRun.MoveTo(r.Mid(r.El("files-menu-sort-by")));
        r.El("files-menu-descending", 3000);
        r.Shot2("dark-hover-submenu");
        menu = r.El("files-menu").BoundingRectangle;
        Assert.IsTrue(menu.Right <= win.Right && menu.Bottom <= win.Bottom, $"the inner list leaves the window: {menu} in {win}");

        // another window takes the front: the menu goes
        using (var other = new Host.Fixture("Mantle Files fixture", 40, 40, Host.Fixture.Native))
        {
            r.Until(() => r.Try("files-menu") == null, "the menu stayed when another window came to the front");
        }
        r.Front();

        // undo, redo and refresh on the page's menu, and what they say
        r.ClickRow("two.txt"); r.Key(VirtualKeyShort.F2);
        r.El("files-rename"); Keyboard.Type("second"); r.Key(VirtualKeyShort.RETURN);
        r.Until(() => File.Exists(r.In("second.txt")), "the rename");
        // a message takes a row of its own under the list, and the list gets that much shorter: this point is free page with and without one
        var page = new Point(low.X, low.Y - (int)(80 * Scale(r)));
        AutomationElement Page(string id)
        {
            Assert.IsTrue(r.El("files-list").BoundingRectangle.Contains(page) && !r.Rows().Values.Any(x => x.BoundingRectangle.Contains(page)), "no free page at " + page);
            Mouse.RightClick(page); return r.El("files-menu-" + id);
        }
        Page("refresh");
        var undo = r.Win.FindAllDescendants().First(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("files-menu-undo"));
        Assert.AreEqual("Undo: Rename", FilesRun.NameOf(undo).Split(',')[0], true, "the undo line does not say what it takes back");
        Mouse.Click(r.Mid(undo));
        r.Until(() => File.Exists(r.In("two.txt")), "Undo on the page's menu");
        r.Until(() => r.Toast().Equals("Undone: rename", StringComparison.OrdinalIgnoreCase), "the message after Undo: " + r.Toast());
        Page("refresh");
        Mouse.Click(r.Mid(r.Win.FindAllDescendants().First(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("files-menu-redo"))));
        r.Until(() => File.Exists(r.In("second.txt")), "Redo on the page's menu");
        r.Until(() => r.Toast().Equals("Redone: rename", StringComparison.OrdinalIgnoreCase), "the message after Redo: " + r.Toast());
        r.Shot2("dark-redone");
        r.File("late.txt");
        Page("refresh"); r.Click("files-menu-refresh");
        r.Until(() => r.Names().Contains("late.txt"), "Refresh");

        // a double click on a check box ticks twice and opens nothing
        r.Click("files-view"); r.Click("files-menu-item-check-boxes");
        Thread.Sleep(500);
        var alpha = r.Row("Alpha").BoundingRectangle;
        Mouse.DoubleClick(new Point(alpha.X + (int)(18 * Scale(r)), alpha.Y + alpha.Height / 2));
        Thread.Sleep(1200);
        Assert.IsTrue(r.Names().Contains("Alpha"), "a double click on a check box opened the folder");
    }

    [TestMethod]
    public void A_clash_marks_the_newer_file_and_Enter_keeps_both_and_a_question_keeps_the_keys()
    {
        using var r = new FilesRun("hand-clash", "light", x =>
        {
            Tree(x);
            File.SetLastWriteTime(x.File("Alpha/one.txt", "the older one, coming"), new DateTime(2024, 3, 1, 10, 0, 0));
        });
        r.Sees(All, "the test's folder");
        r.Open("Alpha"); r.Sees("one.txt", "Alpha");
        r.ClickRow("one.txt"); r.Key(VirtualKeyShort.KEY_C, Ctrl); r.Key(VirtualKeyShort.BACK);
        r.Sees(All, "back up");
        r.Key(VirtualKeyShort.KEY_V, Ctrl);
        r.El("files-dialog", 8000);
        Assert.IsTrue(r.Text("files-clash-there").EndsWith("newer") && !r.Text("files-clash-coming").Contains("newer"), $"the newer one is not marked: coming [{r.Text("files-clash-coming")}], there [{r.Text("files-clash-there")}]");
        r.Shot2("light-clash-newer");

        // Tab goes round inside the question
        var inside = r.El("files-dialog").BoundingRectangle;
        var seen = new HashSet<string>();
        for (int i = 0; i < 9; i++)
        {
            r.Key(VirtualKeyShort.TAB);
            Thread.Sleep(80);
            var on = Host.Uia.FocusedElement();
            string id = on?.Properties.AutomationId.ValueOrDefault ?? "";
            Assert.IsTrue(id.StartsWith("files-dialog-") || id.StartsWith("files-clash-"), $"Tab {i + 1} left the question for {id} \"{FilesRun.NameOf(on)}\"");
            Assert.IsTrue(inside.Contains(r.Mid(on!)), id + " is not in the question");
            seen.Add(id);
        }
        Assert.IsTrue(seen.Count >= 4, "Tab does not reach every button: " + string.Join(", ", seen));
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-dialog") == null, "Esc did not close the question");
        r.Key(VirtualKeyShort.KEY_V, Ctrl);
        r.El("files-dialog", 8000);
        r.Until(() => r.El("files-dialog-keepboth").Properties.HasKeyboardFocus.ValueOrDefault, "Keep both does not have the keys");
        r.Key(VirtualKeyShort.RETURN);
        r.Until(() => Directory.GetFiles(r.Dir, "one*.txt").Length == 2, "Enter did not keep both", 15000);
        Assert.AreEqual("one", File.ReadAllText(r.In("one.txt")), "Enter wrote over the file that was there");
    }

    [TestMethod]
    public void Every_button_that_is_only_an_icon_has_a_tip()
    {
        using var r = new FilesRun("hand-tips", make: Tree);
        r.Sees(All, "the test's folder");
        r.ClickRow("one.txt");
        r.Click("files-preview");
        r.El("files-pane-close");
        Thread.Sleep(600);
        var bare = new List<string>(); int walked = 0;
        string TextIn(AutomationElement b) => string.Concat(b.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(FilesRun.NameOf).Where(t => t.Any(char.IsLetterOrDigit)));
        foreach (var b in r.Win.FindAllDescendants(cf => cf.ByControlType(ControlType.Button)))
        {
            string id = b.Properties.AutomationId.ValueOrDefault ?? "";
            var at = b.BoundingRectangle;
            if (!id.StartsWith("files-") || at.IsEmpty || b.Properties.IsOffscreen.ValueOrDefault || TextIn(b).Length > 0) continue;
            walked++;
            FilesRun.MoveTo(new Point(r.El("files-status").BoundingRectangle.X + 30, r.Mid(r.El("files-status")).Y), 3);
            Host.Until(() => Tips(r).Count == 0, 6000, 100);
            PointAt(r.Mid(b));
            if (!Host.Until(() => Tips(r).Count > 0, 5000, 100)) bare.Add(id + (b.IsEnabled ? "" : " (greyed)"));
        }
        Console.WriteLine($"FILES tips: {walked} icon buttons walked");
        Assert.IsTrue(walked >= 12, "only " + walked + " icon buttons were found");
        Assert.AreEqual("", string.Join(", ", bare), "icon buttons with no tip");
    }

    [TestMethod]
    public void A_search_keeps_the_grid_and_gives_the_place_back()
    {
        using var r = new FilesRun("hand-find", make: Many);
        r.Go(r.In("Lots"));
        r.Click("files-view-icons");
        r.Until(() => r.Rows().Values.Take(2).Select(e => e.BoundingRectangle.Y).Distinct().Count() == 1, "the grid");
        r.Key(VirtualKeyShort.END);
        r.Until(() => r.Picked() == "item 119.txt", "End in the grid");
        Thread.Sleep(400);
        int top = r.Rows().Keys.First();
        Assert.IsTrue(top > 20, "the grid did not scroll");
        void Find(string q) { r.Key(VirtualKeyShort.KEY_F, Ctrl); r.El("files-search").AsTextBox().Text = q; }
        Find("item 00");
        r.Until(() => r.Rows().Count == 10 && r.Status().StartsWith("10 items"), "the search: " + r.Status());
        Assert.AreEqual(1, r.Rows().Values.Take(2).Select(e => e.BoundingRectangle.Y).Distinct().Count(), "the results are not in the grid");
        r.Shot2("dark-search-grid");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Rows().Count > 10 && Math.Abs(r.Rows().Keys.First() - top) <= 8, $"the folder did not come back where it was: {top} -> {r.Rows().Keys.FirstOrDefault()}");

        // contents: a star searches names only and says so; the Match column shows the words around a hit
        r.Go(r.Dir);
        r.File("page.txt", "before the plum and after it");
        Find("plum");
        r.Until(() => r.State().StartsWith("No results"), "no name has plum: " + r.State());
        r.Click("files-state-contents");
        r.Until(() => r.Rows().Count == 1, "the contents were not searched", 15000);
        r.Click("files-view-details");
        r.Until(() => r.Win.FindAllDescendants().Any(e => FilesRun.NameOf(e).Contains("before the plum and after it")), "the Match column does not show the words");
        r.Shot2("dark-match-column");
        r.El("files-search").AsTextBox().Text = "pl*";
        r.Until(() => r.Text("files-search-note") == "A * or ? search matches names only.", "nothing says that a star searches names: " + r.Text("files-search-note"));
        r.Shot2("dark-star-note");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-search-in") == null, "the search did not end");
        r.Click("files-filter"); r.Click("files-menu-kind"); r.Click("files-menu-pictures");
        r.Until(() => r.Status().EndsWith("filtered out)"), "the status bar does not count what the filter hides: " + r.Status());
        r.Shot2("dark-filtered-out");
    }
}
