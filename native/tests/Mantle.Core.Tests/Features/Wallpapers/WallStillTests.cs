using System;
using System.Linq;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// The still of a picture in each fit, and photos their EXIF tag turns.
public class WallStillTests
{
    [Fact]
    public void Cover_is_the_whole_picture_and_every_other_fit_is_the_screen()
    {
        var cover = WallDraw.Still(4000, 2000, 1920, 1080, 1.25, "cover");
        Assert.Equal((2160, 1080, 0, 0, true), (cover.W, cover.H, cover.X, cover.Y, cover.Whole));
        var tiny = WallDraw.Still(64, 36, 1920, 1080, 1.25, "cover");   // never made larger: whoever paints it does that
        Assert.Equal((64, 36, true), (tiny.W, tiny.H, tiny.Whole));
        var fill = WallDraw.Still(4000, 2000, 1920, 1080, 1.25, "fill");
        Assert.Equal((1920, 1080, true), (fill.W, fill.H, fill.Whole));
        Assert.Equal((1920, 1080), (fill.Decode.ScaleW, fill.Decode.ScaleH));
        // contain: all of it, black above and below, also for a small picture
        foreach (int k in new[] { 1, 20 }) {
            var c = WallDraw.Still(4000 / k, 2000 / k, 1920, 1080, 1.25, "contain");
            Assert.Equal((1920, 1080, 0, 60, false), (c.W, c.H, c.X, c.Y, c.Whole));
            Assert.Equal((1920, 960), (c.Decode.W, c.Decode.H));
        }
        // none: a picture pixel is a DIP; the middle of a big one, a small one in the middle
        var big = WallDraw.Still(4000, 400, 1920, 1080, 1.25, "none");
        Assert.Equal((5000, 500, 1540, 0, 1920, 500), (big.Decode.ScaleW, big.Decode.ScaleH, big.Decode.X, big.Decode.Y, big.Decode.W, big.Decode.H));
        Assert.Equal((0, 290), (big.X, big.Y));
        var small = WallDraw.Still(400, 400, 1920, 1080, 1, "none");
        Assert.Equal((760, 340, 400, 400), (small.X, small.Y, small.Decode.W, small.Decode.H));
        Assert.Equal(default, WallDraw.Still(0, 10, 1920, 1080, 1, "cover"));
    }

    /// Windows' decoder, as it was seen to work: it scales the picture as the file holds it, turns it, then cuts.
    static byte[] Decoder(byte[] file, int fw, int fh, bool turned, DecodePlan p)
    {
        var (sw, sh) = WallDraw.BeforeTurn(p, turned);
        var scaled = new byte[sw * sh];
        for (int y = 0; y < sh; y++) for (int x = 0; x < sw; x++) scaled[y * sw + x] = file[y * fh / sh * fw + x * fw / sw];
        int w = turned ? sh : sw, h = turned ? sw : sh;
        var up = scaled;
        if (turned) {   // tag 6: a quarter turn clockwise
            up = new byte[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) up[y * w + x] = scaled[(sh - 1 - x) * sw + y];
        }
        var cut = new byte[p.W * p.H];
        for (int y = 0; y < p.H; y++) for (int x = 0; x < p.W; x++) cut[y * p.W + x] = up[(p.Y + y) * w + p.X + x];
        return cut;
    }

    [Theory]
    [InlineData("cover")]
    [InlineData("contain")]
    [InlineData("fill")]
    [InlineData("none")]
    public void A_photo_on_its_side_is_cut_like_the_same_photo_upright(string fit)
    {
        // upright 40 x 80: the row's number in every pixel; the file holds it lying on its side, 80 x 40, with tag 6
        var upright = new byte[40 * 80];
        for (int y = 0; y < 80; y++) for (int x = 0; x < 40; x++) upright[y * 40 + x] = (byte)(y + (x < 20 ? 0 : 100));
        var file = new byte[80 * 40];
        for (int y = 0; y < 40; y++) for (int x = 0; x < 80; x++) file[y * 80 + x] = upright[x * 40 + (39 - y)];
        foreach (var p in new[] { WallDraw.Plan(40, 80, 40, 20, 1, fit), WallDraw.Still(40, 80, 40, 20, 1, fit).Decode })
            Assert.Equal(Decoder(upright, 40, 80, false, p), Decoder(file, 80, 40, true, p));
    }

    [Fact]
    public void The_part_lies_on_black()
    {
        var p = WallDraw.Still(2, 2, 4, 2, 1, "contain");
        var part = Enumerable.Repeat((byte)200, 2 * 2 * 4).ToArray();
        var all = WallDraw.Onto(part, p);
        Assert.Equal(4 * 2 * 4, all.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 200, 200, 200, 200 }, all[..8]);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, all[12..16]);
        Assert.Throws<ArgumentException>(() => WallDraw.Onto(new byte[3], p));
    }
}
