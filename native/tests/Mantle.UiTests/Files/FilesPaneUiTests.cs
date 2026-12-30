using System.Drawing;
using System.Security.Cryptography;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>The pane at the right: Preview (FILES-249..254) and Properties (FILES-255..260), with its buttons and keys (183, 186, 193).</summary>
[TestClass]
public class FilesPaneUiTests
{
    [TestMethod]
    public void Preview_shows_the_picture_the_text_or_why_not()
    {
        using var r = new FilesRun("preview", make: x =>
        {
            x.Folder("Album"); x.File("notes.txt", "first line of words\nsecond line"); x.File("empty.txt", "");
            x.File("long.txt", string.Concat(Enumerable.Range(0, 30000).Select(i => "line " + i + "\n")));
            FilesPicturesTests.Photo(x.In("dawn.png"), 640, 400, Color.SteelBlue); x.File("broken.png", "not a picture");
        });
        r.Until(() => r.Rows().Count == 6, "the test's folder");
        r.Click("files-preview");
        r.Until(() => r.Text("files-pane-note") == "Select a file to preview it", "nothing selected: " + r.Text("files-pane-note"));
        r.ClickRow("dawn.png");
        r.Until(() => r.Try("files-pane-picture") != null, "the picture is not drawn: " + r.Text("files-pane-note"), 10000);
        Assert.AreEqual("", r.Text("files-pane-note"), "the loading line stayed");
        r.Shot("dark-preview");
        r.ClickRow("notes.txt");
        r.Until(() => r.Text("files-pane-text").Contains("second line"), "the text is not shown");
        Assert.IsNull(r.Try("files-pane-picture"), "the last picture stayed");
        r.ClickRow("empty.txt");
        r.Until(() => r.Text("files-pane-empty") == "The file is empty.", "an empty file");
        r.ClickRow("long.txt");
        r.Until(() => r.Text("files-pane-text").StartsWith("line 0"), "a long text");
        r.ClickRow("broken.png");
        r.Until(() => r.Text("files-pane-note").Contains("could not be decoded"), "a broken picture: " + r.Text("files-pane-note"));
        r.ClickRow("Album");
        r.Until(() => r.Text("files-pane-name") == "Album" && r.Text("files-pane-note").Length > 0 && !r.Text("files-pane-note").StartsWith("Loading"), "a folder: " + r.Text("files-pane-note"));
        r.Key(VirtualKeyShort.KEY_A, VirtualKeyShort.CONTROL);
        r.Until(() => r.Text("files-pane-note") == "6 items selected", "several: " + r.Text("files-pane-note"));
        r.Click("files-pane-close");
        r.Until(() => r.Try("files-pane") == null, "the pane did not close");
    }

    [TestMethod]
    public void Properties_say_what_it_is_and_compute_a_checksum()
    {
        using var r = new FilesRun("properties", "light", make: x =>
        {
            x.File("report.txt", "synthetic words"); x.File("other.bin", "0123456789");
            x.File(Path.Combine("Trip", "a.txt"), "12345"); x.File(Path.Combine("Trip", "Day 2", "b.txt"), "1234567");
        });
        r.Until(() => r.Rows().Count == 3, "the test's folder");
        r.ClickRow("report.txt");
        r.Key(VirtualKeyShort.RETURN, VirtualKeyShort.ALT);
        r.Until(() => r.Text("files-prop-size").StartsWith("15 bytes"), "the size: " + r.Text("files-prop-size"));
        Assert.AreEqual("report.txt", r.Text("files-pane-name"));
        Assert.AreEqual(r.Dir, r.Text("files-prop-location"), true);
        foreach (string id in new[] { "type", "created", "modified", "accessed", "attributes" }) Assert.AreNotEqual("", r.Text("files-prop-" + id), id);
        r.Click("files-hash-go");
        string want = Convert.ToHexString(SHA256.HashData(System.IO.File.ReadAllBytes(r.In("report.txt"))));
        r.Until(() => r.Text("files-hash-out").Equals(want, StringComparison.OrdinalIgnoreCase), "SHA-256: " + r.Text("files-hash-out"));
        r.Shot("light-properties");
        r.Click("files-hash-kind");
        r.Click("files-menu-md5");
        r.Click("files-hash-go");
        want = Convert.ToHexString(MD5.HashData(System.IO.File.ReadAllBytes(r.In("report.txt"))));
        r.Until(() => r.Text("files-hash-out").Equals(want, StringComparison.OrdinalIgnoreCase), "MD5: " + r.Text("files-hash-out"));

        r.ClickRow("Trip");
        r.Until(() => r.Text("files-prop-size").StartsWith("12 bytes"), "a folder's size: " + r.Text("files-prop-size"));
        StringAssert.Contains(r.Text("files-prop-contains"), "2 files");
        StringAssert.Contains(r.Text("files-prop-contains"), "1 folder");
        Assert.IsNull(r.Try("files-hash-go"), "a folder has no checksum");
        r.Key(VirtualKeyShort.KEY_A, VirtualKeyShort.CONTROL);
        r.Until(() => r.Text("files-pane-name") == "3 items selected" && r.Text("files-prop-files") == "2" && r.Text("files-prop-folders") == "1", "several: " + r.Text("files-pane-name"));
    }

