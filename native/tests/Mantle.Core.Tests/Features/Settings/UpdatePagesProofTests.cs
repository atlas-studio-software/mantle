using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>What Electron's update rows promise beside their values: every error in words, sizes, loading, test runs and how long a page waits.</summary>
public partial class UpdatePagesTests
{
    const string Dry = """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}""";
    const string InstallWhy = "Read only here: Windows Update downloads and installs these by itself outside your active hours; Mantle lists them and never installs or removes an update";
    static string Said(PageTest t, string id) => t[id].Reason + " " + t[id].Info;
    static RowDef[] Defs(PageDef page) => page.Groups.SelectMany(g => g.Rows).ToArray();
    static JsonNode Listed(string kind, string? title, long size) => new JsonObject { ["ok"] = true, ["optional"] = new JsonArray(), ["pending"] = new JsonArray(new JsonObject { ["title"] = title, ["kb"] = new JsonArray(), ["kind"] = kind, ["size"] = size, ["uid"] = "u" }) };

    [Theory]   // Electron's own table (lib/features/_settings-sections/update.js WHY)
    [InlineData("0x80070005", "Windows did not allow it: it needs administrator rights")]
    [InlineData("0x80070070", "There was not enough free space on the disk. Free some space; Windows tries again by itself")]
    [InlineData("0x80070643", "The installer stopped with an error. Windows usually tries it again by itself")]
    [InlineData("0x800F0922", "Windows could not finish it: the system reserved partition may be too small, or the network dropped")]
    [InlineData("0x800F081F", "Windows could not find files it needed to install it")]
    [InlineData("0x800F0906", "Windows could not download files it needed to install it")]
    [InlineData("0x80073712", "Some Windows system files are damaged, so it could not be installed")]
    [InlineData("0x80070002", "Windows could not find files it needed to install it")]
    [InlineData("0x80070422", "The Windows Update service is turned off")]
    [InlineData("0x800705B4", "It took too long and Windows stopped it. Windows tries again by itself")]
    [InlineData("0x8024200D", "The download did not finish. Windows tries again by itself")]
    [InlineData("0x80246008", "The download did not finish. Windows tries again by itself")]
    [InlineData("0x80242016", "It did not finish after the restart. Windows tries again by itself")]
    [InlineData("0x80240017", "It does not apply to this PC")]
    [InlineData("0x8024000B", "It was cancelled before it finished")]
    [InlineData("0x8024402C", "Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    [InlineData("0x8024401C", "Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    [InlineData("0x80072EE2", "Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    [InlineData("0x80072EFD", "Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    [InlineData("0x80072F8F", "Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    [InlineData("0x80244022", "Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    public void Each_error_code_is_the_same_sentence_after_a_check_and_in_the_history(string code, string says)
    {
        var (t, _) = Open(UpdatePage.Page, s => s["check"] = new JsonObject { ["running"] = false, ["finished"] = Now, ["code"] = code, ["error"] = "HRESULT " + code }); using var _ = t;
        Assert.Equal("The last check did not finish: " + says, t[M + "status"].Reason);
        Assert.DoesNotContain("0x", Said(t, M + "status"));
        var past = new JsonObject { ["ok"] = true, ["total"] = 1, ["items"] = new JsonArray(new JsonObject { ["title"] = "Made-up Update", ["date"] = Noon(3), ["op"] = "install", ["result"] = "Failed", ["ok"] = false, ["code"] = code }) };
        using var h = PageTest.Open("update", UpdateHistoryPage.Page, new FakeRoad().Answer("update.history", past.ToJsonString()));
        Assert.Equal(says, h["update.history.list"].Items.Single().Item.Reason);
    }

    [Theory]
    [InlineData("0x80240009", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x80240016", "Windows Update is installing, or waiting for a restart to finish installing, so it did not check now. Try again later")]
    [InlineData("0x8024001B", "Windows Update is updating itself, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024001E", "Windows Update was stopping (Windows may be restarting or shutting down), so it did not check. Try again in a minute")]
    [InlineData("0x80248000", "Windows Update was stopping (Windows may be restarting or shutting down), so it did not check. Try again in a minute")]
    [InlineData("0x80248001", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024800C", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024800F", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024A000", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8001010A", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x80010001", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    public void Each_way_windows_update_is_busy_is_said_and_offers_another_try(string code, string says)
    {
        var (t, _) = Open(UpdatePage.Page, s => s["check"] = new JsonObject { ["running"] = false, ["finished"] = Now, ["code"] = code }); using var _ = t;
        Assert.Equal(("Windows Update is busy", says), (t[M + "status"].Value.Text, t[M + "status"].Reason));
        Assert.Equal(("Try again", "Asks Windows Update again; it said it was busy last time", false), (t[M + "check"].Text, t[M + "check"].Help, t[M + "check"].Disabled));
    }

    [Fact]
    public void One_update_is_counted_as_one_and_an_old_check_by_its_date()
    {
        double old = Now - 3 * 864e5;
        var pc = new Pc { List = Listed("security", "Made-up Update", 5000000) };
        pc.Status["check"] = new JsonObject { ["running"] = false, ["finished"] = old, ["found"] = 1 };
        pc.Road.Answer("update.status", _ => pc.Status.DeepClone()).Answer("update.list", _ => pc.List.DeepClone());
        using var t = PageTest.Open("update", UpdatePage.Page, pc.Road);
        Assert.Equal(("1 update waiting", $"Checked {ShortDate.Of(old)}: 1 found"), (t[M + "status"].Value.Text, t[M + "status"].Info));
    }

    [Theory]
    [InlineData("driver", 1000000000, "Driver", "1.0 GB")]
    [InlineData("security", 999999999, "Security", "1000 MB")]
    [InlineData("definition", 1000000, "Definitions", "1 MB")]
    [InlineData("feature", 999499, "Feature update", "999 KB")]
    [InlineData("anything", 20, "Update", "1 KB")]
    public void Each_kind_of_update_has_its_word_and_its_size_its_unit(string kind, long size, string word, string says)
    {
        var road = new FakeRoad().Answer("update.status", Status().ToJsonString()).Answer("update.list", Listed(kind, "Made-up Update", size).ToJsonString());
        using var t = PageTest.Open("update", UpdatePage.Page, road);
        var item = t[M + "pending"].Items.Single().Item;
        Assert.Equal(("Made-up Update", word, says), (item.Label, item.Value, item.Help));
        Assert.Equal(InstallWhy, t[M + "pendingWhy"].Label);
    }

    [Fact]
    public void Each_list_says_which_reading_it_waits_for()
    {
        var road = new FakeRoad(); var status = road.Hold("update.status"); var list = road.Hold("update.list"); var past = road.Hold("update.history");
        using var t = PageTest.Open("update", UpdatePage.Page, road);
        Assert.Equal((true, true, true, (string?)null), (t[M + "status"].Waiting, t[M + "build"].Waiting, t[M + "pause"].Disabled, t[M + "pause"].Reason));
        Assert.Equal((true, "Reading the updates…"), (t[M + "pending"].Waiting, t[M + "pending"].Empty));
        using var h = PageTest.Open("update", UpdateHistoryPage.Page, road);
        Assert.Equal((true, "Reading the update history…"), (h["update.history.list"].Waiting, h["update.history.list"].Empty));
        using var a = PageTest.Open("update", UpdateAdvancedPage.Page, road);
        Assert.Equal((true, "Reading the optional updates…"), (a[A + "optional"].Waiting, a[A + "optional"].Empty));
        Assert.Equal((true, true), (a[A + "active-start"].Waiting, a[A + "active-start"].Disabled));
        past.Reply("""{"ok":true,"total":0,"items":[]}""");
        Assert.Equal((false, "Windows has no update history yet"), (h["update.history.list"].Waiting, h["update.history.list"].Empty));
    }

    [Fact]
    public void The_optional_updates_say_why_they_are_not_there()
    {
        var road = new FakeRoad().Answer("update.status", Status().ToJsonString()).Answer("update.list", """{"ok":false,"reason":"the agent is turned off"}""");
        using var t = PageTest.Open("update", UpdateAdvancedPage.Page, road);
        Assert.Equal("The optional updates could not be read: the agent is turned off", t[A + "optional"].Reason);
        Assert.Null(t[A + "active-start"].Reason);   // the hours came from the other reading
        Assert.Equal(InstallWhy, t[A + "optionalWhy"].Label);
        road.Answer("update.list", """{"ok":true,"pending":[],"optional":[]}""");
        using var e = PageTest.Open("update", UpdateAdvancedPage.Page, road);
        Assert.Equal((null, "No optional updates right now"), (e[A + "optional"].Reason, e[A + "optional"].Empty));
    }

    [Fact]
    public void A_test_run_of_any_update_control_springs_back_says_so_and_reads_nothing_again()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        Springs(t, pc.Road, M + "pause", "2", "update.pause");
        var (a, adv) = Open(UpdateAdvancedPage.Page); using var _2 = a;
        Springs(a, adv.Road, A + "active-auto", "auto", "update.smartHours");
        Springs(a, adv.Road, A + "active-start", 6, "update.activeHours");
        Springs(a, adv.Road, A + "active-end", 22, "update.activeHours");
    }
    static void Springs(PageTest t, FakeRoad road, string id, Val to, string action)
    {
        road.Answer(action, Dry);
        var was = t[id].Value; int reads = road.Count("update.status"), asked = road.Count(action);
        t.Page.Change(id, to); t.AdvanceMs(2000);
        Assert.Equal((id, was, asked + 1, reads), (id, t[id].Value, road.Count(action), road.Count("update.status")));
        Assert.Contains("Test run, nothing changed", Said(t, id));
        Assert.Null(t[id].Reason);
    }

    [Theory]
    [InlineData(false, M + "pause", "pause or resume Windows Update for this PC")]
    [InlineData(true, A + "active-auto", "change how Windows Update sets the active hours for this PC")]
    [InlineData(true, A + "active-start", "change the active hours Windows Update keeps for this PC")]
    [InlineData(true, A + "active-end", "change the active hours Windows Update keeps for this PC")]
    public void What_the_administrator_is_asked_for_is_said_before_the_click(bool advanced, string id, string asks)
    {
        var (t, _) = Open(advanced ? UpdateAdvancedPage.Page : UpdatePage.Page); using var _ = t;
        Assert.Equal((true, "Windows will ask for administrator permission to " + asks + "."), (t[id].Shield, First(t[id].Info)));
    }

    [Theory]
    [InlineData("latest", "latest", "Get the latest updates as soon as they're available")]
    [InlineData("other-products", "otherProducts", "Receive updates for other Microsoft products")]
    [InlineData("expedite", "expedite", "Get me up to date")]
    [InlineData("metered", "metered", "Download updates over metered connections")]
    [InlineData("restart-notify", "restartNotify", "Notify me when a restart is required to finish updating")]
    public void Each_of_windows_own_switches_shows_its_own_state(string row, string key, string label)
    {
        foreach (bool on in new[] { true, false })
        {
            // the other four are the other way round, so a row that read its neighbour would show
            var (t, _) = Open(UpdateAdvancedPage.Page, s => { foreach (var k in new[] { "latest", "otherProducts", "expedite", "metered", "restartNotify" }) s["flags"]![k] = new JsonObject { ["on"] = k == key == on, ["set"] = k == key == on }; }); using var _ = t;
            var r = t[A + row];
            Assert.Equal((label, on ? "On" : "Off", on ? null : "Not set: Windows' default applies"), (r.Label, r.Value.Text, r.Info));
            Assert.IsType<StatusRow>(r.Def);
        }
        var (w, _) = Open(UpdateAdvancedPage.Page, s => s["flags"]!.AsObject().Remove("why")); using var _2 = w;
        Assert.Equal("Read only here: Windows keeps these", w[A + "optionsWhy"].Label);
    }

    [Theory]
    [InlineData(true, "Dev", "Joined: Dev")]
    [InlineData(true, null, "Joined")]
    [InlineData(false, null, "Not joined")]
    public void The_insider_channel_is_named_when_windows_names_it(bool joined, string? channel, string says)
    {
        var (t, _) = Open(UpdateInsiderPage.Page, s => s["insider"] = new JsonObject { ["joined"] = joined, ["channel"] = channel }); using var _ = t;
        var r = t["update.insider.state"];
        Assert.Equal((says, "Preview builds of Windows before they are released", "Read only here: only Windows' own Settings joins or leaves it"), (r.Value.Text, r.Help, r.Info));
    }

    [Fact]
    public void Only_the_check_page_reads_windows_update_again_by_itself()
    {
        var (a, adv) = Open(UpdateAdvancedPage.Page); using var _ = a;
        var (i, ins) = Open(UpdateInsiderPage.Page); using var _2 = i;
        var (m, main) = Open(UpdatePage.Page); using var _3 = m;
        foreach (var t in new[] { a, i, m }) t.AdvanceMs(300_000);
        Assert.Equal((1, 1, 1), (adv.Road.Count("update.status"), adv.Road.Count("update.list"), ins.Road.Count("update.status")));
        Assert.True(main.Road.Count("update.status") > 4);
    }

    [Fact]
    public void Every_reading_and_the_check_have_the_time_they_had_before()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        t.Page.Press(M + "check");
        Assert.Equal((20000, 90000, 15000), (pc.Road.Waits["update.status"], pc.Road.Waits["update.list"], pc.Road.Waits["update.check"]));
        var road = new FakeRoad().Answer("update.history", Past().ToJsonString());
        using var h = PageTest.Open("update", UpdateHistoryPage.Page, road);
        Assert.Equal(60000, road.Waits["update.history"]);
    }

    [Fact]
    public void A_check_windows_would_not_begin_says_why_and_can_be_tried_again()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        Assert.Equal("Asks Microsoft for new updates now; nothing is downloaded or installed by this", t[M + "check"].Help);
        pc.Road.Answer("update.check", """{"ok":false,"reason":"the agent is turned off"}""");
        t.Page.Press(M + "check"); t.AdvanceMs(300);
        Assert.Equal(("the agent is turned off", "Check for updates", false), (t[M + "check"].Reason, t[M + "check"].Text, t[M + "check"].Disabled));
    }

    [Fact]
    public void A_failed_reading_leaves_no_row_without_its_reason()
    {
        foreach (var page in new[] { UpdatePage.Page, UpdateAdvancedPage.Page, UpdateInsiderPage.Page })
        {
            var road = new FakeRoad().Answer("update.status", """{"ok":false,"reason":"the made-up agent did not answer"}""").Answer("update.list", """{"ok":true,"pending":[],"optional":[]}""");
            using var t = PageTest.Open("update", page, road);
            foreach (var row in Defs(page).Where(r => r.From == "status"))
                Assert.Equal((row.Id, "Windows Update could not be read: the made-up agent did not answer", true), (row.Id, t[row.Id].Reason, t[row.Id].Disabled));
        }
    }

    [Fact]
    public void The_rows_answer_for_windows_own_update_pages()
    {
        var uris = new[] { UpdatePage.Page, UpdateHistoryPage.Page, UpdateAdvancedPage.Page, UpdateInsiderPage.Page }.SelectMany(Defs).SelectMany(r => r.Uris.Select(u => (r.Id, u)));
        Assert.Equal([(M + "check", "ms-settings:windowsupdate"), ("update.history.list", "ms-settings:windowsupdate-history"), (A + "active-hours", "ms-settings:windowsupdate-options"),
            (A + "delivery", "ms-settings:delivery-optimization"), ("update.insider.state", "ms-settings:windowsinsider")], uris);
    }
}
