using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Bluetooth &amp; devices > Printers &amp; scanners. Every printer and document is made up.
public class PrintersPageTests
{
    const string List = "devices.printers.list", Queue = "devices.printers.queue", Add = "devices.printers.add", Go = "devices.printers.addGo";
    static readonly string Local = NetworkParts.Key("Example printer"), Shared = NetworkParts.Key(@"\\example\shared");

    static FakeRoad Pc()
    {
        var (own, manage, jobs, gone) = ("Example printer", false, true, new HashSet<string>());
        return new FakeRoad().Answer("printers.list", _ => new JsonObject
        {
            ["ok"] = true, ["letWindowsManage"] = manage,
            ["printers"] = new JsonArray(new[] { ("Example printer", "local", "PORT1", 1), (@"\\example\shared", "connection", "", 0) }.Where(p => !gone.Contains(p.Item1)).Select(p => (JsonNode)new JsonObject
            {
                ["printer"] = p.Item1, ["kind"] = p.Item2, ["port"] = p.Item3, ["jobs"] = p.Item4, ["statusText"] = "Ready", ["network"] = false, ["isDefault"] = own == p.Item1,
            }).ToArray()),
            ["scanners"] = new JsonArray(new JsonObject { ["scanner"] = "wia1", ["name"] = "Example scanner", ["enabled"] = false, ["isDefault"] = true }),
        }.ToJsonString())
        .Answer("printers.queue", a => new JsonObject
        {
            ["ok"] = true, ["printer"] = a!["printer"]!.ToString(),
            ["jobs"] = jobs && a["printer"]!.ToString() == "Example printer" ? new JsonArray(new JsonObject { ["job"] = 7, ["document"] = "Example.pdf", ["owner"] = "someone", ["pages"] = 2, ["submitted"] = "10:15", ["statusText"] = "Printing" }) : new JsonArray(),
        }.ToJsonString())
        .Answer("printers.cancelJob", _ => { jobs = false; return """{"ok":true}"""; })
        .Answer("printers.manage", a => { manage = a!["on"]!.GetValue<bool>(); return $$"""{"ok":true,"on":{{(manage ? "true" : "false")}} }"""; })
        .Answer("printers.setDefault", a => { own = a!["printer"]!.ToString(); return """{"ok":true}"""; })
        .Answer("printers.remove", a =>
        {
            var p = a!["printer"]!.ToString();
            if (p == "Example printer") return """{"ok":false,"needsAdmin":true,"error":"needs administrator","elevate":{"action":"printers.removeLocal","args":{"printer":"Example printer"} } }""";
            gone.Add(p); return """{"ok":true}""";
        })
        .Answer("printers.removeLocal", a => { gone.Add(a!["printer"]!.ToString()); return """{"ok":true}"""; })
        .Answer("printers.addNetwork", a => a!["dryRun"] != null ? """{"ok":true,"dryRun":true,"route":"tcp","drivers":["Example driver","Generic text"],"reason":"needs a driver"}"""
            : a["path"] != null ? """{"ok":true}"""
            : new JsonObject { ["ok"] = false, ["needsAdmin"] = true, ["elevate"] = new JsonObject { ["action"] = "printers.addTcp", ["args"] = new JsonObject { ["address"] = a["address"]!.ToString(), ["name"] = a["name"]?.ToString() ?? "Example driver", ["driver"] = a["driver"]!.ToString() } } }.ToJsonString())
        .Answer("printers.addTcp", """{"ok":true}""");
    }
    static PageTest Open(FakeRoad road) => PageTest.Open("devices", PrintersPage.Page, road);
    static string Sent(FakeRoad road, string name) => road.Last(name)!.Split(' ', 2)[1];
    static JsonNode Args(FakeRoad road, string name) => JsonNode.Parse(Sent(road, name))!;

    [Fact]
    public void Printers_and_scanners_are_listed()
    {
        using var t = Open(Pc());
        Assert.Equal(["Ready · Local · 1 in the queue · PORT1", "Ready · Shared from another PC"], t[List].Items.Select(i => i.Item.Help));
        Assert.Equal(["Default", null], t[List].Items.Select(i => i.Item.Value));
        Assert.Equal((Local, Shared), (t[List].Items[0].Item.Key, t[List].Items[1].Item.Key));
        Assert.Equal(["Open queue", "Remove"], t[List].Items[0].Actions.Select(a => a.Text));
        Assert.Equal(["Set as default", "Open queue", "Remove"], t[List].Items[1].Actions.Select(a => a.Text));
        Assert.Equal(("Example scanner", "Disabled · Default"), (t["devices.printers.scanners"].Items[0].Item.Label, t["devices.printers.scanners"].Items[0].Item.Help));
        Assert.Equal(("no printer yet", "Choose \"Open queue\" on a printer"), (t["devices.printers.queueOf"].Value.ToString(), t[Queue].Info));
        Assert.Equal((0, 0), (t.Road.Count("printers.queue"), t.Road.Count("printers.addNetwork")));
    }

