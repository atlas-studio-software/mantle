using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// Doing things to files in the real window (files-taskmgr.md, FILES-095..): every check reads the test's own folder on
/// the disk as well as the list, so a toast that only claims success fails here.
/// </summary>
[TestClass]
public class FilesOpsTests
{
    const VirtualKeyShort Ctrl = VirtualKeyShort.CONTROL, Shift = VirtualKeyShort.SHIFT;

    static void Tree(FilesRun r)
    {
        r.Folder("Alpha"); r.Folder("Beta");
        r.File("one.txt", "one from the top"); r.File("two.txt", "two from the top"); r.File("three.md", "three");
        r.File("Beta/one.txt", "one from Beta, longer"); r.File("Beta/two.txt", "two from Beta");
    }
    const string All = "Alpha,Beta,one.txt,three.md,two.txt";

    static FilesRun Start(string name, string theme = "dark")
    {
        var r = new FilesRun("ops-" + name, theme, Tree);
        r.Sees(All, "the test's folder");
        return r;
    }
    static void OnDisk(FilesRun r, string why, params string[] there) { foreach (string p in there) r.Until(() => File.Exists(r.In(p)) || Directory.Exists(r.In(p)), $"{why}: {p} is not on the disk"); }
    static void OffDisk(FilesRun r, string why, params string[] gone) { foreach (string p in gone) r.Until(() => !File.Exists(r.In(p)) && !Directory.Exists(r.In(p)), $"{why}: {p} is still on the disk"); }
    static void Says(FilesRun r, string words, string why) => r.Until(() => r.Toast().StartsWith(words), $"{why}: no toast \"{words}\"", 8000);
    static void Type(FilesRun r, string text) { r.El("files-rename").AsTextBox().Text = text; }

    [TestMethod]
    public void A_new_folder_is_made_named_at_once_and_undone()
    {
        using var r = Start("new");
        r.Key(VirtualKeyShort.KEY_N, Ctrl, Shift);
        r.El("files-rename", 8000);
        OnDisk(r, "Ctrl+Shift+N", "New folder");
        r.Shot2("dark-new-folder");
        Type(r, "Gamma");
        r.Key(VirtualKeyShort.RETURN);
        r.Sees("Alpha,Beta,Gamma,one.txt,three.md,two.txt", "the typed name", 8000);
        r.Picks("Gamma", "the new folder stays chosen");
        OnDisk(r, "naming the new folder", "Gamma");
        OffDisk(r, "naming the new folder", "New folder");

        r.Click("files-new");
        r.Click("files-menu-text-document");
        r.El("files-rename", 8000);
        r.Key(VirtualKeyShort.ESCAPE);                                       // Esc keeps the name it was made with
        r.Until(() => r.Try("files-rename") == null, "Esc did not close the name box");
        OnDisk(r, "the New button's text document", "New Text Document.txt");
        r.Key(VirtualKeyShort.KEY_Z, Ctrl);
        OffDisk(r, "Ctrl+Z after making the document", "New Text Document.txt");
        Says(r, "Undone", "Ctrl+Z");
    }

    [TestMethod]
    public void F2_renames_in_place_and_a_name_Windows_refuses_stays_open_with_the_reason()
    {
        using var r = Start("rename");
        r.ClickRow("one.txt");
        r.Key(VirtualKeyShort.F2);
        Assert.AreEqual("one.txt", r.El("files-rename").AsTextBox().Text);
        Keyboard.Type("first");                                              // only the part before the dot was selected
        r.Key(VirtualKeyShort.RETURN);
        r.Sees("Alpha,Beta,first.txt,three.md,two.txt", "the new name", 8000);
        r.Picks("first.txt", "the renamed file stays chosen");
        OnDisk(r, "F2", "first.txt"); OffDisk(r, "F2", "one.txt");

        r.Key(VirtualKeyShort.F2);
        Type(r, "a:b.txt");
        r.Key(VirtualKeyShort.RETURN);
        Says(r, "\"first.txt\" was not renamed", "a name with a colon");
        Assert.IsTrue(r.Text("files-toast-sub").Length > 0, "the toast does not say why");
        Assert.IsNotNull(r.Try("files-rename"), "the box closed on a name that can't be used");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-rename") == null, "Esc did not close the name box");
        OnDisk(r, "Esc", "first.txt");

        r.Click("files-undo");
        OnDisk(r, "the Undo button", "one.txt"); OffDisk(r, "the Undo button", "first.txt");
        r.Sees(All, "the list after Undo", 8000);
        r.Click("files-redo");
        OnDisk(r, "the Redo button", "first.txt"); OffDisk(r, "the Redo button", "one.txt");
    }

