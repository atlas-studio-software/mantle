using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers.Web;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// The CPU and memory figures and the pointer, against a clock the test moves.
public class WebWallFeedsTests
{
    readonly ManualScheduler _h = new();
    readonly List<string> _told = new();
    (int, int)? _at;
    int _reads, _looks;
    WebWallFeeds Make() => new(_h.Delay, () => "s" + _reads++, () => { _looks++; return _at; });

    [Fact]
    public void The_figures_come_once_a_second_from_the_first_second_on()
    {
        var f = Make();
        f.Run(_told.Add, null);
        Assert.Empty(_told);
        _h.Advance(999);
        Assert.Empty(_told);
        _h.Advance(2002);
        Assert.Equal(new[] { "s1", "s2", "s3" }, _told);   // s0 was only the CPU's start
        Assert.Equal(0, _looks);
        f.Stop();
        _h.Advance(5000);
        Assert.Equal(3, _told.Count);
    }

    [Fact]
    public void The_pointer_is_told_when_it_moved_and_is_on_the_wallpaper()
    {
        var f = Make();
        f.Run(null, (x, y) => _told.Add($"{x} {y}"));
        _h.Advance(1000);
        Assert.Empty(_told);
        Assert.InRange(_looks, 14, 16);
        _at = (1, 2); _h.Advance(1000);
        _at = null; _h.Advance(200);
        _at = (1, 2); _h.Advance(200);
        _at = (1, 3); _h.Advance(200);
        Assert.Equal(new[] { "1 2", "1 3" }, _told);
        Assert.Equal(0, _reads);
        f.Run(null, (x, y) => _told.Add($"{x} {y}"));   // a page loaded again is told where it is at once
        _h.Advance(70);
        Assert.Equal(3, _told.Count);
        f.Run(null, null);
        int looks = _looks;
        _h.Advance(1000);
        Assert.Equal(looks, _looks);
    }

    [Theory]
    [InlineData(100, 50, 1.0, 100, 50)]
    [InlineData(150, 75, 1.5, 100, 50)]
    [InlineData(0, 0, 1.0, 0, 0)]
    public void A_point_is_in_the_pages_own_pixels(int x, int y, double scale, int wx, int wy) => Assert.Equal((wx, wy), WebWallFeeds.At(x, y, 0, 0, 1920, 1080, scale));

    [Fact]
    public void Off_the_wallpaper_is_nowhere()
    {
        Assert.Equal((5, 6), WebWallFeeds.At(-1915, 6, -1920, 0, 1920, 1080, 1));
        foreach (var (x, y) in new[] { (-1, 5), (5, -1), (1920, 5), (5, 1080) }) Assert.Null(WebWallFeeds.At(x, y, 0, 0, 1920, 1080, 1));
        Assert.Null(WebWallFeeds.At(1, 1, 0, 0, 10, 10, 0));
    }

    [Fact]
    public void The_figures_have_Livelys_names_in_its_order_and_what_Mantle_does_not_know_is_nought()
    {
        string s = WebWallMachine.Json(" A CPU  ", "", "Wi-Fi", 12.345, 4UL << 30, 12UL << 30);
        Assert.Equal("""{"NameCpu":"A CPU","NameGpu":"GPU","NameNetCard":"Wi-Fi","CurrentCpu":12.3,"CurrentGpu3D":0,"CurrentRamAvail":4096,"CurrentNetUp":0,"CurrentNetDown":0,"TotalRam":12288}""", s);
        Assert.Contains("\"NameCpu\":\"CPU\"", WebWallMachine.Json(" ", "g", "n", 0, 0, 0));
    }

    [Fact]
    public void This_PC_gives_figures()
    {
        var m = new WebWallMachine();
        m.Read();
        var o = (JsonObject)JsonNode.Parse(m.Read())!;
        Assert.Equal(9, o.Count);
        Assert.InRange((double)o["CurrentCpu"]!, 0, 100);
        Assert.InRange((double)o["CurrentRamAvail"]!, 1, (double)o["TotalRam"]!);
        Assert.All(new[] { "NameCpu", "NameGpu", "NameNetCard" }, n => Assert.NotEqual("", (string)o[n]!));
    }
}
