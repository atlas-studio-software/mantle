using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The other half of the Privacy &amp; security rows: waiting, failed reads, words Windows did not send, dates, and test runs.
public partial class PrivacyPagesTests
{
    const string Dry = """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}""";
    const string Only = "Read only here: only the Windows Security app changes this";
    static string Said(PageTest t, string id) => t[id].Reason + " " + t[id].Info;

    /// 1790000000000 in this PC's own time, written by hand and not by ShortDate.
    static string Moment()
    {
        var at = DateTime.UnixEpoch.AddMilliseconds(1790000000000).ToLocalTime();
        string[] months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
        int h = at.Hour % 12 == 0 ? 12 : at.Hour % 12;
        return months[at.Month - 1] + " " + at.Day + ", " + at.Year + ", " + h.ToString("00", CultureInfo.InvariantCulture) + ":" + at.Minute.ToString("00", CultureInfo.InvariantCulture) + (at.Hour < 12 ? " AM" : " PM");
    }
    static T InEnglish<T>(Func<T> what)
    {
        var was = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = new CultureInfo("en-US", false);
        try { return what(); } finally { CultureInfo.CurrentCulture = was; }
    }

    [Fact]
    public void Until_windows_security_answers_every_row_is_loading()
    {
        var road = new FakeRoad(); var late = road.Hold("privacy.security");
        using var t = PageTest.Open("privacy", PrivacySecurityPage.Page, road);
        string[] ids = ["antivirus", "realtime", "tamper", "definitions", "firewall"];
        foreach (string id in ids) Assert.Equal((true, (string?)null), (t[S0 + id].Waiting, t[S0 + id].Reason));
        late.Reply(Security().ToJsonString());
        foreach (string id in ids) Assert.False(t[S0 + id].Waiting, id);
        Assert.Equal((2, 4), (t[S0 + "antivirus"].Items.Count, t[S0 + "firewall"].Items.Count));
    }

    [Fact]
    public void Each_antivirus_and_an_empty_list_say_what_is_the_matter()
    {
        using var t = Sec(PrivacySecurityPage.Page);
        Assert.Equal("Off · Out of date", t[S0 + "antivirus"].Items[1].Item.Help);
        Assert.Equal([null, "Windows Security says this needs attention; open the Windows Security app to act on it"], t[S0 + "antivirus"].Items.Select(i => i.Item.Reason));
        using var old = Sec(PrivacySecurityPage.Page, p => p["antivirus"]![0]!["upToDate"] = false);
        Assert.Equal(("On · Out of date · Microsoft Defender", "Needs attention"), (old[S0 + "antivirus"].Items[0].Item.Help, old[S0 + "antivirus"].Items[0].Item.Value));
        using var none = Sec(PrivacySecurityPage.Page, p => p["antivirus"] = new JsonArray());
        Assert.Equal(("Windows Security reports no antivirus", null), (none[S0 + "antivirus"].Empty, none[S0 + "antivirus"].Reason));
        using var why = Sec(PrivacySecurityPage.Page, p => { p["antivirus"] = new JsonArray(); p["antivirusWhy"] = "the made-up security center is off"; });
        Assert.Equal("the made-up security center is off", why[S0 + "antivirus"].Reason);
    }