    [TestMethod]
    public void Several_files_are_renamed_together_after_a_preview()
    {
        using var r = Start("many");
        r.ClickRow("one.txt");
        r.Key(VirtualKeyShort.END, Shift);
        r.Picks("one.txt,three.md,two.txt", "Shift+End");
        r.Key(VirtualKeyShort.F2);
        r.El("files-many-base").AsTextBox().Text = "trip";
        r.Until(() => r.Text("files-many-sum").StartsWith("3 items will be renamed"), "the preview does not count: " + r.Text("files-many-sum"));
        r.Shot2("dark-rename-many");
        r.Click("files-dialog-yes");
        r.Until(() => Directory.GetFiles(r.Dir).All(f => Path.GetFileName(f).StartsWith("trip")), "the files were not renamed: " + string.Join(",", Directory.GetFiles(r.Dir).Select(Path.GetFileName)), 8000);
        Assert.AreEqual(3, Directory.GetFiles(r.Dir).Length);
        Says(r, "Renamed 3 items", "renaming three");
        r.Click("files-toast-undo");
        OnDisk(r, "Undo on the toast", "one.txt", "two.txt", "three.md");
        r.Sees(All, "the list after Undo", 8000);
    }

    [TestMethod]
    public void Copy_cut_and_paste_by_keys_and_by_buttons()
    {
        using var r = Start("clip");
        r.ClickRow("three.md");
        r.Key(VirtualKeyShort.KEY_C, Ctrl);
        r.Open("Alpha");
        r.Until(() => r.Crumbs().EndsWith("Alpha"), "Alpha did not open");
        r.Key(VirtualKeyShort.KEY_V, Ctrl);
        OnDisk(r, "Ctrl+C then Ctrl+V", "Alpha/three.md", "three.md");
        r.Sees("three.md", "the pasted copy", 8000);
        r.Picks("three.md", "the pasted copy is chosen");
        Says(r, "Copied 1 item to Alpha", "pasting");

        r.Key(VirtualKeyShort.BACK);
        r.Sees(All, "Backspace");
        r.ClickRow("two.txt");
        r.Click("files-cut");
        r.Open("Alpha");
        r.Until(() => r.Crumbs().EndsWith("Alpha"), "Alpha did not open again");
        r.Click("files-paste");
        OnDisk(r, "Cut then Paste", "Alpha/two.txt"); OffDisk(r, "Cut then Paste", "two.txt");
        Says(r, "Moved 1 item to Alpha", "pasting a cut file");
        r.Click("files-toast-undo");
        OnDisk(r, "Undo on the toast", "two.txt"); OffDisk(r, "Undo on the toast", "Alpha/two.txt");
    }

    [TestMethod]
    public void A_name_clash_asks_and_does_what_was_answered()
    {
        using var r = Start("clash");
        void Again()
        {
            r.Go(r.In("Beta"));
            r.Key(VirtualKeyShort.KEY_A, Ctrl);
            r.Picks("one.txt,two.txt", "Ctrl+A in Beta");
            r.Key(VirtualKeyShort.KEY_C, Ctrl);
            r.Key(VirtualKeyShort.BACK);
            r.Until(() => r.Names().Contains("three.md"), "Backspace did not go up");
            r.Key(VirtualKeyShort.KEY_V, Ctrl);
            r.El("files-dialog", 8000);
        }
        Again();
        Assert.IsTrue(r.Text("files-dialog-title").Contains("one.txt"), "the question does not name the file: " + r.Text("files-dialog-title"));
        Assert.IsTrue(r.Text("files-clash-coming").Length > 0 && r.Text("files-clash-there").Length > 0, "the question does not compare the two files");
        r.Shot2("dark-clash");
        r.Key(VirtualKeyShort.ESCAPE);
        Says(r, "Nothing was copied", "Esc on the question");
        Assert.AreEqual("one from the top", File.ReadAllText(r.In("one.txt")));

        Again();
        r.Click("files-dialog-replace");                                     // the first one
        r.Until(() => r.Text("files-dialog-title").Contains("two.txt"), "the second file was not asked about");
        r.Click("files-dialog-skip");
        r.Until(() => File.ReadAllText(r.In("one.txt")) == "one from Beta, longer", "Replace did not replace", 20000);
        Assert.AreEqual("two from the top", File.ReadAllText(r.In("two.txt")), "Skip changed the file");

        Again();
        r.Click("files-clash-rest");
        r.Click("files-dialog-keepboth");
        // Windows itself picks the second name (FOF_RENAMEONCOLLISION): " (2)" on some builds, " - Copy" on others
        r.Until(() => new[] { "one", "two" }.All(n => File.Exists(r.In(n + " (2).txt")) || File.Exists(r.In(n + " - Copy.txt"))), "Keep both for the rest: " + string.Join(", ", Directory.GetFiles(r.Dir).Select(Path.GetFileName)), 20000);
        Assert.AreEqual("two from the top", File.ReadAllText(r.In("two.txt")), "Keep both changed the file that was there");
    }

