using System;
using Mantle.Core.Features.Toasts;

namespace Mantle.Core.Features.Unfold;

/// <summary>
/// One moment of the unfold, as the numbers every drawing of it takes (the shader's constants, the simpler drawing's tracks).
/// </summary>
/// <param name="Cover">The folding cover (or the way back out of it), not the opening.</param>
/// <param name="Open">The opening's leaf: its visible width, 0 (folded) to 1 (the whole left half).</param>
/// <param name="Strength">How much of the leaf's blur is on.</param>
/// <param name="Shade">How much of the leaf's dimming is on.</param>
/// <param name="Light">The screen lighting up out of the black, both halves.</param>
/// <param name="Stage">The overlay over the live screen; 0 = gone.</param>
/// <param name="Fold">The cover: 0 = the live screen as it is, 1 = evenly out of focus.</param>
public readonly record struct UnfoldFrame(bool Cover, double Open, double Strength, double Shade, double Light, double Stage, double Fold);

/// <summary>
/// The unfold's movement and its light, as plain functions: nothing here draws. The hinge is the middle of the display. The
/// right half is there from the first frame; the left half, the leaf, swings open from the hinge over one still picture.
/// All of it is the picture's own content under pure black, so it has no light or dark version and no tint.
/// </summary>
public static class UnfoldMotion
{
    /// The leaf is wide open here, still out of focus and dimmed; both are gone at <see cref="ReleaseEnd"/>.
    public const double OpenEnd = .62, ReleaseEnd = .93;
    /// From here on the drawing dissolves into the live screen.
    public const double HandOver = .86;
    /// The screen lights up out of the black over this part of the time.
    public const double Appear = .065;
    /// What is left of the blur when the leaf lands.
    public const double LandBlur = .55;
    /// A cover on its way out starts to let the live screen through here.
    public const double RevealFade = .3;
    /// The width <see cref="UnfoldTokens.EdgeBlurPx"/> is meant for.
    public const double BlurWidth = 1920;

    public static double Span(double t, double from, double to) => Math.Clamp((t - from) / (to - from), 0, 1);
    public static double Hinge(double x) { var h = UnfoldTokens.Hinge; return BannerGlide.Bezier(h[0], h[1], h[2], h[3], x); }
    /// The theme's fade curves (--m-fade-in, --m-fade-out).
    public static double FadeIn(double x) => BannerGlide.Bezier(.2, 0, 0, 1, x);
    public static double FadeOut(double x) => BannerGlide.Bezier(.4, 0, 1, 1, x);
    /// Blur and dimming let go together after the landing.
    public static double Release(double x) => 1 - x * (.85 + .15 * x);

    /* ---- the timeline ---- */

    /// <param name="t">0 to 1 over <see cref="UnfoldTokens.FullMs"/>.</param>
    public static UnfoldFrame Opening(double t)
    {
        t = Math.Clamp(t, 0, 1);
        double swing = Hinge(Math.Min(1, t / OpenEnd)), left = Release(Span(t, OpenEnd, ReleaseEnd));
        return new UnfoldFrame(false,
            Open: Math.Sin(swing * Math.PI / 2),
            Strength: (1 - (1 - LandBlur) * swing * swing) * left,
            Shade: left,
            Light: FadeIn(Span(t, 0, Appear)),
            Stage: 1 - FadeOut(Span(t, HandOver, 1)),
            Fold: 0);
    }

    /// <param name="t">0 to 1 over <see cref="CoverMs"/>.</param>
    public static UnfoldFrame Covering(double t, bool reduced = false) =>
        reduced ? Covered(1, Math.Clamp(t, 0, 1)) : Covered(FadeIn(t), 1);

    /// Back into focus from where the cover got to (<paramref name="was"/>), and through to the live screen.
    /// <param name="t">0 to 1 over <see cref="RevealMs"/>.</param>
    public static UnfoldFrame Revealing(UnfoldFrame was, double t, bool reduced = false)
    {
        t = Math.Clamp(t, 0, 1);
        return reduced
            ? was with { Stage = was.Stage * (1 - t) }
            : was with { Fold = was.Fold * (1 - FadeIn(t)), Stage = was.Stage * (1 - FadeIn(Span(t, RevealFade, 1))) };
    }

    public static UnfoldFrame Covered(double fold, double stage = 1) => new(true, 1, 0, 0, 1, stage, fold);

    /// Windows' animations are off: a plain fade of this long for the cover and the way back.
    public const int ReducedCoverMs = 120;
    public static int CoverMs(bool reduced) => reduced ? ReducedCoverMs : UnfoldTokens.FoldMs;
    public static int RevealMs(bool reduced) => reduced ? ReducedCoverMs : UnfoldTokens.RevealMs;

    /* ---- one pixel ---- */

    /// The leaf's blur at its free edge, in the display's own pixels: one share of the width on every display.
    public static double EdgeBlur(int width) => Math.Min(UnfoldBlur.Widest * .95, UnfoldTokens.EdgeBlurPx * width / BlurWidth);
    public static double CoverBlur(double scale) => UnfoldTokens.CoverBlurPx * scale;