    [Fact]
    public void Defenders_three_rows_have_their_words_and_say_who_changes_them()
    {
        using var t = InEnglish(() => Sec(PrivacySecurityPage.Page));
        Assert.Equal(("Real-time protection", "Scans files as they are opened"), (t[S0 + "realtime"].Label, t[S0 + "realtime"].Help));
        Assert.Equal(("Tamper protection", "Stops other programs from changing Windows Security"), (t[S0 + "tamper"].Label, t[S0 + "tamper"].Help));
        Assert.Equal(("Security intelligence", "When Microsoft Defender last updated what it looks for"), (t[S0 + "definitions"].Label, t[S0 + "definitions"].Help));
        Assert.Equal(("Updated " + Moment(), Tone.Ok), (t[S0 + "definitions"].Value.Text, t[S0 + "definitions"].Tone));
        using var silent = Sec(PrivacySecurityPage.Page, p => p.AsObject().Remove("defender"));
        foreach (string id in new[] { "realtime", "tamper", "definitions" })
        {
            Assert.Equal((Only, Only), (t[S0 + id].Info, silent[S0 + id].Info));
            Assert.Equal(("—", "Microsoft Defender did not report its status"), (silent[S0 + id].Value.Text, silent[S0 + id].Reason));
        }
        using var swapped = Sec(PrivacySecurityPage.Page, p => { p["defender"]!["realTime"] = false; p["defender"]!["tamper"] = true; });
        Assert.Equal(("Off", Tone.Warn, "On", Tone.Ok), (swapped[S0 + "realtime"].Value.Text, swapped[S0 + "realtime"].Tone, swapped[S0 + "tamper"].Value.Text, swapped[S0 + "tamper"].Tone));
    }

    [Fact]
    public void A_firewall_that_is_off_unknown_or_not_there_says_so()
    {
        using var t = Sec(PrivacySecurityPage.Page, p => p["firewall"] = J("""{"profiles":[{"profile":"domain"},{"profile":"private","on":false},{"profile":"public","on":false,"reason":"the made-up store is locked"}],"products":[{"name":"Made-up Wall","on":false}]}"""));
        var items = t[S0 + "firewall"].Items;
        Assert.Equal(["Not reported", "Off", "Off", "Off"], items.Select(i => i.Item.Value));
        Assert.Equal([null, "The firewall is off for this network type", "the made-up store is locked", null], items.Select(i => i.Item.Reason));
        Assert.Equal("Microsoft Defender Firewall", items[0].Item.Help);
        using var none = Sec(PrivacySecurityPage.Page, p => p["firewall"] = J("""{"profiles":[],"products":[]}"""));
        Assert.Equal(("The firewall could not be read", 0), (none[S0 + "firewall"].Empty, none[S0 + "firewall"].Items.Count));
    }

    [Fact]
    public void The_shown_only_rows_explain_in_full_why_mantle_does_not_change_them()
    {
        Assert.Equal("Read only here: changes belong to the Windows Security app (its tamper protection blocks every other program on purpose).", Sec(PrivacySecurityPage.Page)[S0 + "why"].Label);
        using var f = Sec(PrivacyFindMyDevicePage.Page);
        var find = f["privacy.find-my-device.state"];
        Assert.Equal(("Find my device", "Lets you locate this PC from your Microsoft account if you lose it", Tone.Ok), (find.Label, find.Help, find.Tone));
        Assert.Equal("Read only here: Windows keeps Find my device for the whole PC with your Microsoft account; changing it needs an administrator and that account", find.Info);
        using var off = Sec(PrivacyFindMyDevicePage.Page, p => p["findMyDevice"]!["on"] = false);
        Assert.Equal(Tone.None, off["privacy.find-my-device.state"].Tone);
        using var e = Sec(PrivacyEncryptionPage.Page);
        Assert.Equal(("Keeps your files unreadable to anyone who takes the drive out", "Read only here: turning encryption on or off needs an administrator and a recovery key saved first, and a mistake can lock your files away, so Mantle only shows it"),
            (e["privacy.encryption.state"].Help, e["privacy.encryption.state"].Info));
        using var x = Sec(PrivacyIndexerPage.Page, p => p["indexer"] = J("""{"service":"disabled","startType":"Disabled","running":false,"reason":"the made-up service is switched off"}"""));
        var row = x["privacy.searching.indexer"];
        Assert.Equal(("disabled", "Windows Search service · starts disabled", "the made-up service is switched off"), (row.Value.Text, row.Help, row.Reason));
        Assert.Equal("Read only here: the indexer is a Windows service; starting it, stopping it or changing what it indexes needs an administrator. Mantle's own search reads its index when it runs", row.Info);
        using var bad = PageTest.Open("privacy", PrivacyIndexerPage.Page, new FakeRoad().Answer("privacy.security", Broke));
        Assert.Equal("Windows Security could not be read: the made-up store is locked", bad["privacy.searching.indexer"].Reason);
    }

