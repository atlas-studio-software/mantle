using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.MaxFold;

/// <summary>
/// The numbers the maximize and restore unfold plays with, read from token text (lib/features/_maxfold-tokens.js).
/// Pure. A missing or bad value is never an error: it falls back, and says so in <see cref="MaxFoldNumbers.Fallbacks"/>.
/// </summary>
public static class MaxFoldTokens
{
    public const int CurvePoints = 41, FallbackMs = 240;
    public const double FallbackBlurFrac = 0.012, BlurFracMax = 0.027;
    public static readonly Rgb FallbackTint = new(0x44, 0x36, 0xE8);
    /// The iPhone Duo's measured panel motion: a slow start, then a strong ease-out.
    public const string DuoEase = "cubic-bezier(0.5, 0, 0.12, 1)";

    public readonly record struct Rgb(int R, int G, int B);

    public static string StripComments(string? css) => Regex.Replace(css ?? "", @"/\*[\s\S]*?\*/", " ");

    /// Every custom property of the rules whose selector list has a plain <c>:root</c>, later rules winning.
    public static Dictionary<string, string> RootVars(string? css, Func<string, bool>? selector = null)
    {
        selector ??= sel => sel.Split(',').Any(s => s.Trim() == ":root");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(StripComments(css), @"([^{}]*)\{([^{}]*)\}"))
        {
            if (!selector(m.Groups[1].Value.Trim())) continue;
            foreach (string decl in SplitDecls(m.Groups[2].Value))
            {
                int i = decl.IndexOf(':');
                if (i < 0) continue;
                string name = decl[..i].Trim();
                if (!Regex.IsMatch(name, "^--[A-Za-z0-9_-]+$")) continue;
                string v = Regex.Replace(decl[(i + 1)..].Trim(), @"\s*!important$", "", RegexOptions.IgnoreCase);
                map[name] = Regex.Replace(v, @"\s+", " ");
            }
        }
        return map;
    }

    /// Split on <c>;</c> outside parentheses.
    static List<string> SplitDecls(string body)
    {
        var all = new List<string>();
        var cur = new StringBuilder();
        int depth = 0;
        foreach (char ch in body)
        {
            if (ch == '(') depth++;
            else if (ch == ')') depth = Math.Max(0, depth - 1);
            if (ch == ';' && depth == 0) { all.Add(cur.ToString()); cur.Clear(); } else cur.Append(ch);
        }
        if (cur.ToString().Trim().Length > 0) all.Add(cur.ToString());
        return all;
    }

    /// Replace every var(--x[, fallback]). An unknown one with no fallback, or a circle, makes the whole value null.
    public static string? ResolveVars(string? value, IReadOnlyDictionary<string, string> vars, int depth = 0)
    {
        if (value == null || depth > 12) return null;
        string s = value;
        for (int guard = 0; guard < 50; guard++)
        {
            int at = s.IndexOf("var(", StringComparison.Ordinal);
            if (at < 0) return s.Trim();
            int open = 0, end = -1;
            for (int i = at + 3; i < s.Length; i++)
            {
                if (s[i] == '(') open++;
                else if (s[i] == ')' && --open == 0) { end = i; break; }
            }
            if (end < 0) return null;
            string inner = s[(at + 4)..end];
            int comma = TopComma(inner);
            string name = (comma < 0 ? inner : inner[..comma]).Trim();
            string? rep = vars.TryGetValue(name, out var v) ? ResolveVars(v, vars, depth + 1) : null;
            if (rep == null && comma >= 0) rep = ResolveVars(inner[(comma + 1)..].Trim(), vars, depth + 1);
            if (rep == null) return null;
            s = s[..at] + rep + s[(end + 1)..];
        }
        return null;
    }

    static int TopComma(string s)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') depth--;
            else if (s[i] == ',' && depth == 0) return i;
        }
        return -1;
    }

    static double? Num(string s) =>
        double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null;

    /// "240ms" and "0.24s" are 240. Only a sane quick duration (40 to 2000 ms), else null.
    public static int? ParseMs(string? v)
    {
        var m = Regex.Match(v ?? "", @"^\s*(-?\d*\.?\d+)\s*(ms|s)\s*$", RegexOptions.IgnoreCase);
        if (!m.Success || Num(m.Groups[1].Value) is not { } n) return null;
        double ms = n * (m.Groups[2].Value.Equals("s", StringComparison.OrdinalIgnoreCase) ? 1000 : 1);
        return ms is >= 40 and <= 2000 ? (int)Math.Floor(ms + .5) : null;
    }

    /// "6px" is 6 (0 to 500); a bare 0 is 0.
    public static double? ParsePx(string? v)
    {
        string s = (v ?? "").Trim();
        if (s == "0") return 0;
        var m = Regex.Match(s, @"^(\d*\.?\d+)\s*px$", RegexOptions.IgnoreCase);
        return m.Success && Num(m.Groups[1].Value) is { } n && n <= 500 ? n : null;
    }

    /// #rgb, #rrggbb, #rrggbbaa, rgb() or rgba(); the alpha is dropped, the tint is a hue.
    public static Rgb? ParseColor(string? v)
    {
        string s = (v ?? "").Trim().ToLowerInvariant();
        static int H(string x) => int.Parse(x, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var m = Regex.Match(s, "^#([0-9a-f]{3,4})$");
        if (m.Success) { string h = m.Groups[1].Value; return new Rgb(H($"{h[0]}{h[0]}"), H($"{h[1]}{h[1]}"), H($"{h[2]}{h[2]}")); }
        m = Regex.Match(s, "^#([0-9a-f]{6})([0-9a-f]{2})?$");
        if (m.Success) { string h = m.Groups[1].Value; return new Rgb(H(h[..2]), H(h[2..4]), H(h[4..6])); }
        m = Regex.Match(s, @"^rgba?\(\s*([\d.]+)\s*[, ]\s*([\d.]+)\s*[, ]\s*([\d.]+)\s*(?:[,/]\s*[\d.]+%?\s*)?\)$");
        if (!m.Success) return null;
        var c = new[] { Num(m.Groups[1].Value), Num(m.Groups[2].Value), Num(m.Groups[3].Value) };
        if (c.Any(x => x is not (>= 0 and <= 255))) return null;
        return new Rgb((int)Math.Floor(c[0]!.Value + .5), (int)Math.Floor(c[1]!.Value + .5), (int)Math.Floor(c[2]!.Value + .5));
    }

    static double Round4(double x) => Math.Floor(x * 10000 + .5) / 10000;

    static double[] Evenly(int n, Func<double, double> at) => Enumerable.Range(0, n).Select(i => Round4(at(i / (double)(n - 1)))).ToArray();

    /// The fallback curve, 1 - (1-p)^3.
    public static double[] EaseOutCubic(int n = CurvePoints) => Evenly(n, p => 1 - Math.Pow(1 - p, 3));

    /// Evenly spaced points read at p (0 to 1), straight between them; a list too short reads the fallback curve.
    public static double SampleCurve(double[]? points, double p)
    {
        var pts = points is { Length: >= 2 } ? points : EaseOutCubic();
        double t = Math.Clamp(double.IsNaN(p) ? 0 : p, 0, 1) * (pts.Length - 1);
        int i = Math.Min(pts.Length - 2, (int)Math.Floor(t));
        return pts[i] + (pts[i + 1] - pts[i]) * (t - i);
    }

    /// CSS linear(): missing positions spread evenly between known ones; values must be -1 to 3.
    public static double[]? ParseLinear(string? v, int n = CurvePoints)
    {
        var m = Regex.Match(v ?? "", @"^\s*linear\(([\s\S]*)\)\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var ys = new List<double>();
        var xs = new List<double?>();
        foreach (string raw in m.Groups[1].Value.Split(','))
        {
            var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 0 or > 3 || Num(parts[0]) is not (>= -1 and <= 3)) return null;
            double y = Num(parts[0])!.Value;
            if (parts.Length == 1) { ys.Add(y); xs.Add(null); continue; }
            foreach (string q in parts.Skip(1))
            {
                var pm = Regex.Match(q, @"^(-?\d*\.?\d+)%$");
                if (!pm.Success || Num(pm.Groups[1].Value) is not { } pos) return null;
                ys.Add(y); xs.Add(pos / 100);
            }
        }
        int c = ys.Count;
        if (c < 2) return null;
        xs[0] ??= 0;
        xs[c - 1] ??= Math.Max(1, xs.Max(x => x ?? 0));
        double max = double.NegativeInfinity;   // a position below an earlier one is raised to it
        for (int i = 0; i < c; i++) if (xs[i] is { } x) { max = Math.Max(max, x); xs[i] = max; }
        for (int i = 0; i < c; i++)
        {
            if (xs[i] != null) continue;
            int j = i;
            while (xs[j] == null) j++;
            double a = xs[i - 1]!.Value, b = xs[j]!.Value;
            for (int k = i; k < j; k++) xs[k] = a + (b - a) * (k - i + 1) / (j - i + 1);
            i = j;
        }
        return Evenly(n, x =>
        {
            if (x < xs[0]) return ys[0];
            int i = 0;
            while (i + 1 < c && xs[i + 1] <= x) i++;   // the last stop at or before x, so two at one place are a step
            return i == c - 1 ? ys[i] : ys[i] + (ys[i + 1] - ys[i]) * (x - xs[i]!.Value) / (xs[i + 1]!.Value - xs[i]!.Value);
        });
    }

    /// cubic-bezier(x1, y1, x2, y2), or a named easing.
    public static double[]? ParseCubicBezier(string? v, int n = CurvePoints)
    {
        string s = (v ?? "").Trim().ToLowerInvariant();
        double[]? c = s switch
        {
            "ease" => new[] { .25, .1, .25, 1 },
            "ease-in" => new[] { .42, 0, 1, 1 },
            "ease-out" => new[] { 0, 0, .58, 1 },
            "ease-in-out" => new[] { .42, 0, .58, 1 },
            "linear" => new double[] { 0, 0, 1, 1 },
            _ => null,
        };
        if (c == null)
        {
            var m = Regex.Match(s, @"^cubic-bezier\(([^)]*)\)$");
            if (!m.Success) return null;
            var q = m.Groups[1].Value.Split(',').Select(x => Num(x.Trim())).ToArray();
            if (q.Length != 4 || q.Any(x => x == null) || q[0] is not (>= 0 and <= 1) || q[2] is not (>= 0 and <= 1)) return null;
            c = q.Select(x => x!.Value).ToArray();
        }
        static double Bez(double t, double a, double b) => 3 * a * t * (1 - t) * (1 - t) + 3 * b * t * t * (1 - t) + t * t * t;
        return Evenly(n, x =>
        {
            double lo = 0, hi = 1;
            for (int it = 0; it < 40; it++) { double mid = (lo + hi) / 2; if (Bez(mid, c[0], c[2]) < x) lo = mid; else hi = mid; }
            return Bez((lo + hi) / 2, c[1], c[3]);
        });
    }

    public static double[]? ParseEasing(string? v, int n = CurvePoints) => ParseLinear(v, n) ?? ParseCubicBezier(v, n);

    public static double[] DuoCurve() => ParseCubicBezier(DuoEase)!;

    /// Both token texts to the numbers. The unfold's own names win; a var() may reach the theme's.
    public static MaxFoldNumbers Read(string? unfold, string? theme)
    {
        var u = RootVars(unfold);
        var g = RootVars(theme);
        var vars = new Dictionary<string, string>(g, StringComparer.Ordinal);
        foreach (var (k, v) in u) vars[k] = v;
        var fell = new List<string>();
        string? Get(string name) => vars.TryGetValue(name, out var v) ? ResolveVars(v, vars) : null;

        int? ms = ParseMs(Get("--unfold-quick-ms"));
        if (ms == null) fell.Add($"--unfold-quick-ms {(vars.ContainsKey("--unfold-quick-ms") ? "is not a duration" : "is missing")}, so {FallbackMs} ms");

        double[]? curve = null;
        string curveFrom = "fallback";
        foreach (string name in new[] { "--unfold-quick-in", "--unfold-in", "--m-spring" })
            if (ParseEasing(Get(name)) is { } pts) { curve = pts; curveFrom = name; break; }
        if (curve == null) { curve = EaseOutCubic(); fell.Add("no usable --unfold-in or --m-spring curve, so ease-out cubic"); }

        Rgb? tint = u.ContainsKey("--unfold-tint") ? ParseColor(Get("--unfold-tint")) : null;
        string tintFrom = "--unfold-tint";
        if (tint == null && g.TryGetValue("--lg-acc", out var acc)) { tint = ParseColor(ResolveVars(acc, g)); tintFrom = "--lg-acc"; }
        if (tint == null) { tint = FallbackTint; tintFrom = "fallback"; fell.Add("no usable --unfold-tint or --lg-acc colour, so Mantle indigo #4436E8"); }

        double blur = FallbackBlurFrac;
        string blurFrom = "fallback";
        if (ParsePx(Get("--unfold-quick-blur")) is { } quick && ParsePx(Get("--unfold-full-blur")) is { } full && full > 0)
        {
            blur = Math.Min(BlurFracMax, Round4(.018 * Math.Clamp(2 * quick / full, .3, 1)));
            blurFrom = "tokens";
        }
        else fell.Add($"--unfold-quick-blur or --unfold-full-blur is missing or not px, so a blur of {FallbackBlurFrac.ToString(CultureInfo.InvariantCulture)} of the width");
        return new MaxFoldNumbers(ms ?? FallbackMs, curve, curveFrom, tint.Value, tintFrom, blur, blurFrom, fell);
    }

    /// What <c>maxfold.config</c> is sent. Off is just that; a test run's overlay is invisible.
    public static JsonObject BuildConfig(MaxFoldNumbers t, bool on, bool test)
    {
        if (!on) return new JsonObject { ["on"] = false };
        var curve = new JsonArray();
        foreach (double v in t.CurveFrom == "--unfold-quick-in" ? t.Curve : DuoCurve()) curve.Add((JsonNode)v);
        var cfg = new JsonObject
        {
            ["on"] = true, ["ms"] = t.Ms, ["curve"] = curve, ["blurFrac"] = t.BlurFrac,
            ["tint"] = new JsonObject { ["r"] = t.Tint.R, ["g"] = t.Tint.G, ["b"] = t.Tint.B },
            // the reconstruction's own geometry, not tokens
            ["baseMix"] = 0, ["innerDark"] = 0, ["darkCap"] = 0.32, ["strips"] = 24, ["cover"] = "left", ["holdMs"] = 300,
        };
        if (test) cfg["invisible"] = true;
        return cfg;
    }
}

/// <summary>What <see cref="MaxFoldTokens.Read"/> found, and one plain line for every value that fell back.</summary>
public sealed record MaxFoldNumbers(int Ms, double[] Curve, string CurveFrom, MaxFoldTokens.Rgb Tint, string TintFrom,
    double BlurFrac, string BlurFrom, IReadOnlyList<string> Fallbacks);
