using System.Linq;
using Mantle.Core.Features.Clipboard;
using Xunit;

namespace Mantle.Core.Tests.ClipEmoji;

/// How many rows an open draws before the panel shows (ClipModel.RowsToFill). Too few would leave a hole at the bottom.
public class ClipRowsTests
{
    static ClipItem Text(string t) => new() { Id = "c1", Text = t };
    static ClipItem Files(int n) => new() { Id = "c2", Kind = "files", FileCount = n, Files = Enumerable.Range(0, n).Select(i => new ClipFile("f" + i, null, false)).ToArray() };

    [Fact]
    public void A_row_is_as_tall_as_what_it_shows()
    {
        Assert.Equal(53, ClipModel.LeastRow(Text("one")));
        Assert.Equal(72, ClipModel.LeastRow(Text("one\ntwo")));
        Assert.Equal(91, ClipModel.LeastRow(Text("one\ntwo\nthree\nfour")));
        Assert.Equal(53, ClipModel.LeastRow(Text("")));
        Assert.Equal(53, ClipModel.LeastRow(Text("\n\n\n")));
        Assert.Equal(106, ClipModel.LeastRow(new ClipItem { Id = "c3", Kind = "image" }));
        Assert.Equal(ClipModel.LeastRow(Files(3)), ClipModel.LeastRow(Files(9)));
        Assert.True(ClipModel.LeastRow(Files(1)) < ClipModel.LeastRow(Files(2)));
        Assert.True(ClipModel.LeastRow(Files(0)) > 0);
    }

    [Fact]
    public void The_rows_to_draw_first_fill_the_height_and_count_the_one_the_edge_cuts()
    {
        var ones = Enumerable.Range(0, 25).Select(i => Text("row " + i)).ToList();   // 53 and 4 between: 8, 65, 122, 179, 236, 293, 350
        Assert.Equal(6, ClipModel.RowsToFill(ones, 340));
        Assert.Equal(6, ClipModel.RowsToFill(ones, 350));
        Assert.Equal(7, ClipModel.RowsToFill(ones, 351));
        Assert.Equal(25, ClipModel.RowsToFill(ones, 100_000));
        Assert.Equal(4, ClipModel.RowsToFill(ones.Select(_ => new ClipItem { Id = "c3", Kind = "image" }).ToList(), 340));
        Assert.Equal(3, ClipModel.RowsToFill(ones.Take(3).ToList(), 340));
        Assert.Equal(1, ClipModel.RowsToFill(ones, 0));
        Assert.Equal(0, ClipModel.RowsToFill([], 340));
    }
}
