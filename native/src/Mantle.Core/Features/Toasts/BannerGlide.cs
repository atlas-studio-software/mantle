using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Toasts;

/// <summary>Where the banners' bottom stands with the bar hidden (Low) and up (High), one screen, DIP.</summary>
/// <param name="Reach">How far the bar lifts them (0: its pill does not reach the corner).</param>
/// <param name="Rest">How far above the bare corner they rest while the bar is hidden: just over the hidden pill's top.</param>
public sealed record BannerCorner(BannerSpot Low, BannerSpot High, int Reach, int Rest)
{
    /// The column for the state the bar is in or going to: whether the banners fit, and why not.
    public BannerSpot At(bool up) => up ? High : Low;
    /// The banners' bottom edge at <paramref name="lift"/> (0 = the bar hidden, 1 = up).
    public double Bottom(double lift) => Low.Y + Low.Height - BannerGlide.Lift(Reach, Rest, lift);
}

/// <summary>
/// The banners glide with the bar (lib/bar-follow.js). One number, the lift: 0 while the bar is hidden, 1 while it is up.
/// UP they lead: the bar's spring in 60 % of its time. DOWN they trail: the bar's exit curve, 60 ms longer. So they never
/// cross the pill. A turn half-way goes on from where they are; with no banner up the number still moves, so one that
/// arrives while the bar is leaving starts at the right height. Reduced motion: up at once; down after a 300 ms hold, in one
/// step, once the bar has faded. Pure: the surface asks <see cref="At"/> on each frame only while <see cref="Moving"/>.
/// </summary>
public sealed class BannerGlide
{
    public const double UpRate = 0.6, HideDrop = 0.75 + (1 - 0.94);
    public const int DownTrailMs = 60, HoldMs = 300;

    readonly Func<double, double> _spring;
    double _from, _to, _t0;
    int _ms;
    bool _step;

    /// <param name="spring">The bar's own spring, 0..1 to 0..1.</param>
    public BannerGlide(Func<double, double> spring, bool up) { _spring = spring; _from = _to = up ? 1 : 0; }

    public bool Up => _to == 1;
    public int Ms => _ms;
    /// Windows' animations were off when it started: it stands where it was, then goes the whole way in one step.
    public bool Steps => _step;
    /// What is left of it (ms, never under 1): when that one step is due.
    public int Left(double now) => Math.Max(1, (int)Math.Ceiling(_t0 + _ms - now));

    /// The bar starts to come or go; <paramref name="barMs"/> is how long it takes (0: it is simply there).
    public void Go(bool up, int barMs, double now, bool reduced)
    {
        double at = At(now);
        _to = up ? 1 : 0;
        _from = at; _t0 = now; _step = reduced;
        _ms = barMs <= 0 ? 0 : reduced ? (up ? 0 : HoldMs) : up ? (int)Math.Round(barMs * UpRate) : Math.Clamp(barMs, 140, 240) + DownTrailMs;   // an exit nobody could see is not followed as one
    }

    public bool Moving(double now) => _ms > 0 && now - _t0 < _ms && _from != _to;

    public double At(double now)
    {
        if (!Moving(now)) return _to;
        if (_step) return _from;
        double p = Math.Clamp((now - _t0) / _ms, 0, 1);
        return _from + (_to - _from) * (_to > _from ? _spring(p) : Accel(p));
    }

    /// The bar's exit curve, cubic-bezier(.3, 0, .8, .15).
    public static double Accel(double p) => Bezier(.3, 0, .8, .15, p);

    public static double Bezier(double x1, double y1, double x2, double y2, double x)
    {
        static double C(double a, double b, double t) => 3 * a * t * (1 - t) * (1 - t) + 3 * b * t * t * (1 - t) + t * t * t;
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double lo = 0, hi = 1;
        for (int i = 0; i < 24; i++) { double m = (lo + hi) / 2; if (C(x1, x2, m) < x) lo = m; else hi = m; }
        return C(y1, y2, (lo + hi) / 2);
    }