    // ---- the switches ----

    [Fact]
    public void A_test_run_of_a_privacy_switch_springs_back_says_so_and_reads_nothing_again()
    {
        void Try(PageDef page, string id, Val to)
        {
            var (t, road, _) = Open(page); using var _ = t;
            road.Answer("privacy.set", Dry).Answer("privacy.developerMode", Dry);
            var was = t[id].Value; int reads = road.Count("privacy.settings");
            t.Page.Change(id, to); t.AdvanceMs(2000);
            Assert.Equal((was, reads, 1), (t[id].Value, road.Count("privacy.settings"), road.Count("privacy.set") + road.Count("privacy.developerMode")));
            Assert.Contains("Test run, nothing changed", Said(t, id));
        }
        Try(PrivacyGeneralPage.Page, "privacy.general.advertising-id", true);
        Try(PrivacyDiagnosticsPage.Page, "privacy.diagnostics.feedback", "never");
        Try(PrivacySearchPage.Page, "privacy.search.safesearch", "off");
        Try(PrivacyDevelopersPage.Page, "privacy.developers.mode", true);
    }

    [Fact]
    public void A_locked_switch_can_not_be_turned_at_all()
    {
        const string Id = "privacy.general.advertising-id";
        var (t, road, _) = Open(PrivacyGeneralPage.Page, v => v["advertisingId"] = J("""{"on":true,"locked":"a policy on this PC sets it"}""")); using var _ = t;
        t.Page.Change(Id, false);
        Assert.Equal((true, 0), (t[Id].Value.On, road.Count("privacy.set")));
    }

    [Fact]
    public void Diagnostics_feedback_and_safesearch_that_can_not_be_read_say_why()
    {
        const string D = "privacy.diagnostics.";
        using var bad = PageTest.Open("privacy", PrivacyDiagnosticsPage.Page, new FakeRoad().Answer("privacy.settings", Broke));
        foreach (string id in new[] { "level", "inking", "tailored", "feedback" }) Assert.Equal("These settings could not be read: the made-up store is locked", bad[D + id].Reason);
        Assert.Equal(("—", true, true), (bad[D + "level"].Value.Text, bad[D + "feedback"].Disabled, bad[D + "tailored"].Disabled));
        var (t, _, _) = Open(PrivacyDiagnosticsPage.Page); using var _ = t;
        Assert.Equal(("Diagnostic data", "What Windows sends Microsoft about this PC"), (t[D + "level"].Label, t[D + "level"].Help));
        Assert.Equal(("Feedback frequency", "How often Windows asks for your feedback", "auto"), (t[D + "feedback"].Label, t[D + "feedback"].Help, t[D + "feedback"].Value.Text));
        var (s, _, _) = Open(PrivacySearchPage.Page); using var _2 = s;
        Assert.Equal(("SafeSearch", "Keeps adult text, images and videos out of web results in search", "moderate"), (s["privacy.search.safesearch"].Label, s["privacy.search.safesearch"].Help, s["privacy.search.safesearch"].Value.Text));
        var (a, _, _) = Open(PrivacyActivityPage.Page); using var _3 = a;
        Assert.Equal(("Store my activity history on this device", "The apps and files you used, for Timeline-style features"), (a["privacy.activity.store"].Label, a["privacy.activity.store"].Help));
        var (d, _, _) = Open(PrivacyDevelopersPage.Page); using var _4 = d;
        Assert.Equal(("Developer Mode", "Install apps from any source, including loose files, and create links without an administrator"), (d["privacy.developers.mode"].Label, d["privacy.developers.mode"].Help));
        Assert.Contains("turn developer mode on or off for this PC", d["privacy.developers.mode"].Info);
    }

