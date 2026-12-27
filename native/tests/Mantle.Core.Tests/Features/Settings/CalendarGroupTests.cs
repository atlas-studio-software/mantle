using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Google Calendar's group on Date & time, on a page of its own here. Made-up account and calendars; nothing reaches Google.
public class CalendarGroupTests
{
    const string G = "time.datetime.gcal";
    static PageDef Host => new("datetime", "Date & time") { Reads = [CalendarGroup.Status], Groups = [.. CalendarGroup.Groups] };
    static PageTest Open(FakeRoad road) => PageTest.Open("time", Host, road);
    static string S(string more) => "{\"ok\":true,\"enabled\":true,\"client\":true,\"canEncrypt\":true" + (more.Length > 0 ? "," + more : "") + "}";
    static FakeRoad Road(string more) => new FakeRoad().Answer("gcal.status", S(more));
    static string In(double minutes) => "\"signedIn\":true,\"account\":\"someone@example.com\",\"syncedAt\":" + (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (long)(minutes * 60000));
    const string Two = """ "calendars":[{"id":"someone@example.com","name":"Calendar A","primary":true,"on":true},{"id":"b1","name":"Calendar B","on":false}] """;
    static RowView Named(PageTest t, string label) => t.Page.View.Rows.Single(r => r.Label == label);

    [Fact]
    public void A_part_that_is_off_or_not_there_shows_one_row_with_why()
    {
        using var none = Open(new FakeRoad().Answer("gcal.status", """{"ok":false,"reason":"unknown command"}"""));
        Assert.Equal("Off", none[G].Value.Text); Assert.StartsWith("Mantle's Google Calendar part is not running", none[G].Reason);
        using var off = Open(new FakeRoad().Answer("gcal.status", """{"ok":true,"enabled":false,"signedIn":true}"""));
        Assert.Equal("Off", off[G].Value.Text); Assert.StartsWith("Turned off in Mantle's tray menu", off[G].Reason);
        foreach (var t in new[] { none, off }) Assert.Equal([G], t.Page.View.Rows.Select(r => r.Id));
    }

    [Fact]
    public void Signing_in_needs_the_client_file_and_waits_for_the_browser()
    {
        var road = new FakeRoad().Answer("gcal.status", """{"ok":true,"enabled":true,"client":false,"canEncrypt":true,"clientReason":"That file is not a Desktop app client"}""")
            .Answer("gcal.signIn", """{"ok":true}""").Answer("gcal.pickClient", _ => """{"ok":true}""");
        using var t = Open(road);
        Assert.Equal("Not connected", t[G].Value.Text); Assert.True(t[G + ".signin"].Disabled);
        Assert.StartsWith("Choose your Google client file first", t[G + ".signin"].Help); Assert.StartsWith("That file is not a Desktop app client", t[G + ".client"].Reason);
        Assert.False(t.Has(G + ".synced")); Assert.False(t.Has(G + ".signout"));
        road.Answer("gcal.status", S("")); t.Page.Press(G + ".client");
        Assert.Equal(1, road.Count("gcal.pickClient")); Assert.StartsWith("A Desktop app client is saved on this PC", t[G + ".client"].Help);
        Assert.False(t[G + ".signin"].Disabled);
        road.Answer("gcal.status", S("\"signingIn\":true")); t.Page.Press(G + ".signin");
        Assert.Equal(1, road.Count("gcal.signIn")); Assert.Equal("Waiting for your browser…", t[G + ".signin"].Text); Assert.True(t[G + ".signin"].Disabled);
        using var plain = Open(new FakeRoad().Answer("gcal.status", """{"ok":true,"enabled":true,"client":true,"canEncrypt":false}"""));
        Assert.True(plain[G + ".signin"].Disabled); Assert.StartsWith("Windows encryption (DPAPI) is not available", plain[G].Reason);
    }

    [Fact]
    public void Signed_in_shows_the_account_the_last_sync_and_each_calendar()
    {
        using var t = Open(Road(In(5) + "," + Two));
        Assert.Equal("Signed in as someone@example.com", t[G].Value.Text); Assert.Equal(Tone.Ok, t[G].Tone);
        Assert.False(t.Has(G + ".signin")); Assert.Equal("5 min ago", t[G + ".synced"].Value.Text); Assert.True(t.Has(G + ".signout"));
        Assert.True(Named(t, "Calendar A").Value.On); Assert.Equal("Your main calendar", Named(t, "Calendar A").Help); Assert.False(Named(t, "Calendar B").Value.On);
        Assert.All(t.Page.View.Rows, r => { Assert.DoesNotContain("@", r.Id); Assert.DoesNotContain("someone", r.Id); });
    }