    /// How wide the free edge's fade is, in blurs of the leaf there: as steep as a sharp edge gets when it is that far out of
    /// focus. The fade is steepest in its middle, 1.5 / its width; a blurred edge is 1 / (blur x root of two pi).
    public static readonly double EdgeFade = 1.5 * Math.Sqrt(2 * Math.PI);

    /// <summary>
    /// Where the leaf's light ends. A picture that is out of focus has no sharp end, so the free edge fades into the unlit
    /// display just as softly as the picture beside it is blurred; on the leaf that has landed the fade lies outside the display.
    /// </summary>
    /// <returns>Pixels from the hinge: the visible width, where the last light is, and how wide the fade is.</returns>
    public static (double Width, double Reach, double Soft) LeafEdge(UnfoldFrame f, int width)
    {
        double w = f.Open * width / 2, soft = Math.Max(1, Math.Min(EdgeFade * EdgeBlur(width) * f.Strength, w * .8));
        return (w, w + soft * f.Open, soft);
    }

    /// <param name="d">From the hinge (0) to the leaf's free edge (1). Sharp at the hinge, no corner on the way.</param>
    public static double LeafBlur(double d) => d * (1.5 - .5 * d);

    /// <summary>
    /// The leaf's dimming: a light shading off the hinge that levels out, then the outer quarter falls away. The leaf's light
    /// goes on a little past its free edge, and the dimming with it, easing out: cut off at the edge while it is steepest, it
    /// draws a faint upright line there.
    /// </summary>
    /// <param name="d">From the hinge (0) to the free edge (1) and on past it.</param>
    public static double LeafShade(double d)
    {
        double q = Math.Max(0, 1 - d), e = Math.Pow(Math.Min(d, 4), 11);
        return UnfoldTokens.Dark * UnfoldTokens.EdgeDark * (.203 * (1 - q * q * q * q * q) + .797 * 1.5 * e / (.5 + e));
    }

    /// How far a pixel of the cover is: the outer edges lead, the hinge follows, all of them there at a fold of 1.
    /// <param name="d">From the hinge (0) to either side of the display (1).</param>
    public static double CoverReach(double d, double fold)
    {
        double x = Math.Clamp(fold * (d * d * d * (1 - fold) + fold), 0, 1);
        return x * (2 - x);
    }

    /// <summary>Blur radius and dimming of the pixel <paramref name="x"/> from the left edge, and how much of it is lit.</summary>
    public static (double Blur, double Dim, double Lit) At(UnfoldFrame f, double x, int width, double scale)
    {
        double half = width / 2.0;
        if (f.Cover)
        {
            double g = CoverReach(Math.Min(1, Math.Abs(x - half) / half), f.Fold);
            return (CoverBlur(scale) * g, UnfoldTokens.DarkBlur * g, 1);
        }
        if (x >= half) return (0, 0, f.Light);
        var (w, reach, soft) = LeafEdge(f, width);
        double from = half - x, d = from / Math.Max(w, 1), lit = Math.Clamp((reach - from) / soft, 0, 1);
        return (EdgeBlur(width) * f.Strength * LeafBlur(Math.Min(d, 1)), LeafShade(d) * f.Shade, f.Light * lit * lit * (3 - 2 * lit));
    }
}

/// <summary>
/// The time a frame is drawn for. Frames reach the screen at an even beat but are asked for a little early or late; drawing
/// each at the moment it was asked for makes a smooth movement tremble. This follows the beat, and the real time behind it.
/// </summary>
public sealed class UnfoldBeat
{
    /// Off by more than this: something held the frames up, and the movement goes on where it should be.
    public const double JumpMs = 28;
    const double Pull = .12, Learn = .1;
    double _step, _at = double.NaN, _asked;

    /// <param name="stepMs">One frame of a 60 Hz display until the real beat is known.</param>
    public UnfoldBeat(double stepMs = 1000 / 60.0) => _step = stepMs;

    public double StepMs => _step;

    /// From the next frame on the drawing takes this long for each of its own (<see cref="UnfoldStride"/>).
    public void Rate(double stepMs) => _step = stepMs;

    /// <param name="now">The real time; never goes back.</param>
    public double Next(double now)
    {
        if (double.IsNaN(_at)) { _at = _asked = now; return _at; }
        double gap = now - _asked;
        _asked = now;
        if (gap > _step * .35 && gap < _step * 1.5) _step += (gap - _step) * Learn;
        // a drawing that takes two frames of the display for each of its own moves on by two; a longer gap is a hold-up
        double next = _at + _step * (gap < _step * 1.75 || gap > _step * 4 ? 1 : Math.Round(gap / _step)), off = now - next;
        _at = Math.Max(_at, Math.Abs(off) > JumpMs ? now : next + off * Pull);
        return _at;
    }
}
