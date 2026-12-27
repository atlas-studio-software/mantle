using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Unfold;

/// <summary>One step of the blurred picture: how wide its blur is, and where its smaller copy lies.</summary>
/// <param name="Sigma">The Gaussian's width in the display's pixels.</param>
/// <param name="Add">What this step adds to the one before, in that one's own pixels.</param>
/// <param name="X">Its place in the shared texture (level 1 has its own, at 0, 0).</param>
public readonly record struct UnfoldLevel(int Index, double Sigma, double Scale, int Width, int Height, double Add, int X, int Y)
{
    /// Samples to each side of the middle one.
    public int Taps => Math.Clamp((int)Math.Ceiling(Add * 3), 1, UnfoldBlur.MaxTaps);
}

/// <summary>
/// The blur that grows from the hinge without a band: the picture is blurred once into twelve steps, each about 1.4 times
/// the one before, and every pixel mixes the three nearest with weights that have no corner (quadratic B-spline), so no
/// place on the screen shows where one step ends. A wide blur needs few pixels: its copy is small.
/// </summary>
public static class UnfoldBlur
{
    public const int Levels = 12, MaxTaps = 12;
    /// Free pixels between two copies in the shared texture.
    public const int Gutter = 2;
    /// A copy keeps this many of its own pixels in one sigma; less would show its grid.
    const double Keep = 2.5;

    /// The blur (sigma, display pixels) of step 1 to 12: 1.4 to 150.
    public static double Sigma(int level) => 2 * (Math.Pow(Math.Sqrt(2), level + .5) - 1);
    public static double Widest => Sigma(Levels);
    static double ScaleOf(int level) => level == 0 ? 1 : Math.Min(1, Keep / Sigma(level));

    /// <summary>Every step for a picture of this size, and the size of the texture that steps 2 to 12 share.</summary>
    public static (IReadOnlyList<UnfoldLevel> Levels, int Width, int Height) Plan(int width, int height)
    {
        var all = new List<UnfoldLevel>(Levels);
        int x = 0, y = 0, column = 0, tall = 0, wide = 0;
        double had = 0;
        for (int k = 1; k <= Levels; k++)
        {
            double sigma = Sigma(k), scale = ScaleOf(k);
            int w = Math.Max(4, (int)Math.Round(width * scale)), h = Math.Max(4, (int)Math.Round(height * scale));
            double add = Math.Max(.3, Math.Sqrt(sigma * sigma - had * had) * ScaleOf(k - 1));
            had = sigma;
            if (k == 1) { all.Add(new UnfoldLevel(k, sigma, scale, w, h, add, 0, 0)); continue; }
            // Columns as tall as step 2, the next ones stacked beside it.
            if (y > 0 && y + h > tall) { x += column + Gutter; y = 0; column = 0; }
            all.Add(new UnfoldLevel(k, sigma, scale, w, h, add, x, y));
            y += h + Gutter;
            column = Math.Max(column, w);
            tall = Math.Max(tall, y - Gutter);
            wide = Math.Max(wide, x + w);
        }
        return (all, wide, tall);
    }

    /// The Gaussian's weights, the middle one first; both sides together add up to 1.
    public static float[] Weights(UnfoldLevel l)
    {
        var w = new float[l.Taps + 1];
        double sum = 0;
        for (int i = 0; i < w.Length; i++) { double v = Math.Exp(-i * i / (2 * l.Add * l.Add)); w[i] = (float)v; sum += i == 0 ? v : 2 * v; }
        for (int i = 0; i < w.Length; i++) w[i] = (float)(w[i] / sum);
        return w;
    }

    /// <summary>The three steps a pixel of this blur mixes (0 = the picture itself) and their shares, which add up to 1.</summary>
    public static (int A, int B, int C, double Wa, double Wb, double Wc) Mix(double radius)
    {
        double u = Math.Clamp(Math.Log2(1 + Math.Max(0, radius) / 2) / Math.Log2(Math.Sqrt(2)) - .5, -.5, Levels);
        int i = (int)Math.Floor(u + .5);
        double t = u - i, wa = .5 * (.5 - t) * (.5 - t), wb = .75 - t * t;
        return (Math.Max(i - 1, 0), i, Math.Min(i + 1, Levels), wa, wb, 1 - wa - wb);
    }
}
