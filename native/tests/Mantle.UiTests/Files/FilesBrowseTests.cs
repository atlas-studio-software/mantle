using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// Browsing in the real window (files-taskmgr.md, FILES-001..): opened the way a person opens it, over folders the test
/// made, read back through UI Automation and pressed with the real mouse and keys.
/// </summary>
[TestClass]
public class FilesBrowseTests
{
    static void Tree(FilesRun r)
    {
        r.Folder("Alpha"); r.Folder("Beta", "Inner"); r.Folder("Empty");
        r.File("item 2.txt", new string('b', 3000)); r.File("item 10.txt", "ten"); r.File("notes.md", new string('n', 900));
        r.File("Beta/inside one.txt"); r.File("Beta/inside two.txt");
        var day = new DateTime(2026, 3, 4, 10, 0, 0);
        File.SetLastWriteTime(r.In("item 2.txt"), day); File.SetLastWriteTime(r.In("item 10.txt"), day.AddDays(2)); File.SetLastWriteTime(r.In("notes.md"), day.AddDays(1));
    }
    const string All = "Alpha,Beta,Empty,item 2.txt,item 10.txt,notes.md";

    [TestMethod]
    public void Win_E_opens_a_window_with_the_places_and_the_close_button_ends_it()
    {
        using var r = new FilesRun("open", make: Tree);
        r.Sees(All, "folders first, then files in natural order");
        foreach (string id in new[] { "files-place-home", "files-place-this-pc", "files-place-recycle-bin", "files-place-network", "files-newtab", "files-min", "files-max", "files-back", "files-forward", "files-up", "files-refresh", "files-view-details", "files-view-icons" })
            Assert.IsTrue(FilesRun.NameOf(r.El(id)).Length > 0, id + " has no name");
        r.Until(() => r.Status().StartsWith("6 items"), "the status line does not count the items");
        r.Shot("dark-folder");
        r.Open();                                                            // Win+E again is a second window
        Assert.AreEqual(2, r.Windows().Count, "Win+E did not open a second window");
        var h = r.Hwnd;
        r.Click("files-close");
        r.Until(() => !Win32.IsWindow(h), "the close button did not end the window");
        Assert.AreEqual(1, r.Windows().Count, "closing one window took the other with it");
    }

    [TestMethod]
    public void The_twist_beside_This_PC_hides_and_shows_the_drives_and_opens_nothing()
    {
        using var r = new FilesRun("twist", make: Tree);
        r.Sees(All, "the test's folder");
        int Places() => r.Ids().Count(x => x.StartsWith("files-place-"));
        r.Until(() => r.Win.FindFirstDescendant(cf => cf.ByName("Reading drives\u2026")) == null, "the drives were never read");
        int open = Places();
        string at = r.Crumbs();
        Assert.AreEqual("Hide drives", r.Text("files-drives-twist"));
        r.Click("files-drives-twist");
        r.Until(() => r.Text("files-drives-twist") == "Show drives" && Places() < open, "the drives did not go");
        Thread.Sleep(700);                                                   // longer than a folder takes to open
        Assert.AreEqual(at, r.Crumbs(), "a press on the twist opened This PC");
        r.Click("files-drives-twist");
        r.Until(() => Places() == open, "the drives did not come back");
        Thread.Sleep(700);
        Assert.AreEqual(at, r.Crumbs(), "a press on the twist opened This PC");
        r.Sees(All, "the folder on show");
    }

    [TestMethod]
    public void Folders_open_and_back_forward_and_up_return_to_the_same_item()
    {
        using var r = new FilesRun("nav", make: Tree);
        r.Sees(All, "the test's folder");
        r.Open("Beta");
        r.Sees("Inner,inside one.txt,inside two.txt", "a double-click opens the folder");
        r.Click("files-back");
        r.Sees(All, "the Back button");
        r.Picks("Beta", "Back selects the folder it came from");
        r.Click("files-forward");
        r.Sees("Inner,inside one.txt,inside two.txt", "the Forward button");
        r.Click("files-up");
        r.Sees(All, "the Up button");
        r.Picks("Beta", "Up selects the folder it came from");
        r.Key(VirtualKeyShort.RETURN);
        r.Sees("Inner,inside one.txt,inside two.txt", "Enter opens the selected folder");
        r.Key(VirtualKeyShort.LEFT, VirtualKeyShort.ALT);
        r.Sees(All, "Alt+Left");
        r.Key(VirtualKeyShort.RIGHT, VirtualKeyShort.ALT);
        r.Sees("Inner,inside one.txt,inside two.txt", "Alt+Right");
        r.Key(VirtualKeyShort.UP, VirtualKeyShort.ALT);
        r.Sees(All, "Alt+Up");
        r.Key(VirtualKeyShort.RETURN);
        r.Sees("Inner,inside one.txt,inside two.txt", "Enter again");
        r.Key(VirtualKeyShort.BACK);
        r.Sees(All, "Backspace");
    }