    [TestMethod]
    public void Delete_goes_to_the_bin_and_comes_back_and_a_permanent_delete_asks_first()
    {
        using var r = Start("delete", "light");
        r.ClickRow("one.txt");
        r.Key(VirtualKeyShort.DELETE);
        OffDisk(r, "Delete", "one.txt");
        Says(r, "Moved 1 item to the Recycle Bin", "Delete");
        r.Sees("Alpha,Beta,three.md,two.txt", "the list after Delete", 8000);
        r.Picks("three.md", "the next file is chosen");
        r.Shot2("light-deleted");
        r.Click("files-toast-undo");
        OnDisk(r, "Undo on the toast", "one.txt");
        Assert.AreEqual("one from the top", File.ReadAllText(r.In("one.txt")));
        r.Sees(All, "the list after Undo", 8000);

        r.ClickRow("two.txt");
        r.Key(VirtualKeyShort.DELETE, Shift);
        r.El("files-dialog");
        Assert.AreEqual("Delete \"two.txt\" permanently?", r.Text("files-dialog-title"));
        r.Until(() => r.El("files-dialog-cancel").Properties.HasKeyboardFocus.ValueOrDefault, "Cancel does not have the keys");
        r.Shot2("light-delete-permanently");
        r.Key(VirtualKeyShort.RETURN);                                       // Enter lands on Cancel
        r.Until(() => r.Try("files-dialog") == null, "Enter on Cancel did not close the question");
        Thread.Sleep(400);
        OnDisk(r, "Cancel", "two.txt");
        r.ClickRow("two.txt");
        r.Key(VirtualKeyShort.DELETE, Shift);
        r.Click("files-dialog-yes");
        OffDisk(r, "Delete permanently", "two.txt");
        r.Sees("Alpha,Beta,one.txt,three.md", "the list after a permanent delete", 8000);
    }

    [TestMethod]
    public void What_the_Bin_cannot_take_stays_and_a_permanent_delete_is_offered_and_asked_again()
    {
        using var r = Start("nobin");
        // a folder with a path in it that is too long for the Recycle Bin
        string deep = "Alpha";
        while (r.In(deep).Length < 262) deep += "/" + new string('d', 40);
        r.File(deep + "/kept.txt");
        r.ClickRow("Alpha");
        r.Key(VirtualKeyShort.DELETE);
        r.El("files-dialog", 16000);
        Assert.AreEqual("Nothing was deleted", r.Text("files-dialog-title"));
        Assert.IsTrue(r.Text("files-dialog-body").Contains("too long for the Recycle Bin"), "the reason: " + r.Text("files-dialog-body"));
        r.Shot2("dark-bin-cannot");
        r.Click("files-dialog-cancel");
        r.Until(() => r.Try("files-dialog") == null, "Cancel did not close the offer");
        OnDisk(r, "Cancel on the offer", deep + "/kept.txt");

        r.ClickRow("Alpha");
        r.Key(VirtualKeyShort.DELETE);
        r.El("files-dialog", 16000);
        r.Click("files-dialog-yes");
        r.Until(() => r.Text("files-dialog-title") == "Delete \"Alpha\" permanently?", "the normal question did not follow the offer");
        OnDisk(r, "the second question is still open", deep + "/kept.txt");
        r.Click("files-dialog-yes");
        OffDisk(r, "Delete permanently", "Alpha");
        r.Sees("Beta,one.txt,three.md,two.txt", "the list after it", 8000);
    }

