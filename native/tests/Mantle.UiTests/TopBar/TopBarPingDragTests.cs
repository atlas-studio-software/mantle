using System.IO;
using System.Linq;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// The ping test's Save row picked by a real press-drag-release (TopBarSurface.PingTest.cs PtButton's DragPick): a name
/// typed into the box is kept by the panel while the dropdown is closed, the reopened box is drawn from that copy, and a
/// press on PING, a drag onto Save and the release save exactly that name to the test profile's ping-tests.json. The drag
/// path does not read the box itself: the drag is armed only by the press that opens the menu, so the box it could read
/// is the one just drawn from the panel's copy (the WDE's review of 965415d9).
/// </summary>
public partial class TopBarSurfaceTests
{
    [TestMethod]
    public void Ping_test_Save_picked_by_press_drag_release_saves_the_typed_name()
    {
        using var app = Launch("topbar-pingdrag");
        using var keep = new KeepLog(app, "topbar-pingdrag");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);

        // one finished made-up run, so the history holds a test to save
        Invoke(win, "topbar.stat.ping");
        Host.LogContains(() => app.Log, "topbar: stat pressed: ping (open; 7 rows)", "the PING dropdown did not open", 4000);
        Invoke(win, "topbar.pt.pt-start");
        Host.LogContains(() => app.Log, "topbar: ping test: the made-up run ended (done)", "the made-up run never finished", 6000);
        Invoke(win, "topbar.pt.tab.history");
        Assert.IsTrue(Host.Until(() => win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.pt.tab.history"))?.Name == "History · 1", 3000), "the History tab does not count 1 test");
        var rows = Host.Until(() => win.FindAllDescendants().Where(e => Aid(e).StartsWith("topbar.pt.h.", StringComparison.Ordinal)).ToArray() is { Length: 1 } a ? a : null, 3000);
        Assert.IsNotNull(rows, "the history does not list the run");
        rows![0].AsButton().Invoke();

        // Save… and a typed name, then the dropdown closed: the panel keeps the name box and its copy of the name
        Invoke(win, "topbar.pt.pt-save");
        Find(win, "topbar.pt.name").AsTextBox().Text = "dragged";
        System.Threading.Thread.Sleep(300);   // the box's TextChanged (the panel's copy) comes after the text is drawn; the reopened box below shows it landed
        Invoke(win, "topbar.stat.ping");
        Host.LogContains(() => app.Log, "topbar: stat pressed: ping (closed; refocus)", "a second press on PING did not close it", 4000);

        // a real press on PING (and hold): it opens the dropdown and arms the drag; the box is drawn from the panel's copy
        var ping = Mid(Find(win, "topbar.stat.ping"));
        _at = (ping.X, ping.Y + 40);
        MoveTo(ping.X, ping.Y);
        int opens = Count(app.Log, "topbar: stat pressed: ping (open; ");
        Mouse(0x0002);
        Assert.IsTrue(Host.Until(() => Count(app.Log, "topbar: stat pressed: ping (open; ") > opens, 4000), "a press on PING did not open it");
        Host.LogContains(() => app.Log, "topbar: drag armed: topbar.stat.ping (focus ", "the press on PING did not arm the drag", 4000);
        string seen = "";
        Assert.IsTrue(Host.Until(() => (seen = win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.pt.name"))?.AsTextBox().Text ?? "") == "dragged", 3000),
            $"the reopened name box shows \"{seen}\", not the typed name");

        // drag onto Save and let go there: the drag pick commits the typed name
        var save = Mid(Find(win, "topbar.pt.pt-commit"));
        MoveTo(save.X, save.Y);
        System.Threading.Thread.Sleep(150);
        Mouse(0x0004);
        Host.LogContains(() => app.Log, "topbar: drag pick: released on a row", "the release on Save was not a drag pick", 4000);
        Host.LogContains(() => app.Log, "topbar: ping test row: pt-commit", "the release on Save did not pick it", 4000);
        Host.LogContains(() => app.Log, "topbar: ping test: topbar.pingTests save (answered)", "the drag pick never asked to save", 4000);
        string file = Host.Until(() => Directory.GetFiles(app.Ud, "ping-tests.json", SearchOption.AllDirectories).SingleOrDefault(), 3000) ?? "";
        Assert.IsTrue(file.Length > 0, "no ping-tests.json in the test profile " + app.Ud);
        Assert.IsTrue(Host.Until(() => File.ReadAllText(file).Contains("\"name\": \"dragged\""), 3000), "the name saved by a drag pick never reached ping-tests.json");
        Assert.IsFalse(app.Log.Contains("a name needs 1 to 60 characters"), "the drag pick sent an empty name");
        Assert.IsFalse(app.Proc.HasExited, "the app exited during the drag pick");
    }
}