    [TestMethod]
    public void Crumbs_and_a_typed_path_go_to_the_folder_and_a_wrong_one_says_why()
    {
        using var r = new FilesRun("address", make: Tree);
        r.Go(r.In("Beta", "Inner"));
        r.Until(() => r.State() == "This folder is empty", "an empty folder does not say so");
        r.Until(() => r.Crumbs().EndsWith("sandbox/Beta/Inner"), "the crumbs do not name the levels");
        var beta = r.El("files-crumbs").FindAllDescendants().First(e => FilesRun.NameOf(e) == "Beta");
        Mouse.Click(r.Mid(beta));
        r.Sees("Inner,inside one.txt,inside two.txt", "a click on a crumb opens that level");

        r.Key(VirtualKeyShort.KEY_L, VirtualKeyShort.CONTROL);
        Assert.AreEqual(r.In("Beta"), r.El("files-address").AsTextBox().Text, "Ctrl+L does not show the folder's path");
        Keyboard.Type("..");                                                 // the whole path is selected, so typing replaces it
        r.Key(VirtualKeyShort.RETURN);
        r.Sees(All, "a relative path is joined to the folder on screen");

        r.Key(VirtualKeyShort.KEY_D, VirtualKeyShort.ALT);
        r.El("files-address");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-address") == null, "Esc does not leave the address box");
        r.Sees(All, "Esc in the address box stays in the folder");

        r.Go(r.In("not there"), wait: false);
        r.Until(() => r.State() == "not there could not be opened" && r.Text("files-state-sub").Length > 10, "a folder that is not there does not say so");
        r.Shot("dark-error");
        r.Click("files-state-back");
        r.Sees(All, "Go back from the error");
        r.Go("%NOPE%", wait: false);
        r.Until(() => r.Toast().Length > 0, "an unknown %name% says nothing");
        r.Sees(All, "a path that cannot be read leaves the folder on screen");
    }

    [TestMethod]
    public void Column_heads_sort_and_the_folder_remembers_it()
    {
        using var r = new FilesRun("sort", make: Tree);
        r.Sees(All, "by name");
        r.Click("files-col-name");
        r.Sees("Empty,Beta,Alpha,notes.md,item 10.txt,item 2.txt", "a second press on Name turns it round, folders still first");
        r.Click("files-col-size");
        r.Until(() => r.Names().EndsWith("item 2.txt,notes.md,item 10.txt"), "Size does not start with the largest");
        r.Click("files-col-date");
        r.Until(() => r.Names().EndsWith("item 10.txt,notes.md,item 2.txt"), "Date does not start with the newest");
        r.Go(r.In("Beta"));
        r.Click("files-back");
        r.Until(() => r.Names().EndsWith("item 10.txt,notes.md,item 2.txt"), "the folder forgot its sort");
    }