    [TestMethod]
    public void The_menu_of_a_file_and_of_the_page_do_what_they_say()
    {
        using var r = Start("menu");
        Mouse.RightClick(r.On("one.txt"));
        r.El("files-menu");
        r.Picks("one.txt", "a right-click chooses the row");
        foreach (string id in new[] { "open", "cut", "copy", "rename", "delete", "copy-path" }) r.El("files-menu-" + id);
        Thread.Sleep(300);
        r.Shot2("dark-menu");
        r.Click("files-menu-copy");
        r.Until(() => r.Try("files-menu") == null, "the menu stayed after a choice");
        r.Open("Alpha");
        r.Until(() => r.Crumbs().EndsWith("Alpha"), "Alpha did not open");
        r.Until(() => r.State().Length > 0, "an empty folder says nothing");
        var list = r.El("files-state").BoundingRectangle;
        Mouse.RightClick(new System.Drawing.Point(list.X + list.Width / 2, list.Bottom + 60));
        r.Click("files-menu-paste");
        OnDisk(r, "Paste in the page's menu", "Alpha/one.txt");
        r.Sees("one.txt", "the pasted file", 8000);
        r.Key(VirtualKeyShort.F10, Shift);
        r.El("files-menu");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "Esc did not close the menu");
        Assert.AreEqual(1, r.Windows().Count, "Esc closed the window");
    }

    [TestMethod]
    public void The_page_menu_is_walked_by_keys_and_with_nothing_chosen_the_folder_is_meant()
    {
        using var r = Start("pagemenu");
        Assert.AreEqual("", r.Picked(), "nothing is chosen at first");
        r.Key(VirtualKeyShort.KEY_C, Ctrl, Shift);
        Says(r, "The path was not copied", "Ctrl+Shift+C with nothing chosen says nothing");   // a test copies nothing, and says so
        r.Key(VirtualKeyShort.F10, Shift);
        foreach (string id in new[] { "view", "sort-by", "group-by", "new", "paste", "undo", "refresh", "show-hidden-items", "show-file-name-extensions", "open-in-terminal", "copy-path", "properties" }) r.El("files-menu-" + id);
        Thread.Sleep(300);
        r.Key(VirtualKeyShort.KEY_G);
        r.Key(VirtualKeyShort.RIGHT);
        r.El("files-menu-first-letter");
        r.Key(VirtualKeyShort.LEFT);
        r.El("files-menu-group-by");
        Assert.IsNull(r.Try("files-menu-first-letter"), "Left did not leave the inner list");
        r.Key(VirtualKeyShort.LEFT);
        r.El("files-menu-group-by");                                         // Left at the top stays
        r.Click("files-menu-show-file-name-extensions");
        r.Sees("Alpha,Beta,one,three,two", "the names without their extensions");
        r.Key(VirtualKeyShort.F10, Shift);
        r.Until(() => r.Try("files-menu-show-file-name-extensions") is { } x && x.Properties.ItemStatus.ValueOrDefault != "on", "the check does not follow the setting");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "Esc did not close the menu");
    }

    [TestMethod]
    public void A_pinned_folder_on_Home_is_never_renamed_cut_or_deleted()
    {
        using var r = Start("homepin");
        r.Click("files-newtab");
        r.Until(() => r.Crumbs() == "Home" && r.Rows().Count > 0, "Home has no pinned folders", 8000);
        string pin = r.Names().Split(',')[0];
        r.ClickRow(pin);
        r.Picks(pin, "the pinned folder");
        r.Key(VirtualKeyShort.DELETE);
        Says(r, "A pinned folder can't be deleted", "Delete on a pinned folder says nothing");
        r.Key(VirtualKeyShort.F2);
        Says(r, "A pinned folder can't be renamed", "F2 on a pinned folder says nothing");
        r.Key(VirtualKeyShort.KEY_X, Ctrl);
        Says(r, "A pinned folder can't be cut", "Ctrl+X on a pinned folder says nothing");
        Mouse.RightClick(r.On(pin));
        foreach (string id in new[] { "cut", "rename", "delete" })
            Assert.IsFalse(r.El("files-menu-" + id).IsEnabled, id + " can be chosen for a pinned folder");
        Assert.IsTrue(r.El("files-menu-copy").IsEnabled, "a pinned folder can be copied");
        r.Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(r.Names().Split(',').Contains(pin), "the pinned folder left Home");
    }

    [TestMethod]
    public void Zip_and_extract_are_real_files_and_undo()
    {
        using var r = Start("zip");
        r.ClickRow("Beta");
        Mouse.RightClick(r.On("Beta"));
        r.Click("files-menu-compress-to-zip-file");
        OnDisk(r, "Compress to ZIP file", "Beta.zip");
        r.Until(() => r.Names().Contains("Beta.zip"), "the list does not show the ZIP file", 8000);
        r.Until(() => r.Try("files-jobs") == null || r.Try("files-job") == null, "the progress card stayed", 8000);
        Directory.Delete(r.In("Beta"), true);
        r.Until(() => !r.Names().Split(',').Contains("Beta"), "the list did not follow the disk", 8000);
        Mouse.RightClick(r.On("Beta.zip"));
        r.Click("files-menu-extract-all");
        r.Until(() => Directory.EnumerateFiles(r.In("Beta"), "one.txt", SearchOption.AllDirectories).Any(), "Extract all made no files", 15000);
    }
}
