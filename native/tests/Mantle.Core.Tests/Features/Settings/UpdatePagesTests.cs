using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Windows Update's pages on a made-up PC (Electron: ui/settings/sections/update.test.js).</summary>
public partial class UpdatePagesTests
{
    static JsonNode J(string s) => JsonNode.Parse(s)!;
    static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static double Noon(int day) => new DateTimeOffset(new DateTime(2026, 9, day, 12, 0, 0, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    static string Day(int day) => UpdateKit.Day(Noon(day));
    const string M = "update.main.", A = "update.advanced.";
    /// The kit puts what a change said above the row's own line.
    static string? First(string? info) => info?.Split('\n')[0];
    const string Declined = """{"ok":false,"cancelled":true,"reason":"declined"}""";

    static JsonNode Status() => J("""
        {"ok":true,"build":{"name":"Windows 11 Home","version":"25H2","build":"26200.9550"},"lastCheck":1790000000000,"lastInstall":1789000000000,"wuaWhy":null,"rebootRequired":false,"installing":false,"noAutoUpdate":null,
         "pause":{"paused":false,"since":null,"until":null,"maxDays":35,"locked":null,"admin":true},"hours":{"start":9,"end":2,"set":true,"auto":false,"locked":null,"admin":true},
         "flags":{"latest":{"on":true,"set":true},"otherProducts":{"on":false,"set":true},"expedite":{"on":false,"set":false},"metered":{"on":false,"set":false},"restartNotify":{"on":true,"set":true},"why":"Windows keeps these for its own Settings"},
         "delivery":{"mode":1,"words":"On: PCs on my local network","policy":false,"why":null,"readOnly":"Windows keeps this for the whole PC"},
         "insider":{"joined":false,"channel":null,"why":"only Windows' own Settings joins or leaves it"},"check":{"running":false,"started":null,"finished":null,"found":null,"optional":null,"error":null,"code":null}}
        """);
    static JsonNode Known() => J("""
        {"ok":true,"pending":[{"title":"Made-up Cumulative Update for Windows 11 (KB0000001)","kb":["KB0000001"],"kind":"security","size":812000000,"downloaded":true,"optional":false,"uid":"u1"},
          {"title":"KB0000002","kb":["KB0000002"],"kind":"definition","size":4200,"downloaded":false,"uid":"u2"},{"title":"","kb":[],"kind":"feature","size":3400000000,"uid":"u3"}],
         "optional":[{"title":"Made-up Display Driver","kb":[],"kind":"driver","size":null,"downloaded":false,"optional":true,"uid":"u4"}]}
        """);

    sealed class Pc { public JsonNode Status = UpdatePagesTests.Status(), List = Known(); public FakeRoad Road = new(); }

    static (PageTest T, Pc Pc) Open(PageDef page, Action<JsonNode>? edit = null)
    {
        var pc = new Pc(); edit?.Invoke(pc.Status);
        pc.Road.Answer("update.status", _ => pc.Status.DeepClone()).Answer("update.list", _ => pc.List.DeepClone())
            .Answer("update.check", _ => { pc.Status["check"]!["running"] = true; return J("""{"ok":true}"""); })
            .Answer("update.pause", a =>
            {
                int weeks = a["weeks"]!.GetValue<int>();
                var p = pc.Status["pause"]!;
                p["paused"] = weeks > 0;
                if (weeks == 0) { p["since"] = p["until"] = null; }
                else { p["since"] = a["extend"] != null ? p["since"]!.DeepClone() : Noon(1); p["until"] = p["since"]!.GetValue<double>() + weeks * 7 * 864e5; }
                return J("""{"ok":true}""");
            })
            .Answer("update.smartHours", a => { pc.Status["hours"]!["auto"] = a["on"]!.DeepClone(); return J("""{"ok":true}"""); })
            .Answer("update.activeHours", a => { pc.Status["hours"]!["start"] = a["start"]!.DeepClone(); pc.Status["hours"]!["end"] = a["end"]!.DeepClone(); return J("""{"ok":true}"""); });
        return (PageTest.Open("update", page, pc.Road), pc);
    }

    static JsonNode Paused(int since, int until) => new JsonObject { ["paused"] = true, ["since"] = Noon(since), ["until"] = Noon(until), ["maxDays"] = 35, ["locked"] = null };

    // ---- the headline ----
    [Theory]
    [InlineData("""{"check":{"running":true},"installing":true,"rebootRequired":true}""", "Checking for updates…", Tone.Info)]
    [InlineData("""{"check":{"running":false,"code":"0x80240009"},"installing":true}""", "Windows Update is busy", Tone.Warn)]
    [InlineData("""{"installing":true,"rebootRequired":true}""", "Installing updates…", Tone.Info)]
    [InlineData("""{"rebootRequired":true}""", "Restart required", Tone.Warn)]
    [InlineData("{}", "3 updates waiting", Tone.Warn)]
    public void The_headline_says_the_most_pressing_thing(string over, string says, Tone tone)
    {
        var (t, _) = Open(UpdatePage.Page, s => { foreach (var (k, v) in J(over).AsObject()) s[k] = v?.DeepClone(); }); using var _ = t;
        Assert.Equal((says, tone), (t[M + "status"].Value.Text, t[M + "status"].Tone));
    }

    [Fact]
    public void The_headline_counts_what_waits_or_says_up_to_date()
    {
        var pc = new Pc { List = J("""{"ok":true,"pending":[],"optional":[]}""") };
        pc.Road.Answer("update.status", _ => pc.Status.DeepClone());
        var list = pc.Road.Hold("update.list");
        using var t = PageTest.Open("update", UpdatePage.Page, pc.Road);
        Assert.Equal("Reading…", t[M + "status"].Value.Text);
        list.Reply(pc.List.ToJsonString());
        Assert.Equal(("You're up to date", Tone.Ok, "Windows Update checks and installs by itself outside your active hours"), (t[M + "status"].Value.Text, t[M + "status"].Tone, t[M + "status"].Help));
        Assert.Equal("None: Windows Update knows of nothing this PC still needs", t[M + "pending"].Empty);
    }

    [Fact]
    public void The_headlines_help_follows_an_install_a_pause_and_a_policy()
    {
        var (i, _) = Open(UpdatePage.Page, s => s["installing"] = true); using var _ = i;
        Assert.Equal("Windows Update is installing updates by itself; Mantle never installs or restarts", i[M + "status"].Help);
        var (p, _) = Open(UpdatePage.Page, s => s["pause"] = Paused(1, 15)); using var _2 = p;
        Assert.Equal("Updates are paused until " + Day(15), p[M + "status"].Help);
        var (n, _) = Open(UpdatePage.Page, s => s["noAutoUpdate"] = "a policy on this PC turns automatic updates off"); using var _3 = n;
        Assert.Equal(("a policy on this PC turns automatic updates off", true), (n[M + "status"].Reason, string.IsNullOrEmpty(n[M + "status"].Help)));
    }

    [Theory]
    [InlineData(0, 2, 0, "Checked just now: 2 found")]
    [InlineData(5, 0, 3, "Checked 5 min ago: 0 found, 3 optional")]
    [InlineData(180, 1, 0, "Checked 3 h ago: 1 found")]
    public void A_finished_check_says_when_and_what_it_found(int minutes, int found, int optional, string says)
    {
        var (t, _) = Open(UpdatePage.Page, s => s["check"] = new JsonObject { ["running"] = false, ["finished"] = Now - minutes * 60000d, ["found"] = found, ["optional"] = optional }); using var _ = t;
        Assert.Equal(says, t[M + "status"].Info);
    }

    [Theory]
    [InlineData("0x8024402C", null, "The last check did not finish: Windows could not reach the update service. Check the internet connection; Windows tries again by itself")]
    [InlineData("0x80299999", "Windows Update stopped the check", "The last check did not finish: Windows Update stopped the check")]
    public void A_failed_check_is_said_in_words(string code, string? error, string says)
    {
        var (t, _) = Open(UpdatePage.Page, s => s["check"] = new JsonObject { ["running"] = false, ["finished"] = Now, ["error"] = error, ["code"] = code }); using var _ = t;
        Assert.Equal((says, (string?)null), (t[M + "status"].Reason, t[M + "status"].Info));
        Assert.DoesNotContain("0x", t[M + "status"].Reason);
        Assert.Equal("Check for updates", t[M + "check"].Text);
    }

    [Theory]
    [InlineData("0x80240009", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x80240016", "Windows Update is installing, or waiting for a restart to finish installing, so it did not check now. Try again later")]
    [InlineData("0x8024001B", "Windows Update is updating itself, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024001E", "Windows Update was stopping (Windows may be restarting or shutting down), so it did not check. Try again in a minute")]
    [InlineData("0x80248000", "Windows Update was stopping (Windows may be restarting or shutting down), so it did not check. Try again in a minute")]
    [InlineData("0x80248001", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024800c", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024800F", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8024A000", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x8001010A", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    [InlineData("0x80010001", "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes")]
    public void A_busy_windows_update_offers_to_try_again(string code, string why)
    {
        var (t, pc) = Open(UpdatePage.Page, s => s["check"] = new JsonObject { ["running"] = false, ["finished"] = Now, ["error"] = "refused", ["code"] = code }); using var _ = t;
        Assert.Equal(("Windows Update is busy", why), (t[M + "status"].Value.Text, t[M + "status"].Reason));
        Assert.Equal(("Try again", false, "Asks Windows Update again; it said it was busy last time"), (t[M + "check"].Text, t[M + "check"].Disabled, t[M + "check"].Help));
        t.Page.Press(M + "check");
        Assert.Equal(1, pc.Road.Count("update.check"));
    }

    // ---- a check ----
    [Fact]
    public void A_check_is_followed_every_two_seconds_and_its_end_reads_the_list_again()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        Assert.Equal(("Check for updates", false, "Asks Microsoft for new updates now; nothing is downloaded or installed by this"), (t[M + "check"].Text, t[M + "check"].Disabled, t[M + "check"].Help));
        t.Page.Press(M + "check");
        Assert.Equal(("Checking…", true, "Checking for updates…"), (t[M + "check"].Text, t[M + "check"].Disabled, t[M + "status"].Value.Text));
        int before = pc.Road.Count("update.status"), lists = pc.Road.Count("update.list");
        t.AdvanceMs(2000); t.AdvanceMs(2000);
        Assert.Equal((before + 2, lists), (pc.Road.Count("update.status"), pc.Road.Count("update.list")));
        Assert.Equal(3, t[M + "pending"].Items.Count);   // the old list stays up meanwhile

        Thread.Sleep(20);   // the check ends after the list was last asked for
        pc.Status["check"] = new JsonObject { ["running"] = false, ["finished"] = Now, ["found"] = 0, ["optional"] = 0 };
        pc.List["pending"] = new JsonArray();
        Thread.Sleep(20);
        t.AdvanceMs(2000); t.AdvanceMs(250);
        Assert.Equal((lists + 1, "You're up to date", "Check for updates"), (pc.Road.Count("update.list"), t[M + "status"].Value.Text, t[M + "check"].Text));
        t.AdvanceMs(5000);
        Assert.Equal(lists + 1, pc.Road.Count("update.list"));   // once
    }

    [Fact]
    public void The_status_is_read_again_every_minute()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        t.AdvanceMs(59_000); Assert.Equal(1, pc.Road.Count("update.status"));
        t.AdvanceMs(1_000); Assert.Equal((2, 1), (pc.Road.Count("update.status"), pc.Road.Count("update.list")));
    }

    [Fact]
    public void A_dry_run_check_says_nothing_changed()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        pc.Road.Answer("update.check", """{"ok":true,"dryRun":true}""");
        t.Page.Press(M + "check");
        Assert.Equal(Words.TestRun, First(t[M + "check"].Info));
        Assert.Equal("Check for updates", t[M + "check"].Text);
    }

    // ---- what is only shown ----
    [Fact]
    public void The_version_the_dates_and_the_restart_are_shown()
    {
        var (t, _) = Open(UpdatePage.Page); using var _ = t;
        Assert.Equal(("Windows 11 Home 25H2", "Build 26200.9550"), (t[M + "build"].Value.Text, t[M + "build"].Help));
        Assert.Contains("2026", t[M + "checked"].Value.Text);
        Assert.Contains("2026", t[M + "installed"].Value.Text);
        Assert.Equal(("Not needed", Tone.Ok), (t[M + "restart"].Value.Text, t[M + "restart"].Tone));
        Assert.Equal("Read only here: Mantle never restarts your PC for updates; restart from Start when it suits you and Windows finishes installing then", t[M + "restart"].Info);
        var (n, _) = Open(UpdatePage.Page, s => { s["lastCheck"] = null; s["rebootRequired"] = true; }); using var _2 = n;
        Assert.Equal(("Never", "Needed to finish installing", Tone.Warn), (n[M + "checked"].Value.Text, n[M + "restart"].Value.Text, n[M + "restart"].Tone));
        var (w, _) = Open(UpdatePage.Page, s => { s["lastCheck"] = s["lastInstall"] = null; s["wuaWhy"] = "the agent is turned off"; s["rebootRequired"] = null; }); using var _3 = w;
        Assert.Equal(("—", "the agent is turned off", "—", "Not reported"), (w[M + "checked"].Value.Text, w[M + "checked"].Reason, w[M + "installed"].Value.Text, w[M + "restart"].Value.Text));
    }

    [Fact]
    public void What_this_pc_needs_is_listed_with_its_size_and_kind()
    {
        var (t, _) = Open(UpdatePage.Page); using var _ = t;
        var items = t[M + "pending"].Items;
        Assert.Equal(["Made-up Cumulative Update for Windows 11 (KB0000001)", "Windows update KB0000002", "Windows update"], items.Select(i => i.Item.Label));
        Assert.Equal(["KB0000001 · 812 MB · Downloaded", "KB0000002 · 4 KB", "3.4 GB"], items.Select(i => i.Item.Help));
        Assert.Equal(["Security", "Definitions", "Feature update"], items.Select(i => i.Item.Value));
        Assert.StartsWith("Read only here: Windows Update downloads and installs these by itself", t[M + "pendingWhy"].Label);
        Assert.All(items, i => Assert.Empty(i.Item.Actions));
    }

    [Theory]
    [InlineData("the agent is turned off")]
    [InlineData("Windows Update could not be read: the agent is turned off")]
    public void An_unread_page_says_why_once_and_turns_pause_off(string why)
    {
        using var t = PageTest.Open("update", UpdatePage.Page, new FakeRoad().Answer("update.status", new JsonObject { ["ok"] = false, ["reason"] = why }.ToJsonString()).Answer("update.list", """{"ok":false,"reason":"the search failed"}"""));
        foreach (string id in new[] { "status", "build", "checked", "installed", "restart", "pause" })
            Assert.Equal("Windows Update could not be read: the agent is turned off", t[M + id].Reason);
        Assert.Equal(("—", true), (t[M + "status"].Value.Text, t[M + "pause"].Disabled));
        Assert.Equal("The updates could not be read: the search failed", t[M + "pending"].Reason);
    }

    // ---- the pause ----
    [Fact]
    public void Updates_are_paused_for_whole_weeks_by_the_administrator()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        var row = t[M + "pause"];
        Assert.Equal(["Not paused", "Pause for 1 week", "Pause for 2 weeks", "Pause for 3 weeks", "Pause for 4 weeks", "Pause for 5 weeks"], row.Options.Select(o => o.Label));
        Assert.Equal(("0", true, "Stops updates for up to 5 weeks"), (row.Value.Text, row.Shield, row.Help));
        pc.Road.Answer("update.pause", Declined);
        t.Page.Change(M + "pause", "2"); t.AdvanceMs(300);
        Assert.Equal(("""update.pause {"weeks":2}""", "0", "You said no to the administrator prompt; nothing changed."), (pc.Road.Last("update.pause"), t[M + "pause"].Value.Text, First(t[M + "pause"].Info)));
        var (s, _) = Open(UpdatePage.Page, x => x["pause"]!["maxDays"] = 14); using var _2 = s;
        Assert.Equal((3, "Stops updates for up to 2 weeks"), (s[M + "pause"].Options.Count, s[M + "pause"].Help));
    }

    [Fact]
    public void A_pause_is_extended_from_the_day_it_began_and_resumed()
    {
        var (t, pc) = Open(UpdatePage.Page); using var _ = t;
        t.Page.Change(M + "pause", "2"); t.AdvanceMs(300);
        Assert.Equal(("paused", $"Paused since {Day(1)}. Windows allows 5 weeks in all, counted from that day"), (t[M + "pause"].Value.Text, t[M + "pause"].Help));
        Assert.Equal(["Paused until " + Day(15), "Resume updates", "Extend to " + Day(22), "Extend to " + Day(29), "Extend to " + UpdateKit.Day(Noon(1) + 35 * 864e5)], t[M + "pause"].Options.Select(o => o.Label));
        t.Page.Change(M + "pause", "paused");
        Assert.Equal(1, pc.Road.Count("update.pause"));   // how it is already: nothing asked
        t.Page.Change(M + "pause", "x5"); t.AdvanceMs(300);
        Assert.Equal("""update.pause {"weeks":5,"extend":true}""", pc.Road.Last("update.pause"));
        Assert.Equal((2, "This pause is already as long as Windows allows. Windows asks for updates to be installed before they can be paused again"), (t[M + "pause"].Options.Count, t[M + "pause"].Info?.Split('\n')[^1]));
        t.Page.Change(M + "pause", "0"); t.AdvanceMs(300);
        Assert.Equal(("""update.pause {"weeks":0}""", "0"), (pc.Road.Last("update.pause"), t[M + "pause"].Value.Text));
    }

    [Fact]
    public void A_pause_without_a_start_or_under_a_policy_says_so()
    {
        var (t, _) = Open(UpdatePage.Page, s => { s["pause"] = Paused(1, 15); s["pause"]!["since"] = null; }); using var _ = t;
        Assert.Equal((2, "Paused", "Windows did not record when this pause began, so Mantle cannot extend it; resume updates, then pause again"), (t[M + "pause"].Options.Count, t[M + "pause"].Help, t[M + "pause"].Reason));
        Assert.False(t[M + "pause"].Disabled);
        const string Policy = "a policy on this PC removes Pause updates (WindowsUpdate SetDisablePauseUXAccess = 1)";
        var (l, _) = Open(UpdatePage.Page, s => s["pause"]!["locked"] = Policy); using var _2 = l;
        Assert.Equal((true, false, "Read only here: " + Policy), (l[M + "pause"].Disabled, l[M + "pause"].Shield, l[M + "pause"].Reason));
    }

    [Fact]
    public async System.Threading.Tasks.Task Extending_by_no_weeks_is_refused_before_the_administrator_is_asked()
    {
        var pause = UpdatePage.Page.Rows.Single(r => r.Id == M + "pause").Write!;
        var said = await pause.Run(null!, "x0");   // the refusal comes before anything of the page is used
        Assert.Equal((false, "only a pause can be extended (weeks 1 to 5)"), (said.Ok, said.Reason));
    }

    [Theory]
    [InlineData("0", """{"weeks":0}""")]
    [InlineData("5", """{"weeks":5}""")]
    [InlineData("x1", """{"weeks":1,"extend":true}""")]
    [InlineData("x0", null)]
    [InlineData("6", null)]
    [InlineData("-1", null)]
    [InlineData("paused", null)]
    [InlineData(null, null)]
    public void Only_whole_weeks_up_to_five_are_asked_for(string? pick, string? args) => Assert.Equal(args, UpdatePage.PauseArgs(pick)?.ToJsonString());

    // ---- the history ----
    static JsonNode Past() => J("""
        {"ok":true,"total":923,"items":[{"title":"Made-up Security Update (KB0000001)","date":1790000000000,"op":"install","result":"Succeeded","ok":true,"code":null},{"title":"KB0000003","date":null,"op":"uninstall","result":"Succeeded","ok":true,"code":null},
          {"title":"Made-up Driver","date":1789000000000,"op":"install","result":"Failed","ok":false,"code":"0x80070643"},{"title":"Made-up Tool","date":1789000000000,"op":"install","result":"Failed","ok":false,"code":"0x80299999"}]}
        """);

    [Fact]
    public void The_history_lists_the_newest_with_why_one_failed()
    {
        const string H = "update.history.";
        var road = new FakeRoad().Answer("update.history", Past().ToJsonString());
        using var t = PageTest.Open("update", UpdateHistoryPage.Page, road);
        Assert.Equal("""update.history {"count":60}""", road.Last("update.history"));
        Assert.Equal(("923", "The newest 4 are listed, 2 did not succeed", "Mantle shows the history; removing an installed update is not something Mantle does"), (t[H + "count"].Value.Text, t[H + "count"].Help, t[H + "count"].Info));
        var items = t[H + "list"].Items.Select(i => i.Item).ToArray();
        Assert.Equal(["Made-up Security Update (KB0000001)", "Windows update KB0000003", "Made-up Driver", "Made-up Tool"], items.Select(i => i.Label));
        Assert.Equal(["Succeeded", "Succeeded", "Failed", "Failed"], items.Select(i => i.Value));
        Assert.Equal([null, null, "The installer stopped with an error. Windows usually tries it again by itself", "Windows Update did not give a reason"], items.Select(i => i.Reason));
        Assert.Contains("2026", items[0].Help);
        Assert.Equal("No date · removed", items[1].Help);
        using var e = PageTest.Open("update", UpdateHistoryPage.Page, new FakeRoad().Answer("update.history", """{"ok":true,"total":0,"items":[]}"""));
        Assert.Equal(("0", "The newest 0 are listed", "Windows has no update history yet"), (e[H + "count"].Value.Text, e[H + "count"].Help, e[H + "list"].Empty));
        using var b = PageTest.Open("update", UpdateHistoryPage.Page, new FakeRoad().Answer("update.history", """{"ok":false,"reason":"the agent is turned off"}"""));
        Assert.Equal("The update history could not be read: the agent is turned off", b[H + "list"].Reason);
    }

    // ---- advanced options ----
    [Fact]
    public void The_active_hours_are_shown_and_each_end_is_written_with_the_other()
    {
        var (t, pc) = Open(UpdateAdvancedPage.Page); using var _ = t;
        Assert.Equal(("09:00 – 02:00", (string?)null), (t[A + "active-hours"].Value.Text, t[A + "active-hours"].Info));
        Assert.Equal((9d, 2d, 24, "09:00"), (t[A + "active-start"].Value.Number, t[A + "active-end"].Value.Number, t[A + "active-start"].Options.Count, t[A + "active-start"].Options[9].Label));
        Assert.Equal((true, true, true), (t[A + "active-auto"].Shield, t[A + "active-start"].Shield, t[A + "active-end"].Shield));
        t.Page.Change(A + "active-start", 7); t.AdvanceMs(300);
        Assert.Equal(("""update.activeHours {"start":7,"end":2}""", "07:00 – 02:00"), (pc.Road.Last("update.activeHours"), t[A + "active-hours"].Value.Text));
        t.Page.Change(A + "active-end", 23); t.AdvanceMs(300);
        Assert.Equal("""update.activeHours {"start":7,"end":23}""", pc.Road.Last("update.activeHours"));
        pc.Road.Answer("update.activeHours", Declined);
        t.Page.Change(A + "active-end", 20); t.AdvanceMs(300);
        Assert.Equal((23d, "You said no to the administrator prompt; nothing changed."), (t[A + "active-end"].Value.Number, First(t[A + "active-end"].Info)));
        var (u, _) = Open(UpdateAdvancedPage.Page, s => s["hours"] = J("""{"set":false,"auto":false}""")); using var _2 = u;
        Assert.Equal(("08:00 – 17:00", "Not set yet: Windows' default applies"), (u[A + "active-hours"].Value.Text, u[A + "active-hours"].Info));
    }

    [Fact]
    public void Windows_may_set_the_active_hours_itself()
    {
        var (t, pc) = Open(UpdateAdvancedPage.Page); using var _ = t;
        Assert.Equal(("manual", "You choose when they start and end"), (t[A + "active-auto"].Value.Text, t[A + "active-auto"].Help));
        t.Page.Change(A + "active-auto", "auto"); t.AdvanceMs(300);
        Assert.Equal(("""update.smartHours {"on":true}""", "Windows sets them from when you use this PC"), (pc.Road.Last("update.smartHours"), t[A + "active-auto"].Help));
        Assert.Equal(("Set by Windows", "Windows last stored 09:00 – 02:00"), (t[A + "active-hours"].Value.Text, t[A + "active-hours"].Info));
        foreach (string id in new[] { "active-start", "active-end" })
            Assert.Equal((true, "Windows sets this while Adjust active hours is Automatically"), (t[A + id].Disabled, t[A + id].Info));
        pc.Road.Answer("update.smartHours", Declined);
        t.Page.Change(A + "active-auto", "manual"); t.AdvanceMs(300);
        Assert.Equal(("auto", "You said no to the administrator prompt; nothing changed."), (t[A + "active-auto"].Value.Text, First(t[A + "active-auto"].Info)));
        const string Policy = "a policy on this PC sets the active hours (WindowsUpdate SetActiveHours = 1)";
        var (l, _) = Open(UpdateAdvancedPage.Page, s => s["hours"]!["locked"] = Policy); using var _2 = l;
        foreach (string id in new[] { "active-auto", "active-start", "active-end" })
            Assert.Equal((true, "Read only here: " + Policy), (l[A + id].Disabled, l[A + id].Reason));
    }

    [Fact]
    public void What_windows_keeps_is_shown_with_why()
    {
        var (t, pc) = Open(UpdateAdvancedPage.Page); using var _ = t;
        Assert.Equal(["On", "Off", "Off", "Off", "On"], new[] { "latest", "other-products", "expedite", "metered", "restart-notify" }.Select(i => t[A + i].Value.Text));
        Assert.Equal((null, "Not set: Windows' default applies"), (t[A + "latest"].Info, t[A + "metered"].Info));
        Assert.Equal("Read only here: Windows keeps these for its own Settings", t[A + "optionsWhy"].Label);
        var item = t[A + "optional"].Items.Single().Item;
        Assert.Equal(("Made-up Display Driver", "Driver"), (item.Label, item.Value));
        Assert.Equal(("On: PCs on my local network", "Read only here: Windows keeps this for the whole PC"), (t[A + "delivery"].Value.Text, t[A + "delivery"].Info));
        t.AdvanceMs(120_000);
        Assert.Equal(1, pc.Road.Count("update.list"));
        var (n, _) = Open(UpdateAdvancedPage.Page, s => s["delivery"] = J("""{"why":"the service is off"}""")); using var _2 = n;
        Assert.Equal(("Not readable", "the service is off"), (n[A + "delivery"].Value.Text, n[A + "delivery"].Reason));
        using var b = PageTest.Open("update", UpdateAdvancedPage.Page, new FakeRoad().Answer("update.status", """{"ok":false,"reason":"the agent is turned off"}""").Answer("update.list", """{"ok":true,"optional":[]}"""));
        Assert.Equal(("Windows Update could not be read: the agent is turned off", "No optional updates right now", false), (b[A + "active-hours"].Reason, b[A + "optional"].Empty, b.Has(A + "optionsWhy")));
    }

    [Theory]
    [InlineData("""{"joined":false,"why":"only Windows joins it"}""", "Not joined", "Read only here: only Windows joins it")]
    [InlineData("""{"joined":true,"channel":"Beta"}""", "Joined: Beta", "Read only here: only Windows' own Settings joins or leaves it")]
    [InlineData("""{"joined":true}""", "Joined", "Read only here: only Windows' own Settings joins or leaves it")]
    public void The_insider_program_is_only_shown(string now, string says, string info)
    {
        var (t, _) = Open(UpdateInsiderPage.Page, s => s["insider"] = J(now)); using var _ = t;
        Assert.Equal((says, info), (t["update.insider.state"].Value.Text, t["update.insider.state"].Info));
    }

    [Theory]
    [InlineData("en-US", "Tue, September 1")]
    [InlineData("en-GB", "Tue, 1 September")]
    public void A_day_is_written_the_way_the_region_does(string culture, string says)
    {
        var was = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = new CultureInfo(culture); Assert.Equal(says, Day(1)); }
        finally { CultureInfo.CurrentCulture = was; }
    }

    [Fact]
    public void The_section_has_its_four_pages_in_order()
    {
        PageDef[] all = [UpdatePage.Page, UpdateHistoryPage.Page, UpdateAdvancedPage.Page, UpdateInsiderPage.Page];
        Assert.Equal(["Check for updates", "Update history", "Advanced options", "Windows Insider Program"], all.OrderBy(p => p.Order).Select(p => p.Title));
        Assert.Equal(("update", "Windows Update", 110), (UpdateSection.Section.Id, UpdateSection.Section.Title, UpdateSection.Section.Order));
    }
}