    [Fact]
    public void None_and_an_unreadable_list_each_say_so()
    {
        using var none = Open(Pc().Answer("printers.list", """{"ok":true,"printers":[],"scanners":[],"scannersReason":"The scanner service is stopped","letWindowsManageReason":"set by your organisation"}"""));
        Assert.Equal(("No printers", "No scanners", "The scanner service is stopped"), (none[List].Empty, none["devices.printers.scanners"].Empty, none["devices.printers.scanners"].Info));
        Assert.Equal("set by your organisation", none["devices.printers.manage"].Reason);
        using var bad = Open(Pc().Answer("printers.list", """{"ok":false,"error":"the spooler is stopped"}"""));
        Assert.Contains("could not be read", bad[List].Reason);
        Assert.Contains("the spooler is stopped", bad[List].Reason);
    }

    [Fact]
    public void The_default_printer_is_chosen_by_hand_or_by_windows()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Press(List, "default", Shared);
        Assert.Equal(@"\\example\shared", Args(road, "printers.setDefault")["printer"]!.ToString());
        Assert.Equal([null, "Default"], t[List].Items.Select(i => i.Item.Value));
        t.Page.Change("devices.printers.manage", true);
        Assert.Equal("""{"on":true}""", Sent(road, "printers.manage"));
        Assert.Equal((true, "While this is on, Windows can move the default back when you print elsewhere"), (t["devices.printers.manage"].Value.On, t["devices.printers.manage"].Info));
        road.Answer("printers.setDefault", """{"ok":false,"error":"Windows refused"}""").Answer("printers.manage", """{"ok":false,"error":"not now"}""");
        t.Page.Press(List, "default", Local);
        Assert.Contains("Windows refused", t.ItemOf(List, Local).Reason);
        t.Page.Change("devices.printers.manage", false);
        Assert.True(t["devices.printers.manage"].Value.On);
        Assert.Contains("not now", t["devices.printers.manage"].Reason);
    }

    [Fact]
    public void A_queue_is_opened_kept_fresh_and_a_job_is_cancelled()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Press(List, "queue", Local);
        Assert.Equal("""{"printer":"Example printer"}""", Sent(road, "printers.queue"));
        Assert.Equal("Example printer", t["devices.printers.queueOf"].Value.ToString());
        var job = t[Queue].Items.Single();
        Assert.Equal(("Example.pdf", "Printing · someone · 2 pages · 10:15"), (job.Item.Label, job.Item.Help));
        int n = road.Count("printers.queue");
        t.AdvanceMs(5000);
        Assert.Equal(n + 1, road.Count("printers.queue"));
        t.Page.Press(Queue, "cancel", job.Item.Key);
        Assert.Equal("""{"printer":"Example printer","job":7}""", Sent(road, "printers.cancelJob"));
        Assert.Equal((0, "Nothing is printing"), (t[Queue].Items.Count, t[Queue].Info));
        t.Page.Press(List, "queue", Shared);
        Assert.Equal(@"\\example\shared", t["devices.printers.queueOf"].Value.ToString());
        road.Answer("printers.queue", """{"ok":false,"error":"the printer is offline"}""");
        t.AdvanceMs(5000);
        Assert.Equal("The queue could not be read: the printer is offline", t[Queue].Reason);
    }

    [Fact]
    public void A_job_that_will_not_go_says_why()
    {
        var road = Pc().Answer("printers.cancelJob", """{"ok":false,"error":"access denied"}""");
        using var t = Open(road);
        t.Page.Press(List, "queue", Local);
        t.Page.Press(Queue, "cancel", t[Queue].Items[0].Item.Key);
        Assert.Contains("access denied", t[Queue].Items[0].Reason);
    }

    [Fact]
    public void Remove_needs_a_second_press_and_asks_windows_only_for_a_printer_of_this_pc()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Press(List, "remove", Shared);
        Assert.Equal(0, road.Count("printers.remove"));
        Assert.Equal("Remove this printer?", t.ItemOf(List, Shared).Reason);
        t.Page.Press(List, "remove", Shared);
        Assert.Equal((1, 0), (road.Count("printers.remove"), road.Count("printers.removeLocal")));
        Assert.Equal(["Example printer"], t[List].Items.Select(i => i.Item.Label));
        t.Page.Press(List, "remove", Local);
        Assert.Contains("Windows will ask for administrator permission to remove this printer from this PC.", t.ItemOf(List, Local).Reason);
        t.Page.Press(List, "remove", Local);
        Assert.Equal((1, """{"printer":"Example printer"}"""), (road.Count("printers.removeLocal"), Sent(road, "printers.removeLocal")));
        Assert.Equal("No printers", t[List].Empty);
    }

    [Fact]
    public void A_test_run_never_asks_for_an_administrator()
    {
        var road = Pc(); road.Test = true;
        using var t = Open(road);
        t.Page.Press(List, "remove", Local); t.Page.Press(List, "remove", Local);
        Assert.Equal((1, 0), (road.Count("printers.remove"), road.Count("printers.removeLocal")));
    }

    [Fact]
    public void A_shared_printer_is_added_for_the_account()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Change(Add, @"\\example\other");
        Assert.False(t.Has("devices.printers.addDriver") || t.Has("devices.printers.addName"));
        Assert.Equal(("Add it for your account", "Add printer"), (t[Go].Label, t[Go].Text));
        t.Page.Press(Go);
        Assert.Equal((1, @"{""path"":""\\\\example\\other""}"), (road.Count("printers.addNetwork"), Sent(road, "printers.addNetwork")));
        Assert.Equal("", t[Add].Value.ToString());
        road.Answer("printers.addNetwork", """{"ok":false,"error":"there is no such printer"}""");
        t.Page.Change(Add, @"\\example\none");
        t.Page.Press(Go);
        Assert.Contains("there is no such printer", t[Go].Reason);
        Assert.Equal(@"\\example\none", t[Add].Value.ToString());
    }

    [Fact]
    public void A_printer_by_its_address_asks_for_a_driver_and_one_permission()
    {
        var road = Pc();
        using var t = Open(road);
        t.Page.Change(Add, "192.0.2.40");
        Assert.Equal("""{"address":"192.0.2.40","dryRun":true}""", Sent(road, "printers.addNetwork"));
        Assert.Equal(["Example driver", "Generic text"], t["devices.printers.addDriver"].Options.Select(o => o.Label));
        Assert.Equal("Add it to this PC", t[Go].Label);
        t.Page.Change("devices.printers.addDriver", "Generic text");
        t.Page.Change("devices.printers.addName", "Example name");
        t.Page.Press(Go);
        Assert.Equal("""{"address":"192.0.2.40","driver":"Generic text","name":"Example name"}""", Sent(road, "printers.addNetwork"));
        Assert.Equal((1, """{"address":"192.0.2.40","name":"Example name","driver":"Generic text"}"""), (road.Count("printers.addTcp"), Sent(road, "printers.addTcp")));
        Assert.Equal("", t[Add].Value.ToString());
        Assert.False(t.Has("devices.printers.addDriver"));
    }

    [Fact]
    public void An_address_windows_will_not_take_says_why()
    {
        using var t = Open(Pc().Answer("printers.addNetwork", """{"ok":false,"error":"that is not an address"}"""));
        t.Page.Change(Add, "not an address");
        Assert.Equal("Windows did not take this address: that is not an address", t["devices.printers.addDriver"].Reason);
    }

    [Fact]
    public void Opening_a_queue_goes_to_it()
    {
        using var t = Open(Pc());
        t.Page.Press(List, "queue", Local);
        Assert.Equal([new Place("devices", "printers", Queue)], t.Went);
        t.Page.Press(List, "default", Shared);   // only the queue is somewhere else on the page
        Assert.Single(t.Went);
    }

    [Fact]
    public void The_printers_page_waits_part_by_part_and_says_what_failed()
    {
        var road = Pc();
        var late = road.Hold("printers.list");
        using var t = Open(road);
        Assert.Contains("Reading the printers…", Said(t[List]));
        Assert.Contains("Reading the scanners…", Said(t["devices.printers.scanners"]));
        Assert.True(t["devices.printers.manage"].Disabled || t["devices.printers.manage"].Waiting);
        late.Reply("""{"ok":false,"error":"the spooler is stopped"}""");
        Assert.True(t["devices.printers.manage"].Disabled);
        Assert.Equal("The printers could not be read: the spooler is stopped", t["devices.printers.manage"].Reason);
        Assert.Equal("The scanners could not be read: the spooler is stopped", t["devices.printers.scanners"].Reason);
    }

    [Fact]
    public void Windows_choosing_the_default_is_explained_only_while_it_is_on_and_a_half_saved_change_is_told()
    {
        const string manage = "devices.printers.manage";
        using var t = Open(Pc().Answer("printers.manage", """{"ok":false,"error":"saved, but the WM_SETTINGCHANGE broadcast failed"}"""));
        Assert.Equal((false, null), (t[manage].Value.On, t[manage].Info));
        t.Page.Change(manage, true);
        Assert.False(t[manage].Value.On);
        Assert.Contains("saved, but", t[manage].Reason);
    }

    [Fact]
    public void A_printer_says_where_it_is_and_what_is_wrong_with_it()
    {
        using var t = Open(Pc().Answer("printers.list", """
            {"ok":true,"scanners":[],"printers":[
             {"printer":"Example network printer","kind":"local","network":true,"jobs":0,"port":"","statusText":"Paper jam","isDefault":false,"reason":"the driver is missing"},
             {"printer":"Example office printer","kind":"local","network":false,"jobs":3,"port":"PORT2","statusText":"Paused","isDefault":true}]}
            """));
        Assert.Equal(["Paper jam · Network", "Paused · Local · 3 in the queue · PORT2"], t[List].Items.Select(i => i.Item.Help));   // an empty queue is not counted out
        Assert.Contains("the driver is missing", t[List].Items[0].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(t[List].Items[1].Reason);
    }

    [Fact]
    public void A_queue_waits_and_a_job_without_a_name_owner_or_pages_is_still_a_job()
    {
        var road = Pc();
        var late = road.Hold("printers.queue");
        using var t = Open(road);
        t.Page.Press(List, "queue", Local);
        Assert.Equal("Reading…", t[Queue].Info);
        late.Reply("""{"ok":true,"printer":"Example printer","jobs":[{"job":3,"document":"","owner":"","pages":0,"submitted":"","statusText":"Waiting","reason":"the printer is out of paper"}]}""");
        Assert.Equal(("Untitled", "Waiting"), (t[Queue].Items[0].Item.Label, t[Queue].Items[0].Item.Help));
        Assert.Contains("the printer is out of paper", t[Queue].Items[0].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_job_of_somebody_else_stays_with_the_reason_and_the_queue_is_read_again()
    {
        const string why = "only the job's owner or an administrator can cancel it";
        var road = Pc().Answer("printers.cancelJob", new JsonObject { ["ok"] = false, ["error"] = why }.ToJsonString());
        using var t = Open(road);
        t.Page.Press(List, "queue", Local);
        int n = road.Count("printers.queue");
        t.Page.Press(Queue, "cancel", t[Queue].Items[0].Item.Key);
        Assert.Contains(why, t[Queue].Items[0].Reason, StringComparison.OrdinalIgnoreCase);
        n = Math.Max(n, road.Count("printers.queue"));
        road.Answer("printers.cancelJob", """{"ok":true}""");
        t.Page.Press(Queue, "cancel", t[Queue].Items[0].Item.Key);
        Assert.Equal(n + 1, road.Count("printers.queue"));
    }

    [Theory]
    [InlineData("the default read back as a different printer")]
    [InlineData("Windows refused")]
    public void A_default_that_did_not_take_is_told_on_the_printer(string why)
    {
        var road = Pc().Answer("printers.setDefault", new JsonObject { ["ok"] = false, ["error"] = why }.ToJsonString());
        using var t = Open(road);
        t.Page.Press(List, "default", Shared);
        Assert.Contains(why, t.ItemOf(List, Shared).Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(t.ItemOf(List, Local).Reason);
        Assert.Equal(["Default", null], t[List].Items.Select(i => i.Item.Value));
    }

    [Theory]
    [InlineData("""{"ok":true,"already":true}""", null)]
    [InlineData("""{"ok":false,"error":"that printer could not be reached: check the name, and that the other PC is on"}""", "that printer could not be reached: check the name, and that the other PC is on")]
    public void A_shared_printer_that_is_here_already_is_fine_and_one_out_of_reach_says_why(string answer, string? says)
    {
        using var t = Open(Pc().Answer("printers.addNetwork", answer));
        t.Page.Change(Add, @"\\example\other");
        t.Page.Press(Go);
        if (says == null) Assert.Equal(("", null), (t[Add].Value.ToString(), t[Go].Reason));
        else { Assert.Equal(says, t[Go].Reason, ignoreCase: true); Assert.Equal(@"\\example\other", t[Add].Value.ToString()); }
    }

    [Fact]
    public void A_test_run_leaves_the_printers_as_they_are_and_says_so()
    {
        const string manage = "devices.printers.manage", dry = """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}""";
        var road = Pc().Answer("printers.manage", dry).Answer("printers.setDefault", dry); road.Test = true;
        using var t = Open(road);
        t.Page.Change(manage, true);
        Assert.False(t[manage].Value.On);
        Assert.Contains("nothing changed", t[manage].Reason + "|" + t[manage].Info);
        t.Page.Press(List, "default", Shared);
        Assert.Equal(["Default", null], t[List].Items.Select(i => i.Item.Value));
        Assert.Contains("nothing changed", t.ItemOf(List, Shared).Reason + "|" + t.ItemOf(List, Shared).Info);
    }

    /// All a row says, wherever it says it.
    static string Said(RowView r) => string.Join("|", r.Help, r.Info, r.Reason, r.Empty, r.Value);
}
