using System;
using System.Linq;
using System.Threading;
using Mantle.Core.Features.Files;
using Mantle.Sidecar.Tests.Files;
using Xunit;
using static Mantle.Core.Features.Files.FilesRoom;

namespace Mantle.Core.Tests.Files;

/// <summary>Whether a replace fits, on real files in a folder the test made; which drive a path is on and how much it takes are made up.</summary>
public class FilesRoomTests
{
    const long MB = 1 << 20;
    static Answer Ask(FilesBox b, long? free, bool move = false, bool oneDrive = false, CancellationToken stop = default, params string[] names) =>
        Check(names.Select(n => (b.P("from\\" + n), b.P("to\\" + n))).ToArray(), move,
            p => oneDrive || p.StartsWith(b.P("to"), StringComparison.OrdinalIgnoreCase) ? "T:" : "F:", v => { Assert.Equal("T:", v); return free; }, stop);

    [Fact]
    public void A_replace_fits_or_does_not_by_what_it_adds()
    {
        using var b = new FilesBox();
        b.Dir(b.P("from")); b.Dir(b.P("to"));
        b.Big(b.P("from\\big.bin"), 4, 1); b.Big(b.P("to\\big.bin"), 3, 2); b.Big(b.P("from\\new.bin"), 4, 3);
        Assert.Equal(Answer.Fits, Ask(b, 3 * MB, names: "big.bin"));               // 4 come, 3 go, 1 is kept back
        Assert.Equal(Answer.Short, Ask(b, 3 * MB / 2, names: "big.bin"));
        Assert.Equal(Answer.Short, Ask(b, 3 * MB, names: new[] { "new.bin", "big.bin" }));   // the new one fills the drive before the old one's turn
        Assert.Equal(Answer.Fits, Ask(b, 0, names: "new.bin"));                    // nothing is replaced, so nothing older can be lost
        Assert.Equal(Answer.Fits, Ask(b, 0, move: true, oneDrive: true, names: "big.bin"));
        Assert.Equal(Answer.Short, Ask(b, 0, move: true, names: "big.bin"));
        Assert.Equal(Answer.Short, Ask(b, 0, oneDrive: true, names: "big.bin"));   // a copy on one drive needs room too
        Assert.Equal(Answer.Unknown, Ask(b, null, names: "big.bin"));
        Assert.Equal(Answer.Fits, Ask(b, 0, names: "gone.bin"));
    }

    [Fact]
    public void A_folder_is_counted_file_by_file_also_behind_a_link()
    {
        using var b = new FilesBox();
        b.Dir(b.P("from\\f\\sub")); b.Dir(b.P("to\\f\\sub")); b.Dir(b.P("real"));
        b.Big(b.P("from\\f\\sub\\a.bin"), 2, 1); b.Big(b.P("to\\f\\sub\\a.bin"), 2, 2);
        Assert.Equal(Answer.Fits, Ask(b, 2 * MB, names: "f"));
        b.Big(b.P("from\\f\\b.bin"), 2, 3);
        Assert.Equal(Answer.Short, Ask(b, 2 * MB, names: "f"));
        Assert.Equal(Answer.Fits, Ask(b, 5 * MB, names: "f"));
        b.Big(b.P("real\\c.bin"), 4, 4); b.Junction(b.P("from\\f\\link"), b.P("real"));
        Assert.Equal(Answer.Short, Ask(b, 5 * MB, names: "f"));
        b.Junction(b.P("real\\round"), b.P("real"));                                // links in a circle never end
        Assert.Equal(Answer.Unknown, Ask(b, 5000 * MB, names: "f"));
        Assert.Equal(Answer.Unknown, Ask(b, 5000 * MB, stop: new CancellationToken(true), names: "f"));
    }

    [Fact]
    public void Windows_says_which_drive_a_path_is_on_and_what_it_takes()
    {
        using var b = new FilesBox();
        string? v = Volume(b.P("not there yet\\a.txt"));
        Assert.NotNull(v);
        Assert.True(b.Home.StartsWith(v!, StringComparison.OrdinalIgnoreCase), "a drive is the start of the paths on it");
        Assert.True(Free(v!) > 0);
        Assert.Null(Free(b.P("not there")));
    }
}
