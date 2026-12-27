using System;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>How much of a picture is decoded: scaled to <c>ScaleW x ScaleH</c>, then only the part that will be seen is kept.</summary>
public readonly record struct DecodePlan(int ScaleW, int ScaleH, int X, int Y, int W, int H);

/// <summary>A still of a wallpaper: <c>W x H</c> pixels, black where the picture is not, with what <c>Decode</c> keeps drawn at
/// <c>X, Y</c>.</summary>
public readonly record struct StillPlan(DecodePlan Decode, int W, int H, int X, int Y)
{
    /// The picture fills it, so there is no black.
    public bool Whole => X == 0 && Y == 0 && Decode.W == W && Decode.H == H;
}

/// <summary>The player's sums and words (lane n-wall-player; ui/desktop/desktop.js): decode size, colours, reasons.</summary>
public static class WallDraw
{
    /// <summary>A picture is never decoded larger than the screen shows it, and the part that is cut off is not kept at all.
    /// Sizes in pixels; <paramref name="scale"/> is the display's (a picture shown as it is has one pixel per DIP, as a page has).</summary>
    public static DecodePlan Plan(int iw, int ih, int sw, int sh, double scale, string fit)
    {
        if (iw < 1 || ih < 1 || sw < 1 || sh < 1) return default;
        static int Px(double v) => Math.Max(1, (int)Math.Round(v, MidpointRounding.AwayFromZero));
        if (!(scale > 0)) scale = 1;
        double s = fit switch { "none" => scale, "contain" => Math.Min(sw / (double)iw, sh / (double)ih), _ => Math.Max(sw / (double)iw, sh / (double)ih) };
        if (fit == "fill") { int fw = Math.Min(iw, sw), fh = Math.Min(ih, sh); return new(fw, fh, 0, 0, fw, fh); }
        double k = fit == "none" ? 1 : Math.Min(1, s);
        int w = Px(iw * k), h = Px(ih * k);
        // what is seen of it, in decoded pixels
        int cw = Math.Min(w, Px(sw * k / s)), ch = Math.Min(h, Px(sh * k / s));
        return new(w, h, (w - cw) / 2, (h - ch) / 2, cw, ch);
    }

    /// <summary>The still of a picture as the desktop shows it. Cover: the whole picture, no larger than covers the screen (whoever paints
    /// it cuts it). Any other fit cannot be told from the picture alone, so the still is the screen itself: stretched, or centred on black.</summary>
    public static StillPlan Still(int iw, int ih, int sw, int sh, double scale, string fit)
    {
        if (iw < 1 || ih < 1 || sw < 1 || sh < 1) return default;
        static int Px(double v) => Math.Max(1, (int)Math.Round(v, MidpointRounding.AwayFromZero));
        if (fit == "fill") return new(new(sw, sh, 0, 0, sw, sh), sw, sh, 0, 0);
        if (fit is not ("contain" or "none")) {
            var (cw, ch) = Look.DesktopPublisher.CoverSize(iw, ih, sw, sh);
            return new(new(cw, ch, 0, 0, cw, ch), cw, ch, 0, 0);
        }
        double s = fit == "none" ? scale > 0 ? scale : 1 : Math.Min(sw / (double)iw, sh / (double)ih);
        int w = Px(iw * s), h = Px(ih * s), vw = Math.Min(w, sw), vh = Math.Min(h, sh);
        return new(new(w, h, (w - vw) / 2, (h - vh) / 2, vw, vh), sw, sh, (sw - vw) / 2, (sh - vh) / 2);
    }

    /// <summary>The scaled size to ask Windows for: it scales a photo as the file holds it and turns it (the EXIF tag) after that, so for
    /// a photo on its side the two change places. The part to keep is in turned pixels and stays as it is.</summary>
    public static (int W, int H) BeforeTurn(DecodePlan p, bool turned) => turned ? (p.ScaleH, p.ScaleW) : (p.ScaleW, p.ScaleH);

