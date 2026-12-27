using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Files.Model;
using Xunit;

namespace Mantle.Core.Tests.Files.Model;

/// <summary>Selecting with the mouse and the keys (ui/files/list.js 446-690).</summary>
public sealed class FilesSelectionTests
{
    static List<FileItem> Rows(int n) => Enumerable.Range(0, n).Select(i => FilesModelTests.It($"f{i:00}")).ToList();
    static FilesSelection Sel(int n = 10) { var s = new FilesSelection(); s.Rows(Rows(n)); return s; }
    static FilesLayout Details(int n = 10) => new("details", null, 600, n, null, 500);
    static string Is(FilesSelection s) => string.Join(",", s.Indexes);

    [Fact]
    public void Click_selects_one_ctrl_adds_shift_takes_the_range()
    {
        var s = Sel();
        s.Down(2, false, false); s.Up(false, false);
        Assert.Equal("2", Is(s));
        s.Down(4, true, false); s.Up(true, false);
        Assert.Equal("2,4", Is(s));
        s.Down(4, true, false); s.Up(true, false);
        Assert.Equal("2", Is(s));
        s.Down(5, false, false); s.Up(false, false);
        s.Down(7, false, true); s.Up(false, true);
        Assert.Equal("5,6,7", Is(s));
        s.Down(3, false, true); s.Up(false, true);              // the same anchor, the other way
        Assert.Equal("3,4,5", Is(s));
    }

    [Fact]
    public void Pressing_a_selected_row_keeps_the_rest_until_the_button_is_up()
    {
        var s = Sel();
        s.All();
        s.Down(3, false, false);
        Assert.Equal(10, s.Count);                              // a drag may start here
        s.Up(false, false, dragged: true);
        Assert.Equal(10, s.Count);
        s.Down(3, false, false); s.Up(false, false);
        Assert.Equal("3", Is(s));
    }

    [Fact]
    public void Right_click_selects_only_what_was_not_selected()
    {
        var s = Sel();
        s.Range(1, 3, false);
        s.Right(2, false);
        Assert.Equal("1,2,3", Is(s));
        s.Right(6, false);
        Assert.Equal("6", Is(s));
    }

    [Fact]
    public void All_none_invert_and_a_group()
    {
        var s = Sel(5);
        s.All(); Assert.Equal(5, s.Count);
        s.Clear(); Assert.Equal(0, s.Count);
        s.Only(1); s.Invert();
        Assert.Equal("0,2,3,4", Is(s));
        s.Group(new FileGroup("x", 1, 2), false);
        Assert.Equal("1,2", Is(s));
    }

    [Fact]
    public void The_rubber_band_needs_five_pixels_and_ctrl_flips_what_it_touches()
    {
        var l = Details();
        var s = Sel();
        double y = l.At(2).Y + 3;
        s.BandDown(300, y, false, false);
        Assert.Null(s.BandTo(302, y + 2, false, l));
        Assert.False(s.Banding);
        Assert.NotNull(s.BandTo(320, l.At(4).Y + 3, false, l));
        Assert.Equal("2,3,4", Is(s));
        s.BandTo(320, l.At(3).Y + 3, false, l);                 // shrinking lets go again
        Assert.Equal("2,3", Is(s));
        s.BandUp();
        s.BandDown(300, y, true, false);
        s.BandTo(320, l.At(5).Y + 3, true, l);
        Assert.Equal("4,5", Is(s));
        s.BandUp();
        s.BandDown(300, l.At(0).Y + 3, false, true);
        s.BandTo(320, l.At(1).Y + 3, false, l);
        Assert.Equal("0,1,4,5", Is(s));
    }

    [Fact]
    public void Arrows_home_end_pages_and_space()
    {
        var l = Details(100);
        var s = Sel(100);
        s.Only(5);
        Assert.True(s.Key(FilesKey.Down, false, false, l, 280, out int r));
        Assert.Equal(("6", 6), (Is(s), r));
        s.Key(FilesKey.Down, false, true, l, 280, out _);
        s.Key(FilesKey.Down, false, true, l, 280, out _);
        Assert.Equal("6,7,8", Is(s));
        s.Key(FilesKey.End, false, false, l, 280, out r);
        Assert.Equal(("99", 99), (Is(s), r));
        s.Key(FilesKey.Down, false, false, l, 280, out _);
        Assert.Equal("99", Is(s));
        s.Key(FilesKey.PageUp, false, false, l, 280, out _);
        Assert.Equal((99 - l.PageRows(280)).ToString(), Is(s));
        s.Key(FilesKey.Home, false, false, l, 280, out _);
        Assert.Equal("0", Is(s));
        s.Key(FilesKey.Down, true, false, l, 280, out _);       // Ctrl moves the focus alone, Ctrl+Space then takes the row
        Assert.Equal(("0", 1), (Is(s), s.Focus));
        s.Key(FilesKey.Space, true, false, l, 280, out _);
        Assert.Equal("0,1", Is(s));
    }

    [Fact]
    public void Arrows_walk_the_grid_in_both_directions()
    {
        var l = new FilesLayout("grid", "medium", 132 * 4 + 20, 10, null);
        Assert.Equal(4, l.PerLine);
        var s = Sel();
        s.Only(1);
        s.Key(FilesKey.Right, false, false, l, 400, out _); Assert.Equal("2", Is(s));
        s.Key(FilesKey.Down, false, false, l, 400, out _); Assert.Equal("6", Is(s));
        s.Key(FilesKey.Up, false, false, l, 400, out _); Assert.Equal("2", Is(s));
        s.Key(FilesKey.Left, false, false, l, 400, out _); Assert.Equal("1", Is(s));
    }

    [Fact]
    public void Typing_finds_names_and_starts_over_after_a_pause()
    {
        var s = new FilesSelection();
        s.Rows(new[] { "alpha", "beta", "bravo", "charlie" }.Select(n => FilesModelTests.It(n)).ToList());
        Assert.Equal(1, s.Type("b", 1000)); s.Only(1);
        Assert.Equal(2, s.Type("r", 1500)); s.Only(2);          // "br"
        Assert.True(s.Typing(2000));
        Assert.False(s.Typing(2500));
        Assert.Equal(1, s.Type("b", 5000));                     // one letter starts after the focused row and wraps
    }

    [Fact]
    public void New_rows_keep_the_selection_by_identity()
    {
        var s = Sel();
        s.Range(2, 4, false);
        var rows = Rows(10); rows.RemoveAt(3); rows.Reverse();
        s.Rows(rows);
        Assert.Equal(new[] { "f04", "f02" }, s.Items.Select(x => x.N));
    }
}