    [TestMethod]
    public void The_pane_opens_by_button_key_and_menu_and_Esc_closes_it_last()
    {
        using var r = new FilesRun("panekeys", make: x => { x.File("one.txt"); x.File("two.txt"); });
        r.Until(() => r.Rows().Count == 2, "the test's folder");
        string Lit(string id) { try { return r.Try(id)?.Properties.ItemStatus.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
        r.Key(VirtualKeyShort.KEY_P, VirtualKeyShort.ALT);
        r.Until(() => r.Text("files-pane-title") == "Preview" && Lit("files-preview") == "on" && Lit("files-properties") == "off", "Alt+P");
        r.Click("files-properties");
        r.Until(() => r.Text("files-pane-title") == "Properties" && Lit("files-properties") == "on" && Lit("files-preview") == "off", "the Properties button");
        r.Key(VirtualKeyShort.KEY_P, VirtualKeyShort.ALT, VirtualKeyShort.SHIFT);
        r.Until(() => r.Try("files-pane") == null, "Alt+Shift+P did not close it again");
        Mouse.Click(r.On("one.txt"), MouseButton.Right);
        r.Click("files-menu-properties");
        r.Until(() => r.Text("files-pane-name") == "one.txt", "Properties in the menu");
        r.Front();
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Picked() == "", "the first Esc clears the selection");
        Assert.IsNotNull(r.Try("files-pane"), "the first Esc closed the pane too");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-pane") == null, "the second Esc did not close the pane");
    }

    [TestMethod]
    public void With_nothing_chosen_the_pane_counts_the_items_and_Alt_Enter_is_about_the_folder()
    {
        using var r = new FilesRun("panefolder", make: x => { x.File("one.txt", "1234"); x.File("old.wmv"); x.File("odd.zzz", "\0\u0001\u0002"); });
        r.Until(() => r.Rows().Count == 3, "the test's folder");
        bool Says(string words) => r.Try("files-pane")?.FindAllDescendants().Any(e => FilesRun.NameOf(e).StartsWith(words)) ?? false;
        r.Click("files-properties");
        r.Until(() => Says("3 items here. Select one to see its properties."), "nothing chosen");
        r.ClickRow("one.txt");
        r.Until(() => r.Text("files-prop-size").StartsWith("4 bytes"), "the file that was chosen");
        r.Click("files-pane-close");
        r.Until(() => r.Try("files-pane") == null, "the pane's close button");

        r.Click("files-preview");
        r.ClickRow("old.wmv");
        r.Until(() => Says("Mantle cannot preview .wmv"), "a kind Mantle can't show");
        r.ClickRow("odd.zzz");
        r.Until(() => Says("A binary file: no text to show."), "a file that is not text");

        r.Front();
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Picked() == "", "Esc clears the selection");
        r.Key(VirtualKeyShort.RETURN, VirtualKeyShort.ALT);
        r.Until(() => r.Text("files-pane-name") == Path.GetFileName(r.Dir) && r.Text("files-prop-contains").StartsWith("3 files"), "the folder itself: " + r.Text("files-pane-name"));
    }
}
