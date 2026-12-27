using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Updates;
using Mantle.Core.Tests.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// The offer's card (updates.test.js, updater-packaged.test.js): the words, the buttons, and what each button does.
public class UpdateBannersTests
{
    sealed class FakeLater : IUpdateLater
    {
        public string? Fails;
        public (string? Tag, double UntilMs) Kept;
        public (string? Tag, double UntilMs) Get() => Kept;
        public Task<string?> SaveAsync(string? tag, double untilMs) { if (Fails == null) Kept = (tag, untilMs); return Task.FromResult(Fails); }
    }

    sealed class Rig
    {
        public readonly OwnBanners Own = new();
        public readonly FakeLater Later = new();
        public readonly FakeToastClock Clock = new(1_000_000);
        public readonly List<string> Opened = new(), Log = new();
        public string? OpenSays;
        public readonly UpdateBanners B;
        public Rig() { B = new(Own, Later, u => { Opened.Add(u); return Task.FromResult(OpenSays); }, Clock, Log.Add); }
        public OwnBanner? Card => Own.List().SingleOrDefault();
        public Task<OwnActResult> Press(string action) => Own.ActAsync(Card!.Id, action);
    }

    static UpdateView Out(string tag = "v0.4.0") => new(UpdateStatus.Available, $"Mantle {tag} is out", tag, "A test release",
        "https://example.com/a.exe", null, "https://example.com/r");
    static string Buttons(OwnBannerPost b) => string.Join(" ", b.Actions!.Select(a => a.Primary ? $"[{a.Label}*]" : $"[{a.Label}]"));

    [Fact]
    public void The_offer_names_the_release_and_gives_the_installer_or_the_page_or_the_steps()
    {
        var b = UpdateCards.Offer(Out());
        Assert.Equal(("Mantle v0.4.0 is out", "info", "[Download*] [Release page] [Later]"), (b.Title, b.Tone, Buttons(b)));
        Assert.Equal("A test release. This copy was installed with Mantle-Setup.exe. Download the new installer and run it: it asks Mantle to put Windows back and quit, installs the update and starts Mantle again.", b.Body);
        Assert.StartsWith("This copy", UpdateCards.Offer(Out() with { Name = "v0.4.0" }).Body, StringComparison.Ordinal);   // the tag is not said twice
        Assert.Equal("[Download*] [Later]", Buttons(UpdateCards.Offer(Out() with { Page = null })));
        b = UpdateCards.Offer(Out() with { Name = null, Download = null, DownloadWhy = "the release has two installers." });
        Assert.Equal("[Open release page*] [Later]", Buttons(b));
        Assert.Equal("This copy was installed with Mantle-Setup.exe, but Mantle cannot link the installer because the release has two installers. Open the release page to see the release on GitHub.", b.Body);
        b = UpdateCards.Offer(Out() with { Download = null, Page = null });
        Assert.Equal("[Later]", Buttons(b));
        Assert.EndsWith("because the v0.4.0 release has no Mantle-Setup.exe yet. To update by hand:", b.Body, StringComparison.Ordinal);
        Assert.Equal("1. Download Mantle-Setup.exe from the Mantle release page on GitHub\n2. Run it: it asks Mantle to put Windows back and quit, installs the update, and starts Mantle again.", b.Detail);
    }

    [Theory]
    [InlineData("later")]
    [InlineData("close")]
    public async Task Later_or_the_X_hides_the_offer_for_a_day_and_the_tray_brings_it_back(string press)
    {
        var r = new Rig();
        Assert.Null(r.B.TrayRow);
        Assert.Equal((false, "Mantle has not checked for updates yet"), r.B.ShowAgain());
        r.B.Show(Out());
        await r.Press(press);
        Assert.Null(r.Card);
        Assert.Equal("Update Mantle to v0.4.0…", r.B.TrayRow);
        r.Clock.Advance(UpdateBanners.LaterMs - 1);
        r.B.Show(Out());
        Assert.Null(r.Card);
        Assert.True(r.B.ShowAgain().Ok);
        Assert.NotNull(r.Card);
        await r.Press(press);
        r.B.Show(Out("v0.5.0"));   // another release is its own offer
        Assert.NotNull(r.Card);
        await r.Press(press);
        r.Clock.Advance(UpdateBanners.LaterMs);
        r.B.Show(Out("v0.5.0"));
        Assert.NotNull(r.Card);
        r.B.Show(new(UpdateStatus.Current, "Mantle is up to date"));   // the release is gone
        Assert.Null(r.Card);
        Assert.Null(r.B.TrayRow);
        Assert.Equal((false, "Mantle is up to date"), r.B.ShowAgain());
    }

    [Theory]
    [InlineData("https://example.com/a.exe", null, null)]
    [InlineData("https://example.com/a.exe", "no browser answered", "No browser answered. Open the link below in a browser yourself.")]
    [InlineData("http://example.com/a.exe", null, "The installer link is not a secure web link. Open the link below in a browser yourself.")]
    public async Task Download_opens_a_secure_link_then_waits_a_day_or_says_why_not(string link, string? open, string? body)
    {
        var r = new Rig { OpenSays = open };
        r.B.Show(Out() with { Download = link });
        await r.Press("download");
        Assert.Equal(link.StartsWith("https", StringComparison.Ordinal) ? 1 : 0, r.Opened.Count);
        if (body == null) { Assert.Null(r.Card); Assert.Equal("v0.4.0", r.Later.Kept.Tag); return; }
        Assert.Equal(("error", "Mantle could not open the download for v0.4.0", body, link), (r.Card!.Tone, r.Card.Title, r.Card.Body, r.Card.Detail));
        Assert.DoesNotContain(r.Log, l => l.Contains("example", StringComparison.Ordinal));
        r.B.Show(Out());                              // a check meanwhile leaves the reason up
        Assert.Equal("error", r.Card.Tone);
        await r.Press("ok");
        Assert.Null(r.Card);
        Assert.Null(r.Later.Kept.Tag);                // reading why it failed is not "Later"
    }

    [Fact]
    public async Task The_release_page_button_opens_the_page_and_a_failure_names_it()
    {
        var r = new Rig { OpenSays = "no browser answered" };
        r.B.Show(Out() with { Download = null });
        await r.Press("page");
        Assert.Equal("https://example.com/r", Assert.Single(r.Opened));
        Assert.Equal("Mantle could not open the release page for v0.4.0", r.Card!.Title);
    }

    [Fact]
    public async Task A_Later_that_could_not_be_kept_is_logged_and_the_offer_comes_back()
    {
        var r = new Rig();
        r.Later.Fails = "the disk is full";
        r.B.Show(Out());
        await r.Press("later");
        Assert.Contains(r.Log, l => l.Contains("comes back at the next check", StringComparison.Ordinal));
        r.B.Show(Out());
        Assert.NotNull(r.Card);
        r.B.Dispose();
        Assert.Null(r.Card);
        r.B.Show(Out());
        Assert.Null(r.Card);
    }
}