    // ---- the permission pages ----

    [Fact]
    public void A_permission_page_loads_and_says_exactly_when_an_app_was_last_in()
    {
        var road = new FakeRoad(); var late = road.Hold("privacy.cap");
        using var t = PageTest.Open("privacy", PrivacyCameraPage.Page, road);
        foreach (string id in new[] { "device", "user", "apps" }) Assert.Equal((true, (string?)null), (t[C + id].Waiting, t[C + id].Reason));
        InEnglish(() => { late.Reply(Cap().ToJsonString()); return 0; });
        Assert.Equal("Last accessed " + Moment(), t[C + "apps"].Items[0].Item.Help);
        Assert.Equal(("Store apps, each can be switched below", "Every desktop app at once: Windows has no switch per desktop app"), (t[C + "user"].Help, t[C + "desktop"].Help));
    }

    [Theory]
    [InlineData(Dry, "Test run, nothing changed", false)]
    [InlineData(Broke, "the made-up store is locked", false)]
    [InlineData(Dry, "Test run, nothing changed", true)]
    public void A_permission_that_was_not_changed_springs_back_and_says_so(string answer, string says, bool device)
    {
        var (t, road, _) = Camera(); using var _ = t;
        road.Answer("privacy.capSet", answer).Answer("privacy.deviceAccess", answer);
        int reads = road.Count("privacy.cap");
        foreach (string id in device ? new[] { "device" } : new[] { "user", "desktop" })
        {
            t.Page.Change(C + id, false);
            Assert.True(t[C + id].Value.On, id);
            Assert.Contains(says, Said(t, C + id));
        }
        if (!device)
        {
            t.Page.Press(C + "apps", "deny", KeyOf(t, C + "apps", "Camera"));
            var camera = t[C + "apps"].Items.Single(i => i.Item.Label == "Camera");
            Assert.Equal(("On", "Turn off"), (camera.Item.Value, camera.Item.Actions[0].Text));
            Assert.Contains(says, Said(t, C + "apps") + " " + camera);
        }
        if (answer == Dry) { t.AdvanceMs(2000); Assert.Equal(reads, road.Count("privacy.cap")); }
    }

    [Fact]
    public void An_app_that_asks_each_time_is_turned_on_and_a_held_button_sends_nothing()
    {
        var (t, road, _) = Camera(); using var _ = t;
        Assert.Equal([Tone.None, Tone.None, Tone.Info, Tone.Info, Tone.Info], t[C + "apps"].Items.Select(i => i.Item.Actions[0].Tone));
        t.Page.Press(C + "apps", "allow", KeyOf(t, C + "apps", "Reader")); t.AdvanceMs(300);
        Assert.Equal("On", t[C + "apps"].Items.Single(i => i.Item.Label == "Reader").Item.Value);
        var (off, quiet, _) = Camera(p => p["user"] = "Deny"); using var _2 = off;
        off.Page.Press(C + "apps", "deny", KeyOf(off, C + "apps", "Camera"));
        Assert.Equal(0, quiet.Count("privacy.capSet"));
    }

    /// A page that gives up too early calls a slow PC broken (one did): the limits are the ones of the old Settings, by verb.
    [Fact]
    public void Every_page_waits_for_windows_as_long_as_it_did_before()
    {
        var (p, cap, _) = Camera(); using var _ = p;
        p.Page.Change(C + "user", false);
        var (s, all, _) = Open(PrivacyGeneralPage.Page); using var _2 = s;
        s.Page.Change("privacy.general.advertising-id", true);
        var sec = new FakeRoad(); using var _3 = Sec(PrivacySecurityPage.Page, road: sec);
        Assert.Equal((15000, 10000), (cap.Waits["privacy.cap"], cap.Waits["privacy.capSet"]));
        Assert.Equal((8000, 10000), (all.Waits["privacy.settings"], all.Waits["privacy.set"]));
        Assert.Equal(30000, sec.Waits["privacy.security"]);
    }
}
