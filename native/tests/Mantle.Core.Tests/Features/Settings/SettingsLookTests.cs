using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Settings.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

public class SettingsLookTests
{
    // ---- icons and words ----

    [Fact]
    public void An_icon_name_has_a_glyph_an_unknown_one_is_the_gear_and_none_is_none()
    {
        Assert.Equal("\uE701", SettingsLook.Glyph("wifi"));
        Assert.Equal(SettingsLook.Glyph("settings"), SettingsLook.Glyph("no-such-icon"));
        Assert.Null(SettingsLook.Glyph(null)); Assert.Null(SettingsLook.Glyph(""));
    }

    [Fact]
    public void Every_icon_a_real_section_page_or_row_names_is_known()
    {
        var map = new SettingsMap(Mantle.Generated.SettingsCatalog.All);
        var names = map.Sections.SelectMany(s => s.Pages.SelectMany(p => p.Def.Groups.SelectMany(g => g.Rows).Select(r => r.Icon).Append(p.Def.Icon)).Append(s.Def.Icon));
        Assert.Empty(names.Where(n => !string.IsNullOrEmpty(n) && !SettingsLook.Knows(n!)).Distinct());
    }

    static string Native([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", ".."));

    /// A list's own items carry icons too, and they only exist once a page was read: so the sources are asked.
    [Fact]
    public void Every_icon_name_written_in_the_settings_sources_is_known()
    {
        var names = Directory.GetFiles(Path.Combine(Native(), "src", "Mantle.Core", "Features", "Settings"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "Icon = (?:[^\",;{}]*\\? )?\"([a-z-]+)\"(?: : \"([a-z-]+)\")?"))
            .SelectMany(m => m.Groups.Values.Skip(1)).Where(g => g.Success).Select(g => g.Value).ToHashSet();
        Assert.Contains("sound", names); Assert.Contains("mic", names); Assert.True(names.Count > 50, names.Count + " names found");
        Assert.Empty(names.Where(n => !SettingsLook.Knows(n)));
    }

    [Fact]
    public void A_sliders_words_are_its_own_format_or_the_number_with_its_unit()
    {
        Assert.Equal("40%", SettingsLook.Words(new SliderRow("a.b.c", "Volume") { Unit = "%" }, 40));
        Assert.Equal("0.3", SettingsLook.Words(new SliderRow("a.b.c", "Dim"), .1 + .2));
        Assert.Equal("Loud", SettingsLook.Words(new SliderRow("a.b.c", "Volume") { Unit = "%", Format = _ => "Loud" }, 40));
    }

    static RowView Row() => new(new ToggleRow("a.b.c", "Thing"));

    [Fact]
    public void A_screen_reader_hears_loading_or_working_then_the_problem_then_the_quiet_line()
    {
        Assert.Equal("", SettingsLook.Status(Row()));
        Assert.Equal("Loading", SettingsLook.Status(Row() with { Waiting = true, Busy = true }));
        Assert.Equal("Working. No pen. Try again. Windows remembers it", SettingsLook.Status(Row() with { Busy = true, Reason = "No pen\n Try again \n", Info = "Windows remembers it" }));
    }

    [Theory]
    [InlineData("It is away.", "Try again.", "It is away. Try again.")]
    [InlineData("Is it on?", "Try again", "Is it on? Try again")]
    [InlineData("Reading…", "Wait", "Reading… Wait")]
    [InlineData("No pen", "Try again", "No pen. Try again")]
    public void A_sentence_that_has_ended_gets_no_second_full_stop(string why, string quiet, string heard)
    {
        Assert.Equal(heard, SettingsLook.Status(Row() with { Reason = why, Info = quiet }));
        Assert.Equal("Working. " + heard, SettingsLook.Status(Row() with { Busy = true, Reason = why, Info = quiet }));
    }

    [Fact]
    public void A_choice_says_its_options_label_or_the_value_Windows_has_when_no_option_fits()
    {
        var r = Row() with { Options = [new Option("a", "First"), new Option("b", "Second")] };
        Assert.Equal("Second", SettingsLook.Chosen(r with { Value = "b" }));
        Assert.Equal("7 minutes", SettingsLook.Chosen(r with { Value = "7 minutes" }));
    }

    [Theory]
    [InlineData(640, 150, 10, 4, 152)]
    [InlineData(150, 150, 10, 1, 150)]
    [InlineData(60, 150, 10, 1, 60)]
    [InlineData(0, 150, 10, 1, 1)]                                          // not measured yet: still a width a control takes
    public void Tiles_fill_the_room_in_as_many_columns_as_fit(double room, double min, double gap, int columns, double width) =>
        Assert.Equal((columns, width), SettingsLook.Columns(room, min, gap));

    [Fact]
    public void A_colour_is_read_and_anything_else_is_not_one()
    {
        Assert.Equal(((byte)0x10, (byte)0xA0, (byte)0xFF), SettingsLook.Rgb("#10a0FF"));
        foreach (var bad in new[] { null, "", "10a0ff", "#10a0f", "#10a0fg", "red" }) Assert.Null(SettingsLook.Rgb(bad));
    }

    // ---- the display map ----

    static readonly MapScreen Main = new("main", "1", 0, 0, 1920, 1080, true), Side = new("side", "2", 1920, 0, 1280, 1024, false);

    [Fact]
    public void The_map_holds_every_screen_centred_and_a_point_comes_back_where_it_was()
    {
        MapScreen left = Side with { X = -1280, Y = 200 };
        var f = SettingsLook.Fit([Main, left], 600, 240, 16);
        foreach (var s in new[] { Main, left })
        {
            var (x, y) = f.To(s.X, s.Y); var (r, b) = f.To(s.X + s.Width, s.Y + s.Height);
            Assert.True(x >= 16 - 1e-6 && y >= 16 - 1e-6 && r <= 584 + 1e-6 && b <= 224 + 1e-6, $"{s.Key} is drawn at {x},{y} to {r},{b}");
        }
        Assert.Equal(600 - f.To(1920, 0).X, f.To(-1280, 0).X, 6);
        var back = f.From(f.To(123, 456).X, f.To(123, 456).Y);
        Assert.Equal(123, back.X, 6); Assert.Equal(456, back.Y, 6);
        Assert.Equal(.1, SettingsLook.Fit([Main], 4000, 4000, 16).Scale);
        Assert.Equal(1, SettingsLook.Fit([], 600, 240, 16).Scale);
    }

    [Theory]
    [InlineData(2300, 20, 1920, 0)]                                         // dropped with a gap: against the edge, tops lined up
    [InlineData(1500, 100, 1920, 56)]                                       // dropped on top of it: beside it, never over it; bottoms lined up
    [InlineData(-1500, 300, -1280, 300)]
    [InlineData(300, 1200, 300, 1080)]
    [InlineData(5000, 3000, 1920, 980)]                                     // far past the corner: still 100 of the side is shared
    public void A_dragged_screen_lands_against_another_one(double x, double y, double wantX, double wantY) =>
        Assert.Equal((wantX, wantY), SettingsLook.Snap([Main, Side], "side", x, y));

    [Fact]
    public void A_dragged_screen_never_covers_a_third_one_and_one_alone_stays()
    {
        MapScreen third = new("third", "3", 3200, 0, 1920, 1080, false);
        var all = new[] { Main, Side, third };
        for (int x = -3000; x <= 6000; x += 370)
            for (int y = -2000; y <= 2500; y += 370)
            {
                var (nx, ny) = SettingsLook.Snap(all, "side", x, y);
                foreach (var o in new[] { Main, third })
                    Assert.False(nx < o.X + o.Width && o.X < nx + Side.Width && ny < o.Y + o.Height && o.Y < ny + Side.Height, $"dropped at {x},{y} it covers {o.Key} at {nx},{ny}");
            }
        Assert.Equal((0.0, 0.0), SettingsLook.Snap([Main], "main", 700, 700));
        Assert.Equal((5.0, 6.0), SettingsLook.Snap([Main], "gone", 5, 6));
    }

    [Fact]
    public void A_control_with_the_shield_says_that_Windows_asks_and_a_bar_says_its_share()
    {
        Assert.Equal("Hibernate", SettingsLook.Called("Hibernate", false));
        Assert.Equal("Hibernate, asks for administrator permission", SettingsLook.Called("Hibernate", true));
        Assert.Equal(("0% used", "43% used", "100% used"), (SettingsLook.Used(UsedBar.Of(1, 0)), SettingsLook.Used(UsedBar.Of(43, 100)), SettingsLook.Used(new(3))));
    }
}
