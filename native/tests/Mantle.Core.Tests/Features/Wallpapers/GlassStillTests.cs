using System;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class GlassStillTests
{
    static readonly GlassHas Has = new(GlassFrom.Player, "k1", "a");
    static readonly GlassRect Display = new(0, 0, 1920, 1080);

    static GlassChoice Choose(PlayerStill p, GlassHas? has = null, string? id = "a", bool ok = true, (string, string)? shared = null, bool windows = false)
        => GlassStill.Choose(p, "why", has, id, ok, shared, windows);

    [Fact]
    public void The_player_is_asked_once_a_second_or_when_the_wallpaper_changes()
    {
        var ok = new GlassChoice(GlassFrom.Player);
        Assert.True(GlassStill.AskAgain(false, TimeSpan.Zero, null));
        Assert.False(GlassStill.AskAgain(false, TimeSpan.FromMilliseconds(999), ok));
        Assert.True(GlassStill.AskAgain(false, GlassStill.Recheck, ok));
        Assert.True(GlassStill.AskAgain(true, TimeSpan.Zero, ok));
        Assert.False(GlassStill.AskAgain(false, TimeSpan.Zero, Choose(PlayerStill.Unreadable)));   // it stays unreadable for that second
        Assert.True(GlassStill.AskAgain(false, TimeSpan.Zero, Choose(PlayerStill.Loading)));
        static WallpaperState S(string id, bool good, string why) => new(good, id, "T", false, why, true, "");
        Assert.NotEqual(GlassStill.Signature(S("a", true, "loading")), GlassStill.Signature(S("a", true, "playing")));
        Assert.NotEqual(GlassStill.Signature(S("a", true, "")), GlassStill.Signature(S("a", false, "")));
        Assert.NotEqual(GlassStill.Signature(S("a", false, "x")), GlassStill.Signature(S("a", false, "y")));
        Assert.Equal("none", GlassStill.Signature(null));
    }

    [Fact]
    public void A_drawn_frame_is_used_and_an_unreadable_one_drops_the_old()
    {
        Assert.Equal(GlassFrom.Player, Choose(PlayerStill.Drawn, Has).From);
        Assert.Equal(GlassFrom.Kept, Choose(PlayerStill.Same, Has).From);
        Assert.Equal(new GlassChoice(GlassFrom.Nothing, "why", Capture: true, Drop: true), Choose(PlayerStill.Unreadable, Has, shared: ("a", "k2"), windows: true));
    }

    [Fact]
    public void Loading_keeps_only_the_same_wallpapers_picture()
    {
        Assert.Equal(GlassFrom.Kept, Choose(PlayerStill.Loading, Has).From);
        Assert.Equal(new GlassChoice(GlassFrom.Nothing, "why", Again: true), Choose(PlayerStill.Loading, Has, id: "b", shared: ("a", "k2"), windows: true));
        Assert.Equal(GlassFrom.Shared, Choose(PlayerStill.Loading, Has, id: "b", shared: ("b", "k2")).From);
        Assert.Equal(GlassFrom.Kept, Choose(PlayerStill.Loading, new(GlassFrom.Shared, "k2", "b"), id: "b", shared: ("b", "k2")).From);
    }

    [Fact]
    public void With_nothing_drawn_the_last_then_the_shared_then_windows()
    {
        Assert.Equal(GlassFrom.Kept, Choose(PlayerStill.None, Has, windows: true).From);   // unloaded for a game
        Assert.Equal(GlassFrom.Shared, Choose(PlayerStill.None, Has, ok: false, shared: ("a", "k2"), windows: true).From);
        Assert.Equal(GlassFrom.Windows, Choose(PlayerStill.None, Has, id: null, shared: ("a", "k2"), windows: true).From);
        Assert.Equal(new GlassChoice(GlassFrom.Nothing, "there is no wallpaper picture: why, and no picture of Windows' wallpaper has been taken", Drop: true),
            Choose(PlayerStill.None, Has, id: null));
    }

    [Fact]
    public void A_cut_lies_exactly_under_its_rectangle()
    {
        var c = GlassStill.Cut(new(260, 300, 1400, 78), Display, 768, 432, out string why)!;
        Assert.Equal((560, 31, false, ""), (c.W, c.H, c.Whole, why));
        Assert.Equal((104.0, 120.0, 560.0), (c.SrcX, c.SrcY, Math.Round(c.SrcW, 6)));
        Assert.True(GlassStill.Cut(Display, Display, 768, 432, out _)!.Whole);
        Assert.False(GlassStill.Cut(Display, Display, 768, 432, out _, scale: 1)!.Whole);
        Assert.Equal((1920, 1080), (GlassStill.Cut(Display, Display, 768, 432, out _, scale: 1)!.W, GlassStill.Cut(Display, Display, 768, 432, out _, scale: 1)!.H));
        var strip = GlassStill.Strip(Display, 1.25);
        var s = GlassStill.Cut(strip, Display, 768, 432, out _)!;
        Assert.Equal((35, 768, 14), (strip.H, s.W, s.H));
    }

    [Fact]
    public void Past_the_edge_it_is_clipped_or_padded_and_off_the_display_refused()
    {
        var small = new GlassRect(0, 0, 100, 100);
        Assert.Equal(new GlassRect(0, 90, 15, 10), GlassStill.Cut(new(-5, 90, 20, 20), small, 100, 100, out _)!.Covers);
        var padded = GlassStill.Cut(new(-5, 90, 20, 20), small, 100, 100, out _, pad: true)!;
        Assert.Equal((new GlassRect(-5, 90, 20, 20), -5.0, 20), (padded.Covers, padded.SrcX, padded.W));
        foreach (bool pad in new[] { false, true }) {
            Assert.Null(GlassStill.Cut(new(1920, 0, 300, 40), Display, 768, 432, out string off, pad: pad));
            Assert.Equal("the rectangle 1920,0 300x40 is not on the display the wallpaper covers (0,0 1920x1080)", off);
        }
        Assert.Null(GlassStill.Cut(new(0, 0, 0, 5), Display, 768, 432, out string empty));
        Assert.Equal("there is no rectangle to cut the wallpaper to", empty);
    }

    [Fact]
    public void Grow_is_whole_physical_pixels_and_place_is_a_share_of_the_window()
    {
        Assert.Equal(new GlassRect(240, 983, 1440, 100), GlassStill.Grow(new(260, 1003, 1400, 60), 16, 1.25));
        Assert.Equal((-0.025, -0.1, 1.1, 1.2), GlassStill.PlaceAt(new(95, 90, 220, 120), new(100, 100, 200, 100)));
        Assert.Null(GlassStill.PlaceAt(new(0, 0, 1, 1), new(0, 0, 0, 5)));
    }
}