    /// A value between the samples of the bar's spring (first 0, last 1).
    public static Func<double, double> Sampled(IReadOnlyList<float> s) => p => {
        double at = Math.Clamp(p, 0, 1) * (s.Count - 1);
        int i = Math.Min((int)at, s.Count - 2);
        return s[i] + (s[i + 1] - s[i]) * (at - i);
    };

    /// <summary>
    /// The corner for both states of the bar. <paramref name="bar"/> is its pill at rest with the gap under it (or null: no
    /// bar on this screen), <paramref name="pillHeight"/> the pill alone. Hidden, the pill is parked .81 of its height lower,
    /// and the banners rest on that top with the gap they keep above the bar. <paramref name="others"/> is what else stands in
    /// the corner with the bar up, <paramref name="hidden"/> the same with it hidden (null: it does not move).
    /// </summary>
    public static BannerCorner Corner(SpotRect work, int w, double top, SpotRect? bar, double pillHeight, IReadOnlyList<SpotRect>? others, IReadOnlyList<SpotRect>? hidden = null)
    {
        var low = ToastsCore.Spot(work, w, top, null, hidden ?? others);
        var high = bar == null ? low : ToastsCore.Spot(work, w, top, bar, others);
        int reach = Math.Max(0, low.Y + low.Height - (high.Y + high.Height));
        // something else already holds them up in the corner: the hidden pill is under it
        int rest = bar == null ? 0 : (int)Rest(low.Y + low.Height, bar.Y, pillHeight, reach);
        return new BannerCorner(low, high, reach, rest);
    }

    /// <summary>
    /// The one rule for everything that stands in the bar's corner (lib/bar-follow.js restOver): how far above its spot at the
    /// screen's edge it rests while the bar is hidden, so it stands just on the hidden pill's top. Never more than its reach.
    /// </summary>
    public static double Rest(double lowBottom, double barTop, double pillHeight, double reach) =>
        reach > 0 && pillHeight > 0 ? Math.Clamp(Math.Ceiling(lowBottom - (barTop + HideDrop * pillHeight)), 0, reach) : 0;

    /// How far up it stands at <paramref name="at"/> (<see cref="At"/>; the spring's overshoot never lifts it past its reach).
    public static double Lift(double reach, double rest, double at) => rest + (reach - rest) * Math.Clamp(at, 0, 1);
}

/// <summary>
/// A move that is not the bar's (lib/bar-follow.js GLIDE_POP_MS): a pop-up of the bar opens, changes its size or closes under
/// it, a card comes to the corner or goes. What stands there gets its new place at once and slides over from the old one.
/// </summary>
public sealed class Slip
{
    public const int Ms = 240;
    double _by, _t0;

    /// <paramref name="by"/>: how far from its new place it still stands. A slide under way goes on from where it is.
    public void Start(double by, double now) { _by = by; _t0 = now; }
    public bool Moving(double now) => _by != 0 && now - _t0 < Ms;
    /// What is left of the way.
    public double At(double now) => Moving(now) ? _by * (1 - BannerGlide.Accel(Math.Clamp((now - _t0) / Ms, 0, 1))) : 0;
}

/// <summary>What a card says besides its notification: its tooltips and its name for a screen reader (ui/toasts/toasts.js).</summary>
public static class BannerWords
{
    const string Stays = " (it stays in your notifications)";
    public static string? Card(ToastCard b) => b.Own ? null : (b.Opens == "protocol" ? "Open it" : "Go to " + (string.IsNullOrEmpty(b.App) ? "the app" : b.App)) + Stays;
    public static string Close(ToastCard b) => b.Own ? "Close" : "Close" + Stays;
    public static string More(int n) => $"Open your notifications ({n} more)";
    /// toasts.js letterOf: the first letter or digit, upper case; "?" when there is none.
    public static string Letter(string? app) { foreach (char c in app ?? "") if (char.IsAsciiLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString(); return "?"; }
    public static string Name(ToastCard b) =>
        string.Join(". ", Array.FindAll(new[] { string.IsNullOrEmpty(b.App) && b.Own ? "Mantle" : b.App, b.Title, b.Body }, s => !string.IsNullOrEmpty(s)));
}
