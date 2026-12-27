using Mantle.Core.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Kit;

// TM-008..: the numbers as ui/taskmgr/taskmgr.js writes them (fmt.*, failWords), and its menu keys.
public class FmtMenuTests
{
    private const double MB = 1048576;

    [Fact]
    public void Numbers_read_as_electron_writes_them()
    {
        Assert.Equal("12,346", Fmt.Num(12345.5));
        Assert.Equal(new[] { "0%", "0%", "3.2%", "10%", "47%" }, new[] { Fmt.Pct(-1), Fmt.Pct(0), Fmt.Pct(3.24), Fmt.Pct(10), Fmt.Pct(47.4) });
        Assert.Equal("3%", Fmt.Pct0(3.2));
        Assert.Equal("1,234.5 MB", Fmt.Mb(1234.5 * MB));
        Assert.Equal("1,235 MB", Fmt.MbWhole(1234.5 * MB));
        Assert.Equal("11.7 GB", Fmt.Gb(11.7 * 1024 * MB));
        Assert.Equal("1,024 K", Fmt.Kb(MB));
        Assert.Equal(new[] { "0 MB/s", "0.1 MB/s", "12.0 MB/s" }, new[] { Fmt.Rate(0.04 * MB), Fmt.Rate(0.05 * MB), Fmt.Rate(12 * MB) });
        Assert.Equal(new[] { "0 Mbps", "8.0 Mbps" }, new[] { Fmt.Mbps(100), Fmt.Mbps(1e6) });
        Assert.Equal("3:04:05:06", Fmt.Uptime(3 * 86400 + 4 * 3600 + 5 * 60 + 6));
        Assert.Equal("27:04:05", Fmt.Hms(27 * 3600 + 4 * 60 + 5));
    }

    [Fact]
    public void No_number_is_no_text_never_a_zero()
    {
        foreach (var n in new double?[] { null, double.NaN, double.PositiveInfinity })
            Assert.All(new[] { Fmt.Num(n), Fmt.Pct(n), Fmt.Pct0(n), Fmt.Mb(n), Fmt.MbWhole(n), Fmt.Gb(n), Fmt.Kb(n), Fmt.Rate(n), Fmt.Mbps(n), Fmt.Uptime(n), Fmt.Hms(n) }, Assert.Null);
    }

    [Fact]
    public void A_failure_says_what_failed_why_and_what_now()
    {
        Assert.Equal("Browse did not open (no window). Type the path.", Fmt.Fail("Browse did not open", "no window.", "Type the path."));
        Assert.Equal("Browse did not open.", Fmt.Fail("Browse did not open", null, ""));
        Assert.Equal("Mantle did not answer. Nothing was done.", Fmt.Fail("It failed", "Mantle did not answer. Nothing was done.", "Try again."));
    }

    [Fact]
    public void Heat_counts_the_steps_reached()
    {
        Assert.Equal(0, Fmt.Heat(null, 1, 2));
        Assert.Equal(0, Fmt.Heat(0.5, 1, 2));
        Assert.Equal(1, Fmt.Heat(1, 1, 2));
        Assert.Equal(5, Fmt.Heat(99, 1, 2, 3, 4, 5, 6));
    }

    private static MenuModel Menu() => new(new MenuItem[]
    {
        new("End task", "end") { Off = "Windows needs this" },
        new("Priority", "") { Items = new MenuItem[] { new("Low", "low"), new("High", "high") } },
        MenuItem.Separator,
        new("Properties", "props"),
    });

    [Fact]
    public void A_menu_starts_on_the_first_line_that_works_and_wraps()
    {
        var m = Menu();
        Assert.Equal("Priority", m.Lit!.Label);
        m.Down(); Assert.Equal("Properties", m.Lit!.Label);
        m.Down(); Assert.Equal("Priority", m.Lit!.Label);
        m.Up(); Assert.Equal("Properties", m.Lit!.Label);
        m.Home(); Assert.Equal("Priority", m.Lit!.Label);
        m.End(); Assert.Equal("Properties", m.Lit!.Label);
        Assert.Equal("props", m.Press());
    }

    [Fact]
    public void Letters_go_round_the_lines_that_start_with_them()
    {
        var m = Menu();
        Assert.True(m.Letter('p')); Assert.Equal("Properties", m.Lit!.Label);
        Assert.True(m.Letter('P')); Assert.Equal("Priority", m.Lit!.Label);
        Assert.False(m.Letter('e')); // greyed
        Assert.False(m.Letter('z'));
    }

    [Fact]
    public void A_submenu_opens_on_the_right_and_on_enter_and_left_goes_back()
    {
        var m = Menu();
        Assert.Null(m.Press());
        Assert.Equal((1, "Low"), (m.Depth, m.Lit!.Label));
        Assert.True(m.Out());
        Assert.Equal("Priority", m.Lit!.Label);
        Assert.True(m.In());
        m.Down();
        Assert.Equal("high", m.Press());
        Assert.True(m.Out());
        Assert.False(m.Out());
    }

    [Fact]
    public void A_menu_with_nothing_to_press_lights_nothing()
    {
        var m = new MenuModel(new[] { new MenuItem("End task", "end") { Off = "no" } });
        m.Down(); m.Up();
        Assert.Equal(-1, m.At);
        Assert.Null(m.Press());
    }
}
