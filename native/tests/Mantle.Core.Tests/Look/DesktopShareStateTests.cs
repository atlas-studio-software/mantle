using System.Collections.Generic;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// The words Settings, Colors shows about the shared wallpaper (lib/look-desktop.js state()).
public class DesktopShareStateTests
{
    static readonly DesktopPick Lake = new("a1", "picture", "Lake", @"X:\lib\lake.jpg");
    static DesktopOutcome Ok(string what = "published", double? rev = 7) => new(what, rev, null, @"X:\look\still-a.jpg");

    static (DesktopShareState S, List<JsonObject> Told) Make() { var told = new List<JsonObject>(); return (new DesktopShareState(told.Add), told); }
    static string? T(JsonObject v, string part, string key = "text") => (string?)v[part]![key];

    [Fact]
    public void A_shared_wallpaper_is_named_with_its_rev_and_its_second_choice()
    {
        var (s, told) = Make();
        Assert.Equal("Not shared yet: Mantle is reading its wallpaper", T(s.View(), "desktop"));
        s.Shared(Lake, Ok());
        Assert.Equal("Shared with Helm and Quartz: \"Lake\" (rev 7)", T(told[^1], "desktop"));
        Assert.True((bool)told[^1]["desktop"]!["ok"]!);
        Assert.Equal(("a1", "Lake", "picture"), (T(told[^1], "desktop", "id"), T(told[^1], "desktop", "title"), T(told[^1], "desktop", "type")));
        s.Shared(Lake, Ok(rev: 8), "the video could not be drawn, so its thumbnail was used");
        Assert.Equal("Shared with Helm and Quartz: \"Lake\" (rev 8); the video could not be drawn, so its thumbnail was used", T(told[^1], "desktop"));
        s.Shared(Lake, Ok("adopted", 8));
        Assert.Equal("Shared with Helm and Quartz: \"Lake\" (rev 8)", T(told[^1], "desktop"));
        int n = told.Count;
        s.Shared(Lake, new DesktopOutcome("same", null, null, @"X:\look\still-a.jpg"));   // nothing moved: nothing is told
        s.Shared(Lake, Ok("adopted", 8));
        Assert.Equal(n, told.Count);
    }

    [Fact]
    public void Each_way_of_not_sharing_has_its_own_words_and_a_reason_without_a_path()
    {
        var (s, told) = Make();
        void Is(string text, string? reasonHas)
        {
            var d = told[^1]["desktop"]!;
            Assert.False((bool)d["ok"]!);
            Assert.Equal(text, (string?)d["text"]);
            if (reasonHas != null) Assert.Contains(reasonHas, (string?)d["reason"]);
            Assert.DoesNotContain(@"X:\", d.ToJsonString().Replace(@"\\", @"\"));
        }
        s.Shared(Lake, new DesktopOutcome("published", 3, @"could not decode X:\lib\lake.jpg", null));
        Is("Not shared: Mantle has no picture of \"Lake\"", "could not decode");
        s.Shared(Lake, new DesktopOutcome("failed", null, "the disk is full", @"X:\look\still-a.jpg"));
        Is("Not shared: \"Lake\" could not be written to the shared look file", "the disk is full");
        s.Shared(null, new DesktopOutcome("published", 4, "Windows shows a plain colour, not a picture", null));
        Is("Not shared: no Mantle wallpaper is chosen", "plain colour");
        s.Shared(Lake, new DesktopOutcome("failed", null, "the desktop record check failed (IOException: busy)", null) { Threw = true });
        Is("Not shared: publishing the wallpaper failed", "busy");
        s.NotStarted("the library is broken");
        Is("Not shared: the publisher did not start", "the library is broken");
        foreach (var part in new[] { "windows", "lock" }) {
            Assert.False((bool)told[^1][part]!["ok"]!);
            Assert.Equal("the library is broken", T(told[^1], part, "reason"));
        }
    }

    [Fact]
    public void Waiting_covers_the_words_and_the_same_wallpaper_brings_them_back()
    {
        var (s, told) = Make();
        s.Shared(Lake, Ok());
        s.Waiting("Waiting for \"Waves\" to start playing before sharing it");
        Assert.Equal("Waiting for \"Waves\" to start playing before sharing it", T(told[^1], "desktop"));
        Assert.Null(told[^1]["desktop"]!["ok"]);
        s.Shared(Lake, new DesktopOutcome("same", null, null, @"X:\look\still-a.jpg"));
        Assert.Equal("Shared with Helm and Quartz: \"Lake\" (rev 7)", T(told[^1], "desktop"));
    }

    [Fact]
    public void A_game_keeps_the_record_says_so_once_and_the_wake_takes_it_back()
    {
        var (s, told) = Make();
        s.Rest(true);
        Assert.DoesNotContain("game", T(s.View(), "desktop"));   // nothing was shared, so nothing is kept
        s.Shared(Lake, Ok());
        string plain = T(told[^1], "desktop")!;
        s.Rest(true);
        s.Rest(true);
        s.Shared(Lake, new DesktopOutcome("kept", null, "it rests", null));
        Assert.Equal(plain + "; kept while a game runs", T(told[^1], "desktop"));
        s.Shared(Lake, new DesktopOutcome("same", null, null, @"X:\look\still-a.jpg"));
        Assert.Equal(plain, T(told[^1], "desktop"));
    }

    [Fact]
    public void Windows_and_the_lock_screen_carry_their_own_state_and_Windows_own_picture_matches_nothing()
    {
        var (s, told) = Make();
        s.Shared(Lake, Ok());
        s.Windows(new MatchState(true, "Windows' wallpaper matches"), new MatchState(false, "The lock screen was not changed", @"X:\a\b.jpg is locked"));
        Assert.Equal("Windows' wallpaper matches", T(told[^1], "windows"));
        Assert.Equal("The lock screen was not changed", T(told[^1], "lock"));
        Assert.DoesNotContain(@"X:", T(told[^1], "lock", "reason"));
        int n = told.Count;
        s.Windows(new MatchState(null, ""), new MatchState(null, ""));
        Assert.Equal(n, told.Count);
        s.Shared(new DesktopPick("windows:0123", "picture", "Windows wallpaper", @"X:\w.jpg"), Ok(rev: 9));
        s.Windows(new MatchState(true, "Windows' wallpaper matches"), new MatchState(true, "The lock screen matches"));
        Assert.Equal("Windows' own wallpaper is the one shared", T(s.View(), "windows"));
        Assert.Equal("The lock screen is left as it is", T(s.View(), "lock"));
    }
}
