using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// lane flake-explain (step 1): a control the test cannot find must say what WAS there. One deliberate miss, kept in the
/// test: Find for an id the bar never has. Its failure message must name the AutomationIds actually on the bar (so a
/// closed dropdown or a missing row shows) and carry the app's last 40 log lines (so the reason, e.g. "menu closed (…)",
/// is in the trx even when the run's logs are not kept).
/// </summary>
public partial class TopBarSurfaceTests
{
    [TestMethod]
    public void A_control_that_is_not_found_names_the_ids_on_the_bar_and_the_app_log_tail()
    {
        using var app = Launch("topbar-findmiss");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "PRECONDITION: the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        Assert.IsNotNull(Find(win, "topbar.stat.ping"), "PRECONDITION: the PING cell is on the bar");

        string message = "";
        try { Find(win, "topbar.no-such-control"); }
        catch (AssertFailedException e) { message = e.Message; }
        Console.WriteLine("FIND-MISS message:\n" + message);
        Assert.AreNotEqual("", message, "a Find for an id the bar never has did not fail");
        Assert.IsTrue(message.Contains("no topbar.no-such-control on the top bar", StringComparison.Ordinal), "the miss does not name the id it looked for: " + message);
        Assert.IsTrue(message.Contains("AutomationIds on the bar now", StringComparison.Ordinal) && message.Contains("topbar.stat.ping", StringComparison.Ordinal),
            "the miss does not name the AutomationIds on the bar: " + message);
        Assert.IsTrue(message.Contains("App log (last 40 lines)", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(message, @"\n\d\d:\d\d:\d\d\.\d{3} "),
            "the miss does not carry the app's log tail: " + message);
    }
}
