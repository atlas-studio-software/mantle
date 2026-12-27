using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>Finding things in the real window (files-taskmgr.md, FILES-144..159): the search box over Core's real search, and the filter.</summary>
[TestClass]
public class FilesFindTests
{
    const VirtualKeyShort Ctrl = VirtualKeyShort.CONTROL;

    static void Tree(FilesRun r)
    {
        r.File("Alpha/lemon cake.txt", "flour and sugar"); r.File("Alpha/plain.txt", "a lemon is hidden in here");
        r.Folder("Beta");
        r.File("lemon.txt", "yellow"); r.File("notes.md", "nothing here"); r.File("photo.png", "not really a picture"); r.File("tune.mp3", "not really music");
    }
    const string All = "Alpha,Beta,lemon.txt,notes.md,photo.png,tune.mp3";

    static FilesRun Start(string name, string theme = "dark")
    {
        var r = new FilesRun("find-" + name, theme, Tree);
        r.Sees(All, "the test's folder");
        return r;
    }
    static string Box(FilesRun r) => r.El("files-search").AsTextBox().Text;
    static void Search(FilesRun r, string q) { r.Key(VirtualKeyShort.KEY_F, Ctrl); r.El("files-search").AsTextBox().Text = q; }
    /// The names found, in any order; a result's name is followed by the folder it is in.
    static void Finds(FilesRun r, string why, params string[] names) =>
        r.Until(() => r.Rows().Values.Select(e => FilesRun.NameOf(e).Split(", ")[0]).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(names.OrderBy(x => x, StringComparer.Ordinal)),
            $"{why}: wanted [{string.Join(",", names)}]", 10000);

    [TestMethod]
    public void Typing_finds_names_in_the_subfolders_and_Esc_brings_the_folder_back()
    {
        using var r = Start("name");
        r.ClickRow("notes.md");
        Search(r, "lemon");
        Finds(r, "typing with no Enter", "lemon.txt", "lemon cake.txt");
        r.Until(() => r.Text("files-banner").StartsWith("2 results for \"lemon\""), "the strip does not count: " + r.Text("files-banner"));
        r.Shot2("dark-search");
        r.Key(VirtualKeyShort.DOWN);
        r.Until(() => r.Rows().Values.Count(FilesRun.IsPicked) == 1, "Down in the box did not choose the first result");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Sees(All, "the folder after Esc", 8000);
        Assert.AreEqual("", Box(r), "Esc left the words in the box");
        Assert.IsNull(r.Try("files-search-in"), "the search strip stayed");

        Search(r, "*.md");
        Finds(r, "a wildcard", "notes.md");
        r.Click("files-search-clear");
        r.Sees(All, "the folder after the clear button", 8000);

        Search(r, "lemon");
        Finds(r, "a third search", "lemon.txt", "lemon cake.txt");
        Mouse.Click(r.Mid(r.Rows().Values.Single(e => FilesRun.NameOf(e).StartsWith("lemon cake.txt"))));
        r.Until(() => r.Rows().Values.Count(FilesRun.IsPicked) == 1, "the result was not chosen");
        r.Key(VirtualKeyShort.ESCAPE);                                       // one press, though a result is chosen
        r.Sees(All, "the folder after Esc with a result chosen", 8000);
    }

    [TestMethod]
    public void A_result_that_is_deleted_leaves_the_results()
    {
        using var r = Start("gone");
        Search(r, "lemon");
        Finds(r, "the search", "lemon.txt", "lemon cake.txt");
        Mouse.Click(r.Mid(r.Rows().Values.Single(e => FilesRun.NameOf(e).StartsWith("lemon cake.txt"))));
        r.Until(() => r.Rows().Values.Count(FilesRun.IsPicked) == 1, "the result was not chosen");
        r.Key(VirtualKeyShort.DELETE);
        Finds(r, "after deleting one", "lemon.txt");
        Assert.IsFalse(File.Exists(r.In("Alpha/lemon cake.txt")), "it left the results but not the disk");
    }

    [TestMethod]
    public void Nothing_found_says_so_and_offers_to_look_inside_the_files()
    {
        using var r = Start("inside", "light");
        Search(r, "hidden in");
        r.Until(() => r.State().StartsWith("No results"), "no words for an empty search: " + r.State(), 10000);
        r.Shot2("light-search-none");
        r.Click("files-state-contents");
        Finds(r, "searching inside the files", "plain.txt");
        r.Until(() => r.Try("files-search-note") != null, "nothing says which files are read inside");
        r.Shot2("light-search-contents");
        r.Click("files-search-names");
        r.Until(() => r.State().StartsWith("No results"), "back to names only still finds it: " + r.Names(), 10000);
        r.Click("files-state-end");
        r.Sees(All, "the folder after Clear the search", 8000);
    }

    /// Esc leaves the inner list first, then the menu.
    static void OutOfKinds(FilesRun r)
    {
        r.Key(VirtualKeyShort.ESCAPE);
        var clear = r.El("files-menu-clear-filters");
        Assert.IsTrue(clear.IsEnabled, "back in the menu, Clear filters does not know a filter is on");
        r.Key(VirtualKeyShort.ESCAPE);
        r.Until(() => r.Try("files-menu") == null, "Esc did not close the menu");
    }

    [TestMethod]
    public void A_filter_shows_only_those_kinds_until_it_is_cleared()
    {
        using var r = Start("filter");
        r.Click("files-filter");
        r.Click("files-menu-kind");
        r.Click("files-menu-pictures");
        r.Sees("photo.png", "only pictures");
        r.Click("files-menu-music");                                         // the menu is still up for a second kind
        r.Sees("photo.png,tune.mp3", "pictures and music");
        OutOfKinds(r);
        Assert.IsTrue(FilesRun.NameOf(r.Try("files-filter-chip")).Contains("Pictures, Music"), "the chip does not name the filter: " + FilesRun.NameOf(r.Try("files-filter-chip")));
        r.Shot2("dark-filter");
        r.Click("files-filter-chip");
        r.Sees(All, "the folder with the filter cleared");

        r.Click("files-filter");
        r.Click("files-menu-kind");
        r.Click("files-menu-videos");
        r.El("files-filter-chip");                                           // the click has landed before Esc is sent
        OutOfKinds(r);
        r.Until(() => r.State().Length > 0, "a filter nothing passes shows an empty list and no words");
        r.Click("files-state-clear");
        r.Sees(All, "the folder after Clear on the empty page");
    }

    /// Two tabs whose empty pages say the same words: the button must be the shown tab's own.
    [TestMethod]
    public void Clear_filters_on_the_empty_page_clears_the_tab_on_show()
    {
        using var r = Start("filter-tabs");
        void Videos()
        {
            r.Click("files-filter"); r.Click("files-menu-kind"); r.Click("files-menu-videos");
            r.El("files-filter-chip");
            OutOfKinds(r);
            r.Until(() => r.State() == "Nothing matches the filter", "the filter leaves an empty page");
        }
        Videos();
        r.Key(VirtualKeyShort.KEY_T, VirtualKeyShort.CONTROL);
        r.El("files-tab-1");
        r.Go(r.In());
        r.Sees(All, "the same folder in a second tab");
        Videos();
        r.Key(VirtualKeyShort.TAB, VirtualKeyShort.CONTROL);
        r.Until(() => FilesRun.IsPicked(r.El("files-tab-0")), "Ctrl+Tab goes to the first tab");
        r.Click("files-state-clear");
        r.Sees(All, "the first tab's own filter is cleared");
        r.Click("files-tab-1");
        r.Until(() => r.State() == "Nothing matches the filter", "the second tab keeps its filter");
    }
}
