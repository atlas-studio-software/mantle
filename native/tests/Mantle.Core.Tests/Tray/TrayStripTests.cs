using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Tray;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.TrayIcons;

/// <summary>The bar's notification-area strip without a window (BAR-352..369): what is on it, what an icon is called and says, its plate.</summary>
public class TrayStripTests
{
    static JsonObject O(string json) => (JsonObject)JsonNode.Parse(json)!;
    static string Id(JsonObject o) => (string)o["id"]!;

    [Fact]
    public void An_icon_windows_hides_is_not_on_the_strip_and_an_unsaid_one_is()
    {
        var s = TrayStrip.Of(O("{\"status\":\"ok\",\"items\":[{\"id\":\"a\",\"promoted\":true},{\"id\":\"b\",\"promoted\":false},{\"id\":\"c\",\"promoted\":null},{\"id\":\"d\"},7]}"));
        Assert.Null(s.Unavailable);
        Assert.Equal(new[] { "a", "c", "d" }, s.Shown.Select(Id));
        Assert.Equal(new[] { "b" }, s.Hidden.Select(Id));
        var none = TrayStrip.Of(null);   // nothing pushed yet: empty, and not a problem to report
        Assert.Null(none.Unavailable);
        Assert.Empty(none.Shown);
    }

    [Fact]
    public void An_unreadable_tray_shows_nothing_and_keeps_its_reason()
    {
        var s = TrayStrip.Of(O("{\"status\":\"unavailable\",\"reason\":\"the taskbar did not answer\",\"items\":[{\"id\":\"a\"}]}"));
        Assert.Equal("the taskbar did not answer", s.Unavailable);
        Assert.Empty(s.Shown);
        Assert.Empty(s.Hidden);
        Assert.Equal("Windows did not share its tray icons, so they are not shown here", TrayStrip.Of(O("{\"status\":\"unavailable\"}")).Unavailable);
    }

    [Fact]
    public void A_bar_that_cannot_hear_the_tray_says_so_with_the_reason()
    {
        var s = TrayStrip.Of(TrayStrip.NoRoad("the pipe closed"));
        Assert.Equal("the tray could not connect to Mantle (the pipe closed), so it will not update until Mantle restarts", s.Unavailable);
        Assert.Empty(s.Shown);
    }

    [Theory]
    [InlineData("{\"id\":\"n:1\",\"title\":\"Sync\",\"tooltip\":\"Other\"}", "Sync")]
    [InlineData("{\"id\":\"n:1\",\"title\":\"\",\"tooltip\":\"Other\"}", "Other")]
    [InlineData("{\"id\":\"n:1\"}", "n:1")]
    [InlineData("{}", "tray icon")]
    public void An_icon_is_named_by_its_title_else_its_tooltip_else_its_id(string icon, string name)
    {
        var f = TrayIconFace.Of(O(icon));
        Assert.Equal(name, f.Name);
        Assert.Equal(name, f.Tip);   // a clickable icon's tooltip is its name alone
        Assert.True(f.Can);
    }

    [Fact]
    public void An_icon_without_a_picture_has_none_and_its_letter_is_its_names_first()
    {
        Assert.Null(TrayIconFace.Of(O("{\"id\":\"a\",\"title\":\"sync\",\"icon\":null}")).Icon);
        Assert.Null(TrayIconFace.Of(O("{\"id\":\"a\",\"title\":\"sync\",\"icon\":\"\"}")).Icon);
        Assert.Equal("data:image/png;base64,AA==", TrayIconFace.Of(O("{\"id\":\"a\",\"icon\":\"data:image/png;base64,AA==\"}")).Icon);
        Assert.Equal("S", NotificationWords.Letter(TrayIconFace.Of(O("{\"id\":\"a\",\"title\":\"sync\"}")).Name));
    }

    [Fact]
    public void An_icon_that_cannot_be_clicked_adds_why_in_plain_words()
    {
        var f = TrayIconFace.Of(O("{\"id\":\"a\",\"title\":\"Sync\",\"clickable\":false,\"reason\":\"Sync is hidden by Windows\"}"));
        Assert.False(f.Can);
        Assert.Equal("Sync is hidden by Windows", f.Why);
        Assert.Equal("Sync\n\nSync is hidden by Windows", f.Tip);
        Assert.Equal("Mantle cannot click Sync, and Windows did not say why", TrayIconFace.Of(O("{\"id\":\"a\",\"title\":\"Sync\",\"clickable\":false}")).Why);
    }

    [Fact]
    public void An_icon_whose_contrast_was_not_measured_says_it_is_drawn_as_it_came()
    {
        Assert.Equal("Sync\n(its contrast could not be checked, so it is drawn as it came: no picture)", TrayIconFace.Of(O("{\"id\":\"a\",\"title\":\"Sync\"}")).TipUnmeasured("no picture"));
    }

    [Theory]
    [InlineData(false, "light", true)]
    [InlineData(false, "dark", false)]
    [InlineData(false, "normal", false)]
    [InlineData(true, "dark", true)]
    [InlineData(true, "light", false)]
    [InlineData(true, "normal", false)]
    public void The_plate_goes_under_the_tone_the_theme_would_swallow(bool dark, string tone, bool plate) => Assert.Equal(plate, TrayIconFace.Plate(dark, tone));

    [Fact]
    public void A_list_after_a_failed_read_clears_the_failure_and_a_new_page_gets_only_the_list()
    {
        var p = new FakePlatform();
        p.SetStatus(PlatformState.Ok, "up");
        p.Handle("tray", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the taskbar did not answer"));
        var time = new ManualTime();
        var ev = new EventHub(_ => { });
        var seen = new List<TrayStrip>();
        ev.Subscribe<TrayPayload>(NotificationArea.Event, x => seen.Add(TrayStrip.Of(O(x.Body.GetRawText()))));
        using var a = new NotificationArea(new NotificationAreaOptions { Platform = p, Events = ev, Clock = HostClock.Inline(time), Test = false });
        a.Start();
        Assert.Contains("the taskbar did not answer", seen.Last().Unavailable);
        Assert.Empty(seen.Last().Shown);

        p.Answer("tray", "[{\"id\":\"n:1\",\"title\":\"Sync\",\"exe\":\"sync.exe\",\"promoted\":true,\"clickable\":true}]");
        int asked = p.Calls.Count;
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(asked, p.Calls.Count);   // a failed read is asked again once a minute, not every 5 s
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(seen.Last().Unavailable);
        Assert.Equal(new[] { "n:1" }, seen.Last().Shown.Select(Id));

        var late = new List<TrayStrip>();
        ev.Subscribe<TrayPayload>(NotificationArea.Event, x => late.Add(TrayStrip.Of(O(x.Body.GetRawText()))));
        Assert.Null(Assert.Single(late).Unavailable);
        Assert.Single(late[0].Shown);
    }
}