    [TestMethod]
    public void The_mouse_and_the_keys_select()
    {
        using var r = new FilesRun("select", make: Tree);
        r.Sees(All, "the test's folder");
        r.ClickRow("Beta"); r.Picks("Beta", "a click");
        Keyboard.Press(VirtualKeyShort.CONTROL);
        try { r.ClickRow("item 10.txt"); } finally { Keyboard.Release(VirtualKeyShort.CONTROL); }
        r.Picks("Beta,item 10.txt", "Ctrl+click adds");
        r.Until(() => r.Status().StartsWith("2 items selected"), "the status line does not count the selection");
        Keyboard.Press(VirtualKeyShort.SHIFT);
        try { r.ClickRow("notes.md"); } finally { Keyboard.Release(VirtualKeyShort.SHIFT); }
        r.Picks("item 10.txt,notes.md", "Shift+click takes the range from the last click");
        r.Key(VirtualKeyShort.HOME); r.Picks("Alpha", "Home");
        r.Key(VirtualKeyShort.DOWN); r.Picks("Beta", "Down");
        r.Key(VirtualKeyShort.DOWN, VirtualKeyShort.SHIFT); r.Picks("Beta,Empty", "Shift+Down");
        r.Key(VirtualKeyShort.END); r.Picks("notes.md", "End");
        r.Key(VirtualKeyShort.KEY_A, VirtualKeyShort.CONTROL); r.Picks(All, "Ctrl+A");
        Keyboard.Type("no"); r.Picks("notes.md", "typing a name");
        Thread.Sleep(1200);
        r.Key(VirtualKeyShort.ESCAPE); r.Picks("", "Esc");

        // a drag over empty space draws a box and takes what it touches
        var last = r.Row("notes.md").BoundingRectangle; var first = r.Row("item 2.txt").BoundingRectangle;
        var from = new Point(last.X + last.Width / 2, last.Bottom + 60);
        FilesRun.MoveTo(from); Mouse.Down(MouseButton.Left);
        try { FilesRun.MoveTo(new Point(first.X + 20, first.Y + first.Height / 2)); Thread.Sleep(150); r.Shot2("dark-band"); }
        finally { Mouse.Up(MouseButton.Left); }
        r.Picks("item 2.txt,item 10.txt,notes.md", "the box");
    }

    [TestMethod]
    public void A_file_opens_with_its_own_app_through_Core()
    {
        using var r = new FilesRun("openfile", make: Tree);
        r.Sees(All, "the test's folder");
        r.Open("notes.md");
        // --test never starts an app: Core answers what it would have done, and the window says so
        r.Until(() => r.Toast() == "notes.md was not opened" && r.Text("files-toast-sub").Contains("would open it in its app"), "the double-click did not reach Core's open");
        r.Click("files-toast-close");
        r.Until(() => r.Toast() == "", "the message does not close");
    }

    [TestMethod]
    public void A_change_on_disk_shows_by_itself_and_keeps_the_selection_and_the_place()
    {
        using var r = new FilesRun("live", make: x => { for (int i = 1; i <= 300; i++) x.File($"file {i:000}.txt"); });
        r.Until(() => r.Status().StartsWith("300 items"), "300 files");
        r.ClickRow("file 003.txt");
        r.Key(VirtualKeyShort.END);
        r.Until(() => r.Picked() == "file 300.txt", "End");
        for (int i = 0; i < 20; i++) r.Key(VirtualKeyShort.UP);
        r.Picks("file 280.txt", "twenty up");
        int y = r.Row("file 280.txt").BoundingRectangle.Y;
        r.File("file 290b.txt");
        r.Until(() => r.Status().Contains("301 items"), "a new file did not appear by itself", 8000);
        r.Picks("file 280.txt", "the refresh lost the selection");
        Assert.AreEqual(y, r.Row("file 280.txt").BoundingRectangle.Y, 2, "the refresh moved the list");
        File.Delete(r.In("file 280.txt"));
        r.Until(() => r.Status().StartsWith("300 items") || r.Status().Contains("300 items"), "a deleted file did not leave by itself", 8000);
        r.Picks("", "a file that is gone stays selected");
    }

    [TestMethod]
    public void Ten_thousand_items_scroll_end_to_end_with_a_screenful_of_rows()
    {
        using var r = new FilesRun("big", make: x => { x.Folder("Many"); for (int i = 0; i < 10000; i++) File.Create(x.In("Many", $"row {i:00000}.dat")).Dispose(); });
        r.Go(r.In("Many"));
        r.Until(() => r.Cells().Count == 10000, "10,000 items never arrived", 20000);
        r.Until(() => r.Names().StartsWith("row 00000.dat,row 00001.dat"), "the first rows");
        int most = r.Cells().Made, live = r.Cells().Live;
        var mid = r.Mid(r.El("files-list"));
        FilesRun.MoveTo(mid);
        for (int i = 0; i < 25; i++) { FilesRun.Wheel(-6); Thread.Sleep(30); live = Math.Max(live, r.Cells().Live); }
        r.Until(() => !r.Names().StartsWith("row 00000"), "the wheel did not scroll");
        r.Front();
        for (int i = 0; i < 40; i++) { r.Key(VirtualKeyShort.NEXT); live = Math.Max(live, r.Cells().Live); }
        r.Key(VirtualKeyShort.END);
        r.Until(() => r.Names().EndsWith("row 09999.dat"), "End does not reach the last item");
        r.Picks("row 09999.dat", "End");
        r.Key(VirtualKeyShort.HOME);
        r.Until(() => r.Names().StartsWith("row 00000.dat"), "Home does not reach the first item");
        most = Math.Max(most, r.Cells().Made); live = Math.Max(live, r.Cells().Live);
        Console.WriteLine($"FILES rows made {most}, most in use {live}, of 10000");
        Assert.IsTrue(most is > 5 and < 200, $"{most} row elements were made for 10,000 items");
        Assert.IsTrue(live is > 5 and < 200, $"{live} rows were in use at once");
    }

