using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Updates;
using Mantle.Core.Tests.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// The one card about updates (updates.test.js, updater-packaged.test.js): the words, the buttons, what each button does, and which
// card may take another one's place.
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
        /// "Update now" was called this often; it ends when a test says so.
        public int Updates;
        public TaskCompletionSource<string?> Under = new();
        /// The installer is here already, or runs.
        public bool Here;
        /// Cards that came up where none was.
        public int Came;
        public Rig()
        {
            B = new(Own, Later, u => { Opened.Add(u); return Task.FromResult(OpenSays); }, Clock, Log.Add, () => { Updates++; return Under.Task; }, () => Here);
            Own.OnChange(e => { if (e is { Type: OwnChange.Post, Update: false }) Came++; });
        }
        public OwnBanner? Card => Own.List().SingleOrDefault();
        public (string? Kind, string? Title) Up => (B.Posted, Card?.Title);
        public Task<OwnActResult> Press(string action) => Own.ActAsync(Card!.Id, action);
        public void Drawn() => Own.Drew(new[] { Card!.Id });
        public async Task End(string? why) { Under.SetResult(why); for (int i = 0; i < 10; i++) await Task.Yield(); }
    }

    static readonly UpdateRoad Asks = new(Can: true), Itself = new(Can: true, Auto: true), Waited = Itself with { Waited = true };
    static UpdateAfter Ended(UpdateOutcome kind, string? why = null) => new(kind, new("0123456789abcdef", "0.3.0", "0.4.0", "v0.4.0", 0), why);
    static readonly (string?, string?) None = (null, null), Fetching = ("fetching", "Mantle v0.4.0 is being downloaded"), NotUpdated = ("failed", "Mantle was not updated");

    /// On one thread, so what an "Update now" ends with is on the screen when End comes back.
    static void T(Func<Rig, Task> body) => HostLoop.Run(async (_, _) => await body(new Rig()));

    static UpdateView Out(string tag = "v0.4.0") => new(UpdateStatus.Available, $"Mantle {tag} is out", tag, "A test release",
        "https://example.com/a.exe", null, "https://example.com/r");
    static string Buttons(OwnBannerPost b) => string.Join(" ", b.Actions!.Select(a => a.Primary ? $"[{a.Label}*]" : $"[{a.Label}]"));

    [Fact]
    public void The_offer_names_the_release_and_gives_the_installer_or_the_page_or_the_steps()
    {
        var b = UpdateCards.Offer(Out());
        Assert.Equal(("Mantle v0.4.0 is out", "info", "[Download*] [Release page] [Later]"), (b.Title, b.Tone, Buttons(b)));
        Assert.Equal("A test release. Download Mantle-Setup.exe and run it. It closes Mantle, installs the new version and starts it again. If you run Mantle from another folder, quit that one first.", b.Body);
        Assert.StartsWith("Download Mantle-Setup.exe", UpdateCards.Offer(Out() with { Name = "v0.4.0" }).Body, StringComparison.Ordinal);   // the tag is not said twice
        Assert.Equal("[Download*] [Later]", Buttons(UpdateCards.Offer(Out() with { Page = null })));
        b = UpdateCards.Offer(Out() with { Name = null, Download = null, DownloadWhy = "the release has two installers." });
        Assert.Equal("[Open release page*] [Later]", Buttons(b));
        Assert.Equal("Mantle cannot link the installer because the release has two installers. Open the release page to see the release on GitHub.", b.Body);
        b = UpdateCards.Offer(Out() with { Download = null, Page = null });
        Assert.Equal("[Later]", Buttons(b));
        Assert.EndsWith("because the v0.4.0 release has no Mantle-Setup.exe yet. To update by hand:", b.Body, StringComparison.Ordinal);
        Assert.Equal("1. Download Mantle-Setup.exe from the Mantle release page on GitHub\n2. Run it. It closes Mantle, installs the new version and starts it again. If you run Mantle from another folder, quit that one first.", b.Detail);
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

    // ---- the words of the other cards

    [Theory]
    [InlineData(false, false, "Mantle v0.4.0 is out", "Mantle can install it now. It closes and starts again, which takes about a minute.")]
    [InlineData(true, false, "Mantle v0.4.0 is out", "Mantle installs it by itself when nobody is using the PC. It closes and starts again, which takes about a minute.")]
    [InlineData(true, true, "Mantle v0.4.0 is ready to install", "It has waited 3 days for a moment when nobody uses the PC. It closes Mantle and starts it again, which takes about a minute.")]
    public void A_release_Mantle_can_install_has_Update_now_and_says_when_it_goes_by_itself(bool auto, bool waited, string title, string body)
    {
        var b = UpdateCards.Install(Out(), auto, waited);
        Assert.Equal((title, body, null, "info", null), (b.Title, b.Body, b.Detail, b.Tone, b.LifeMs));
        Assert.Equal("[Update now*] [What's new] [Later]", Buttons(b));
        Assert.Equal("[Update now*] [Later]", Buttons(UpdateCards.Install(Out() with { Page = null }, auto, waited)));
    }

    [Fact]
    public void What_became_of_an_update_is_said_in_plain_words()
    {
        static (string?, string?, string?, string?, string, int?) All(OwnBannerPost b) => (b.Title, b.Body, b.Detail, b.Tone, Buttons(b), b.LifeMs);
        Assert.Equal(("Mantle v0.4.0 is being downloaded", "Mantle closes when it is done and starts again.", null, "info", "", null), All(UpdateCards.Fetching("v0.4.0")));
        Assert.Equal(("Mantle was updated to 0.4.0", "", null, "ok", "[What's new] [OK]", 15_000), All(UpdateCards.Updated("0.4.0")));
        Assert.Equal(("Mantle 0.4.0 did not start", "0.3.0 was put back and works as before. Mantle does not try this version by itself again.", null, "error", "[OK]", null),
            All(UpdateCards.RolledBack("0.3.0", "0.4.0")));
        Assert.Equal(("Mantle 0.4.0 did not start", "0.3.0 could not be put back: a file is in use. To install Mantle by hand:",
            "1. Download Mantle-Setup.exe from the release page: https://example.com/all\n2. Run it. It closes Mantle, installs the new version and starts it again. If you run Mantle from another folder, quit that one first.",
            "error", "[OK]", null), All(UpdateCards.Broken("0.3.0", "0.4.0", "a file is in use.", "https://example.com/all")));
        Assert.Equal(("Mantle could not open the release page for v0.4.0", "No browser answered. Open the link below in a browser yourself.", "https://example.com/r", "error", "[OK]", null),
            All(UpdateCards.LinkFailed(false, "v0.4.0", "no browser answered", "https://example.com/r")));
        Assert.StartsWith("A test release. Mantle did not install it by itself: it did not start. Download Mantle-Setup.exe and run it.", UpdateCards.Offer(Out(), "it did not start.").Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Mantle was not updated: the disk is full", "The disk is full.")]
    [InlineData("Mantle is up to date (v0.4.0)", "Mantle is up to date (v0.4.0).")]
    [InlineData("Update checks are turned off.", "Update checks are turned off.")]
    public void A_failure_gives_its_reason_and_says_only_once_that_nothing_was_updated(string why, string body)
    {
        var b = UpdateCards.Failed(why);
        Assert.Equal(("Mantle was not updated", body, "error", "[OK]", null), (b.Title, b.Body, b.Tone, Buttons(b), b.LifeMs));
    }

    // ---- which one comes by itself, and "Later"

    public static TheoryData<string, UpdateRoad> Roads => new()
    {
        { "offer", new() }, { "offer", new(Auto: true, ByHand: "it did not start") }, { "install", Asks }, { "waited", Waited },
        { "offer", Waited with { Held = UpdateMoment.SmartControlOn } },
    };

    [Theory]
    [MemberData(nameof(Roads))]
    public async Task Later_is_a_day_for_every_card_that_offers_something_and_then_the_card_comes_back_once(string kind, UpdateRoad road)
    {
        var r = new Rig();
        r.B.Show(Out(), road: road);
        Assert.Equal(kind, r.B.Posted);
        await r.Press("later");
        Assert.Equal(("v0.4.0", 1_000_000 + 86_400_000d), r.Later.Kept);
        r.Clock.Advance(UpdateBanners.LaterMs - 1);
        r.B.Show(Out(), road: road);
        Assert.Equal((None, 1), (r.Up, r.Came));
        r.Clock.Advance(1);
        r.B.Show(Out(), road: road);
        r.B.Show(Out(), road: road);
        Assert.Equal((kind, 2), (r.B.Posted, r.Came));
    }

    [Fact]
    public void Installing_by_itself_no_card_comes_until_the_installer_has_waited_for_days()
    {
        var r = new Rig();
        r.B.Show(Out(), road: Itself);
        r.B.Show(Out(), asked: true, road: Itself);
        Assert.Equal((None, "Update Mantle to v0.4.0…"), (r.Up, r.B.TrayRow));
        r.B.Show(Out(), road: Waited);
        Assert.Equal(("waited", "Mantle v0.4.0 is ready to install"), r.Up);
        r.B.Show(Out("v0.5.0"), road: Itself);   // a newer one, which has not waited
        Assert.Equal(None, r.Up);
    }

    [Fact]
    public void What_does_not_pass_by_itself_is_a_download_by_hand_and_no_card_comes_earlier_for_it()
    {
        var r = new Rig();
        var held = Itself with { Held = UpdateMoment.SmartControlOn };
        r.B.Show(Out(), road: held);
        Assert.Equal(None, r.Up);
        Assert.True(r.B.ShowAgain(held).Ok);
        r.B.Show(Out(), road: held);                 // the tray's card stays through a look
        Assert.Equal(("offer", "Mantle v0.4.0 is out"), r.Up);
        Assert.StartsWith("A test release. Mantle did not install it by itself: " + UpdateMoment.SmartControlOn + ". Download Mantle-Setup.exe and run it.", r.Card!.Body, StringComparison.Ordinal);
        r.B.Show(Out(), road: Itself);               // switched off in Windows: Mantle goes on by itself
        Assert.Equal(None, r.Up);
    }

    [Fact]
    public async Task The_trays_card_stays_through_a_look_also_when_Mantle_installs_by_itself()
    {
        var r = new Rig();
        r.B.Show(Out(), road: Itself);
        Assert.True(r.B.ShowAgain().Ok);
        r.B.Show(Out(), road: Itself);
        Assert.Equal(("install", "Mantle v0.4.0 is out"), r.Up);
        r.B.Show(Out(), road: Waited);
        Assert.Equal("waited", r.B.Posted);
        await r.Press("later");
        r.B.Show(Out(), road: Itself);
        Assert.Equal(None, r.Up);
        r.B.ShowAgain(Asks);
        Assert.StartsWith("Mantle can install it now.", r.Card!.Body, StringComparison.Ordinal);
        r.B.Off();
        Assert.Equal((None, null), (r.Up, r.B.TrayRow));
    }

    // ---- "Update now"

    [Fact]
    public void Update_now_turns_the_card_into_the_download_at_once_and_pressed_twice_it_is_one_update() => T(async r =>
    {
        r.B.Show(Out(), road: Asks);
        var (first, second) = (r.Press("update"), r.Press("update"));
        Assert.True(first.IsCompletedSuccessfully);   // the download still runs
        Assert.Equal(new OwnActResult(true, true, null), await first);
        Assert.False((await second).Ok);
        Assert.Equal((Fetching, 1, 1), (r.Up, r.Updates, r.Came));
        Assert.Empty(r.Card!.Actions);
        Assert.Equal((true, null), r.B.ShowAgain());   // the tray does not offer it a second time
        Assert.Equal(Fetching, r.Up);
        await r.End(null);
        Assert.Equal(Fetching, r.Up);                  // the installer runs, and Mantle closes
        r.B.Failed("the installer was started, but it did not close Mantle");
        Assert.Equal((NotUpdated, "The installer was started, but it did not close Mantle."), (r.Up, r.Card!.Body));
        await r.Press("ok");
        r.B.Failed("said twice");
        Assert.Equal(None, r.Up);
    });

    [Fact]
    public void With_the_installer_here_the_card_goes_and_a_refusal_comes_back_on_one() => T(async r =>
    {
        r.Here = true;
        r.B.Show(Out(), road: Waited);
        Assert.Equal(new OwnActResult(true, false, null), await r.Press("update"));
        Assert.Equal(None, r.Up);
        Assert.Equal((false, "Mantle v0.4.0 is being installed"), r.B.ShowAgain());
        await r.End("Mantle was not updated: the screen is being recorded");
        Assert.Equal((NotUpdated, "The screen is being recorded."), (r.Up, r.Card!.Body));
        r.Under = new();
        r.Under.SetResult("Mantle was not updated: the screen is being recorded");
        r.B.ShowAgain(Waited);
        Assert.True((await r.Press("update")).Keep);   // refused before the press was answered: the reason is not taken away with the card
        Assert.Equal((NotUpdated, 2), (r.Up, r.Updates));
    });

    [Fact]
    public void An_update_that_breaks_says_so_without_the_faults_own_text() => T(async r =>
    {
        r.B.Show(Out(), road: Asks);
        r.Under.SetException(new InvalidOperationException(@"X:\secret"));
        await r.Press("update");
        for (int i = 0; i < 10; i++) await Task.Yield();
        Assert.Equal((NotUpdated, "Something went wrong inside Mantle."), (r.Up, r.Card!.Body));
        Assert.DoesNotContain("secret", Assert.Single(r.Log));
    });

    static readonly UpdateView Current = new(UpdateStatus.Current, "Mantle is up to date"), NoAnswer = new(UpdateStatus.Error, "no internet connection");

    static void Looks(Rig r)
    {
        r.B.Show(Out(), road: Asks);
        r.B.Show(Out("v0.5.0"), road: Waited);
        r.B.Show(Out(), asked: true, road: Asks);
        r.B.Show(NoAnswer);
        r.B.Show(Current, asked: true);
        r.B.Off();
    }

    [Fact]
    public void The_download_and_what_went_wrong_stay_whatever_a_look_finds() => T(async r =>
    {
        r.B.Show(Out(), road: Asks);
        await r.Press("update");
        Looks(r);
        Assert.Equal(Fetching, r.Up);
        await r.Press("close");
        Looks(r);
        Assert.Equal(None, r.Up);                      // closed: no second offer while it goes on
        await r.End("Mantle was not updated: the disk is full");
        Looks(r);
        Assert.Equal((NotUpdated, "The disk is full."), (r.Up, r.Card!.Body));
        await r.Press("ok");
        Assert.Null(r.Later.Kept.Tag);                 // reading it is not "Later"
        r.B.Show(Out(), road: Asks);
        Assert.Equal("install", r.B.Posted);
        foreach (var kind in new[] { UpdateOutcome.RolledBack, UpdateOutcome.Broken })
        {
            r.B.After(Ended(kind, "a file is in use"), new());
            var up = r.Up;
            Looks(r);
            Assert.Equal((up, "Mantle 0.4.0 did not start"), (r.Up, r.Card!.Title));
            await r.Press("ok");
            Assert.Equal(None, r.Up);
        }
    });

    // ---- after an update

    [Fact]
    public async Task Updated_never_takes_the_place_of_something_that_went_wrong()
    {
        var r = new Rig { OpenSays = "no browser answered" };
        r.B.Show(Out());
        await r.Press("download");
        r.B.After(Ended(UpdateOutcome.Updated), new());
        Assert.Equal("link-failed", r.B.Posted);
        r.B.After(Ended(UpdateOutcome.RolledBack), new());
        r.B.After(Ended(UpdateOutcome.Updated), new());
        Assert.Equal("rolled-back", r.B.Posted);
        r.B.After(Ended(UpdateOutcome.Broken), new());
        Assert.Equal("0.3.0 could not be put back: no reason was given. To install Mantle by hand:", r.Card!.Body);
        Assert.Contains("the release page: https://github.com/atlas-studio-software/mantle/releases\n", r.Card.Detail);
        r.B.After(Ended(UpdateOutcome.Updated), new());
        Assert.Equal("broken", r.B.Posted);
    }

    [Theory]
    [InlineData(UpdateOutcome.Nothing)]
    [InlineData(UpdateOutcome.Waiting)]
    [InlineData(UpdateOutcome.Refused)]
    [InlineData(UpdateOutcome.CutOff)]
    public void An_installer_that_changed_nothing_has_no_card(UpdateOutcome kind)
    {
        var r = new Rig();
        r.B.After(Ended(kind, "a file is in use"), new());
        Assert.Equal((None, 0), (r.Up, r.Came));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ok")]
    [InlineData("close")]
    public async Task Updated_goes_fifteen_seconds_after_it_was_drawn_or_when_read_and_an_offer_is_next(string? press)
    {
        var r = new Rig();
        r.B.After(Ended(UpdateOutcome.Updated), new());
        r.Clock.Advance(3_600_000);                    // held back, as in a game: its time has not begun
        r.B.Show(Out("v0.5.0"), road: Asks);
        Assert.Equal(("updated", "Mantle was updated to 0.4.0"), r.Up);
        r.Drawn();
        r.Clock.Advance(UpdateCards.UpdatedMs - 1);
        Assert.Equal("updated", r.B.Posted);
        if (press is null) r.Clock.Advance(1); else await r.Press(press);
        Assert.Equal(("install", "Mantle v0.5.0 is out"), r.Up);
        Assert.Null(r.Later.Kept.Tag);
        r.Clock.Advance(UpdateCards.UpdatedMs);
        Assert.Equal(("install", 0), (r.B.Posted, r.Clock.Pending));   // the time of the card before it is over
    }

    // ---- "What's new"

    [Fact]
    public async Task Whats_new_after_an_update_opens_that_releases_page_in_Mantles_own_repository()
    {
        const string page = "https://github.com/atlas-studio-software/mantle/releases/tag/v0.4.0";
        var r = new Rig();
        r.B.Show(Out("v0.5.0"), road: Itself);
        r.B.After(Ended(UpdateOutcome.Updated), new());
        await r.Press("page");
        Assert.Equal((page, None), (Assert.Single(r.Opened), r.Up));
        r.OpenSays = "no browser answered";
        r.B.After(Ended(UpdateOutcome.Updated), new());
        r.Drawn();
        await r.Press("page");
        Assert.Equal((("link-failed", "Mantle could not open the release page for v0.4.0"), page), (r.Up, r.Card!.Detail));
        r.Clock.Advance(UpdateCards.UpdatedMs);        // "updated" is gone, and its time with it
        Assert.Equal("link-failed", r.B.Posted);
        r = new Rig();
        r.B.After(Ended(UpdateOutcome.Updated), new(Web: "http://127.0.0.1:1"));
        await r.Press("page");
        Assert.Empty(r.Opened);
        Assert.Equal("The release page link is not a secure web link. Open the link below in a browser yourself.", r.Card!.Body);
    }

    [Fact]
    public async Task Whats_new_on_an_offer_leaves_Update_now_up_and_opens_only_a_secure_page()
    {
        var r = new Rig();
        r.B.Show(Out(), road: Asks);
        Assert.True((await r.Press("page")).Keep);
        Assert.Equal(("https://example.com/r", "install", null), (Assert.Single(r.Opened), r.B.Posted, r.Later.Kept.Tag));
        foreach (string bad in new[] { "http://example.com/r", "file:///X:/r", "https://example.com/r x", "mantle:r" })
        {
            r = new Rig();
            r.B.Show(Out() with { Page = bad }, road: Asks);
            await r.Press("page");
            Assert.Equal((0, "link-failed"), (r.Opened.Count, r.B.Posted));
        }
    }
}