    /// <summary>The decoded part (b g r a) on the still's black.</summary>
    public static byte[] Onto(byte[] part, StillPlan p)
    {
        if (part.Length != p.Decode.W * p.Decode.H * 4) throw new ArgumentException($"{part.Length} bytes for {p.Decode.W}x{p.Decode.H}");
        if (p.Whole) return part;
        var all = new byte[p.W * p.H * 4];
        for (int i = 3; i < all.Length; i += 4) all[i] = 255;
        for (int y = 0; y < p.Decode.H; y++) Buffer.BlockCopy(part, y * p.Decode.W * 4, all, ((p.Y + y) * p.W + p.X) * 4, p.Decode.W * 4);
        return all;
    }

    /// <summary>The CSS filters saturate, hue-rotate, brightness, contrast in that order, as one 5x4 matrix for a row of
    /// <c>r g b a 1</c> (Direct2D's order: 20 numbers, row by row).</summary>
    public static float[] Matrix(WallpaperLook look)
    {
        double s = look.Saturate, a = look.HueDegrees * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
        double[,] m = Weights(s);
        m = Times(m, Hue(cos, sin));
        double g = look.Brightness * look.Contrast, add = 0.5 - 0.5 * look.Contrast;
        var r = new float[20];
        for (int from = 0; from < 3; from++) for (int to = 0; to < 3; to++) r[from * 4 + to] = (float)(m[to, from] * g);
        r[15] = 1;
        for (int to = 0; to < 3; to++) r[16 + to] = (float)add;
        return r;

        static double[,] Weights(double s) => new[,] {
            { 0.213 + 0.787 * s, 0.715 - 0.715 * s, 0.072 - 0.072 * s }, { 0.213 - 0.213 * s, 0.715 + 0.285 * s, 0.072 - 0.072 * s }, { 0.213 - 0.213 * s, 0.715 - 0.715 * s, 0.072 + 0.928 * s } };
        static double[,] Hue(double c, double s) => new[,] {
            { 0.213 + c * 0.787 - s * 0.213, 0.715 - c * 0.715 - s * 0.715, 0.072 - c * 0.072 + s * 0.928 },
            { 0.213 - c * 0.213 + s * 0.143, 0.715 + c * 0.285 + s * 0.140, 0.072 - c * 0.072 - s * 0.283 },
            { 0.213 - c * 0.213 - s * 0.787, 0.715 - c * 0.715 + s * 0.715, 0.072 + c * 0.928 + s * 0.072 } };
        static double[,] Times(double[,] first, double[,] then)
        {
            var o = new double[3, 3];
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) o[i, j] += then[i, k] * first[k, j];
            return o;
        }
    }

    /// <summary>The same colours on pixels in memory (b g r a), for a still.</summary>
    public static void Colour(Span<byte> bgra, float[] m)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4) {
            float b = bgra[i] / 255f, g = bgra[i + 1] / 255f, r = bgra[i + 2] / 255f;
            for (int to = 0; to < 3; to++)
                bgra[i + 2 - to] = (byte)Math.Round(Math.Clamp(r * m[to] + g * m[4 + to] + b * m[8 + to] + m[16 + to], 0f, 1f) * 255f);
        }
    }

    public const string PictureError = "the picture could not be loaded: the file is missing or is not a picture Mantle can show";

    /// <summary>Why a video stopped, from Windows' player's own number (the same numbers as a page's MediaError).</summary>
    public static string VideoError(int code) => code switch {
        1 => "loading was aborted",
        2 => "the file could not be read from disk",
        3 => "the video is damaged, or it is in a format Mantle cannot play",
        4 => "Mantle cannot play this file: its format is not supported, or the file is missing",
        _ => "the video stopped with an error that gave no reason",
    };

    public static string NotStarted(string? name) => $"it would not start playing ({(string.IsNullOrWhiteSpace(name) ? "no reason given" : name)})";
}