    [Theory]
    [InlineData(0.2, "just now")]
    [InlineData(180, "3 h ago")]
    [InlineData(4320, "3 days ago")]
    public void The_last_sync_is_said_in_plain_time(double minutes, string says)
    {
        using var t = Open(Road(In(minutes)));
        Assert.Equal(says, t[G + ".synced"].Value.Text);
        Assert.StartsWith("This Google account has no calendars Mantle can read", t[G + ".cal.none"].Reason);
    }

    [Fact]
    public void A_calendar_is_switched_by_its_id_and_a_refusal_goes_back()
    {
        var road = Road(In(1) + "," + Two).Answer("gcal.setCalendar", _ => """{"ok":true}""");
        using var t = Open(road);
        road.Answer("gcal.status", S(In(1) + "," + Two.Replace("\"name\":\"Calendar B\",\"on\":false", "\"name\":\"Calendar B\",\"on\":true")));
        t.Page.Change(Named(t, "Calendar B").Id, true);
        Assert.Equal("""gcal.setCalendar {"calendar":"b1","on":true}""", road.Last("gcal.setCalendar")); Assert.True(Named(t, "Calendar B").Value.On);
        road.Answer("gcal.setCalendar", """{"ok":false,"reason":"the file could not be written"}""");
        t.Page.Change(Named(t, "Calendar A").Id, false);
        Assert.True(Named(t, "Calendar A").Value.On); Assert.Contains("the file could not be written", Named(t, "Calendar A").Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_ended_sign_in_and_a_failed_sync_say_why()
    {
        using var t = Open(Road(In(30) + ",\"needsSignIn\":true,\"error\":{\"reason\":\"Sign in again in Settings\"}"));
        Assert.Equal("Sign-in ended (someone@example.com)", t[G].Value.Text); Assert.StartsWith("Sign in again", t[G].Reason); Assert.DoesNotContain("in Settings", t[G].Reason);
        Assert.True(t.Has(G + ".signin")); Assert.True(t.Has(G + ".signout")); Assert.Null(t[G + ".synced"].Reason); Assert.False(t.Has(G + ".cal.none"));
        using var bad = Open(Road(In(30) + ",\"error\":{\"reason\":\"the internet did not answer\"}"));
        Assert.Equal(Tone.Warn, bad[G + ".synced"].Tone); Assert.StartsWith("The internet did not answer", bad[G + ".synced"].Reason);
        using var first = Open(Road("\"signedIn\":true,\"syncing\":true"));
        Assert.Equal("Signed in", first[G].Value.Text); Assert.Equal("Syncing now…", first[G + ".synced"].Value.Text);
        using var never = Open(Road("\"signedIn\":true"));
        Assert.Equal("Not yet", never[G + ".synced"].Value.Text);
    }

    [Fact]
    public void The_last_sync_is_told_again_every_half_minute()
    {
        var road = Road(In(5));
        using var t = Open(road);
        road.Answer("gcal.status", S(In(6)));
        t.AdvanceMs(29_000); Assert.Equal(("5 min ago", 1), (t[G + ".synced"].Value.Text, road.Count("gcal.status")));
        t.AdvanceMs(1_000); Assert.Equal(("6 min ago", 2), (t[G + ".synced"].Value.Text, road.Count("gcal.status")));
    }

    [Fact]
    public void Sign_out_is_one_press_and_the_page_follows_the_push()
    {
        var road = Road(In(1) + "," + Two).Answer("gcal.signOut", """{"ok":true}""");
        using var t = Open(road);
        road.Answer("gcal.status", S("")); t.Page.Press(G + ".signout");
        Assert.Equal(1, road.Count("gcal.signOut")); Assert.Equal("Not connected", t[G].Value.Text); Assert.False(t.Has(G + ".signout"));
        road.Answer("gcal.status", S(In(1) + "," + Two)); road.Push("gcal.status");
        Assert.Equal("Signed in as someone@example.com", t[G].Value.Text); Assert.True(Named(t, "Calendar A").Value.On);
    }

    [Fact]
    public void A_test_run_says_nothing_was_changed()
    {
        using var t = Open(Road(In(1)).Answer("gcal.signOut", """{"ok":true,"dryRun":true,"reason":"Test run: Google was not asked"}"""));
        t.Page.Press(G + ".signout");
        Assert.Equal("Signed in as someone@example.com", t[G].Value.Text);
        Assert.Contains("Test run", string.Join(" ", t[G + ".signout"].Reason, t[G + ".signout"].Info));
    }
}
