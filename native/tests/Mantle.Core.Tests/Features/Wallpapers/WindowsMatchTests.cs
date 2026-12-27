using System;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WindowsMatchTests
{
    const string Still = @"C:\shared\still-1.jpg", Photo = @"C:\walls\photo.webp";
    static DesktopPick Pick(string type, string? file) => new("x", type, "A title", file);
    static WindowsPicture Shows(string? file, string fit = "fill") => new(true, file, fit);

    [Fact]
    public void A_picture_is_set_as_itself_and_the_rest_as_the_still()
    {
        WindowsMatch wall = new(false), door = new(true);
        Assert.Equal(Photo, wall.Target(Pick("picture", Photo), Still));
        Assert.Equal(Still, door.Target(Pick("picture", Photo), Still));       // the lock screen cannot read .webp
        Assert.Equal(@"C:\walls\a.PNG", door.Target(Pick("builtin", @"C:\walls\a.PNG"), Still));
        foreach (var p in new[] { Pick("video", @"C:\walls\a.mp4"), Pick("gif", @"C:\walls\a.gif"), Pick("web", null), Pick("picture", @"C:\walls\a.avif") })
            Assert.Equal((Still, Still), (wall.Target(p, Still), door.Target(p, Still)));
        Assert.Null(wall.Target(Pick("video", "a.mp4"), null));
        Assert.Null(wall.Plan(null, () => throw new InvalidOperationException()));
    }

    [Fact]
    public void Windows_is_read_first_and_set_once()
    {
        var m = new WindowsMatch(false);
        int reads = 0;
        Assert.Equal(Still, m.Plan(Still, () => { reads++; return Shows(@"C:\other.jpg"); }));
        m.Done(Still, true, note: "its fit stays Fit");
        Assert.Equal(new MatchState(true, "Windows' wallpaper matches (its fit stays Fit)"), m.State);
        Assert.Null(m.Plan(Still.ToUpperInvariant(), () => { reads++; return Shows(null); }));
        Assert.Equal(1, reads);

        var fresh = new WindowsMatch(false);
        Assert.Null(fresh.Plan(Still, () => Shows(Still.ToUpperInvariant())));
        Assert.Equal("Windows' wallpaper matches", fresh.State.Text);
        Assert.Equal(Still, new WindowsMatch(false).Plan(Still, () => Shows(Still, "tile")));   // the same file, another fit
        Assert.Null(new WindowsMatch(false).Plan(Still, () => Shows(Still, "")));
        Assert.Equal(Still, new WindowsMatch(false).Plan(Still, () => throw new Exception("no answer")));
        var door = new WindowsMatch(true);
        Assert.Null(door.Plan(Still, () => Shows(Still, "whatever")));
        Assert.Equal("The lock screen matches", door.State.Text);
    }

    [Fact]
    public void A_failure_says_its_reason_and_is_tried_again()
    {
        var m = new WindowsMatch(true);
        Assert.Equal(Still, m.Plan(Still, () => Shows(null)));
        m.Done(Still, false, "a policy forbids it");
        Assert.Equal(new MatchState(false, "The lock screen was not changed", "a policy forbids it"), m.State);
        Assert.Equal(Still, m.Plan(Still, () => Shows(null)));
        m.Done(Still, false);
        Assert.Equal("Windows gave no reason", m.State.Reason);
        Assert.Null(m.Plan(Still, null));
        Assert.Equal(new MatchState(false, "The lock screen was not changed", "this Mantle has no way to reach the lock screen"), m.State);
    }

    [Fact]
    public void A_test_run_plans_nothing_and_does_not_even_read()
    {
        foreach (var (door, text) in new[] { (false, "Test run: Windows' wallpaper is left alone"), (true, "Test run: the lock screen is left alone") }) {
            var m = new WindowsMatch(door);
            Assert.Null(m.Plan(Still, () => throw new InvalidOperationException("read"), "Test run"));
            Assert.Equal(new MatchState(null, text), m.State);
        }
    }
}
