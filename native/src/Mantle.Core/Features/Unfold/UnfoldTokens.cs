namespace Mantle.Core.Features.Unfold;

/// <summary>
/// The numbers of the unfold, the screen that opens like a folded phone (docs/theme-tokens.md 4.5, ui/shared/unfold.css).
/// Native Mantle reads no CSS while it runs: this is its one place for them. The unlock unfold reads the typed values;
/// the maximize fold (MaxFold/MaxFoldTokens) reads <see cref="Text"/>, so a changed or removed token falls back in words.
/// </summary>
public static class UnfoldTokens
{
    /// The unfold's own tokens, in CSS words (only the ones a reader needs).
    public const string Text = @":root {
  --unfold-in: var(--m-spring, cubic-bezier(.2, .9, .25, 1));
  --unfold-quick-ms: 240ms; --unfold-quick-blur: 6px;
  --unfold-full-ms: 1100ms; --unfold-full-blur: 28px;
  --unfold-tint: #4436E8;
}";

    /// The two tokens of the shared theme the unfold leans on: the bar's spring and the accent.
    public const string ThemeText = @":root {
  --m-spring: linear(0, 0.0208, 0.0739, 0.1478, 0.2337, 0.3245, 0.4153, 0.5025, 0.5838, 0.6577, 0.7235, 0.7808, 0.8301, 0.8716, 0.906, 0.9341, 0.9566, 0.9742, 0.9876, 0.9977, 1.0049, 1.0098, 1.0128, 1.0145, 1.0151, 1.015, 1.0143, 1.0132, 1.012, 1.0106, 1.0092, 1.0079, 1.0066, 1.0055, 1.0044, 1.0035, 1.0028, 1.0021, 1.0015, 1.0011, 1);
  --lg-acc: #4436E8;
}";

    // The full opening (unlock, wake, look back) and the fold shut (look away), for the picture's drawing.
    public const int FullMs = 1100, PopMs = 340, QuickMs = 240, FoldMs = 420, RevealMs = 200;
    public const double FullBlurPx = 28, PopBlurPx = 8, QuickBlurPx = 6, CoverBlurPx = 30, EdgeBlurPx = 48, EdgeDark = 1;
    /// The leaf's dimming at its free edge, the covered screen's dimming, and an element's brightness while folded.
    public const double Dark = .66, DarkBlur = .24, Dim = .86;
    /// The hinge's own easing (the full screen opening), as cubic-bezier numbers.
    public static readonly double[] Hinge = { .2, .1, .05, .4 };
    /// Windows' animations are off: a plain fade of the black, no movement.
    public const int ReducedMs = 160;
    /// Input came: what is left of the picture is gone in this time.
    public const int FinishMs = 90;
}