    [TestMethod]
    public void Tabs_open_switch_and_close_each_with_its_own_folder()
    {
        using var r = new FilesRun("tabs", make: Tree);
        r.Sees(All, "the test's folder");
        Mouse.MoveTo(r.On("Beta")); Mouse.Click(MouseButton.Middle);
        r.El("files-tab-1");
        r.Sees(All, "a middle click opens the folder behind");
        r.Click("files-tab-1");
        r.Sees("Inner,inside one.txt,inside two.txt", "the second tab");
        r.Key(VirtualKeyShort.TAB, VirtualKeyShort.CONTROL);
        r.Sees(All, "Ctrl+Tab");
        r.Click("files-newtab");
        r.El("files-tab-2");
        r.Until(() => r.Crumbs() == "Home" || r.State().Length > 0 || r.Rows().Count > 0, "a new tab shows Home");
        r.Shot("dark-tabs");
        r.Click("files-tab-0");
        r.Sees(All, "the first tab");
        r.Click("files-tab-close-1");                                       // a tab behind closes without coming forward
        r.Until(() => r.Try("files-tab-2") == null, "the close button does not close the tab");
        r.Sees(All, "closing a tab behind leaves the one on show");
        Assert.IsTrue(FilesRun.IsPicked(r.El("files-tab-0")), "closing a tab behind selected another one");
        r.Key(VirtualKeyShort.KEY_T, VirtualKeyShort.CONTROL);
        r.El("files-tab-2");
        r.Key(VirtualKeyShort.KEY_W, VirtualKeyShort.CONTROL);
        r.Until(() => r.Try("files-tab-2") == null, "Ctrl+W does not close the tab");
        r.Key(VirtualKeyShort.KEY_W, VirtualKeyShort.CONTROL);
        r.Until(() => r.Try("files-tab-1") == null, "Ctrl+W again");
        var h = r.Hwnd;
        r.Key(VirtualKeyShort.KEY_W, VirtualKeyShort.CONTROL);
        Assert.IsTrue(Host.Until(() => !Win32.IsWindow(h), 4000), "closing the last tab did not close the window");
    }

    [TestMethod]
    public void This_pc_the_icon_views_and_the_light_theme()
    {
        using var r = new FilesRun("light", "light", Tree);
        r.Sees(All, "the test's folder");
        r.ClickRow("Beta");
        r.Shot("light-folder");
        r.Click("files-view-icons");
        r.Sees(All, "the icon view shows the same items");
        var a = r.Row("Alpha").BoundingRectangle; var b = r.Row("Beta").BoundingRectangle;
        Assert.IsTrue(a.Y == b.Y && b.X > a.X, "the icon view is not a grid");
        r.Shot("light-icons");
        r.Key(VirtualKeyShort.RIGHT); r.Picks("Empty", "Right in the grid");
        r.Click("files-view-details");
        r.Until(() => r.Row("Beta").BoundingRectangle.Y > r.Row("Alpha").BoundingRectangle.Y, "back to details");
        r.Click("files-place-this-pc");
        r.Until(() => r.Names().Contains("(C:)"), "This PC does not list the C: drive");
        r.Shot("light-this-pc");
        r.Click("files-place-recycle-bin");
        r.Until(() => r.State() == "The Recycle Bin is empty" || r.Rows().Count > 0, "the Recycle Bin");
        r.Click("files-place-home");
        r.Until(() => r.State() == "Nothing here yet" || r.Rows().Count > 0, "Home");
        r.Shot("light-home");
    }
}
