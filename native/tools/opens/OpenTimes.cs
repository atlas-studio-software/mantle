// OpenTimes.cs (lane n-speed; PKG-040, PKG-041, PKG-049): reads the "opened (cold|warm) via ..." lines of the app's log and
// judges them. Pure: no process, no window, no clock. ../opens.ps1 loads it with Add-Type; the unit stage compiles the same
// file (OpenTimesTests).
//
// The limits are Electron's own (tools/perf-budget.js BUDGET). Only the ceiling fails a run: a surface that needed more than
// one second, or never came. The tighter numbers are printed as under or OVER, because a cloud runner has no GPU.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>One open: Painted = its first frame, Usable = its first real rows; ms from the trigger. Problem: it never got there.</summary>
public sealed class OpenLine
{
    public string Surface = "";
    public bool Warm;
    public double? Painted, Usable;
    public string? Problem;
    /// The time a person waits: the first frame with real content in it.
    public double? Worst { get { return Painted == null ? null : Math.Max(Painted.Value, Usable ?? 0); } }
}

public static class OpenTimes
{
    public const double WarmPaintedP50 = 50, WarmPaintedP95 = 100, WarmUsableP95 = 150, ColdPaintedP95 = 400, Ceiling = 1000;

    // the time, then MantleLog.Prefix (every line of the file has it), then the surface's name
    static readonly Regex Head = new Regex(@"^(?:\d{4}-\d\d-\d\d )?\d\d:\d\d:\d\d\.\d{3} mantle-native: (?<name>[a-z]+): (?:#\d+: )?opened \((?<heat>cold|warm)[^)]*\) via ", RegexOptions.CultureInvariant);
    static readonly Regex PaintedAt = new Regex(@"\bpainted (\d+(?:\.\d+)?)\b", RegexOptions.CultureInvariant);
    static readonly Regex UsableAt = new Regex(@"\binteractive (\d+(?:\.\d+)?)\b", RegexOptions.CultureInvariant);

    /// <summary>The open a log line tells of, null when it tells of none. A line that says the window did not come, or that gives
    /// no time for its first frame or its rows, is an open with a <see cref="OpenLine.Problem"/>, never a missing one.</summary>
    public static OpenLine? Parse(string? line)
    {
        if (line == null) return null;
        var h = Head.Match(line);
        if (!h.Success) return null;
        string rest = line.Substring(h.Index + h.Length);
        var o = new OpenLine { Surface = h.Groups["name"].Value, Warm = h.Groups["heat"].Value == "warm" };
        if (rest.Contains("NOT on screen")) { o.Problem = "it closed or was hidden before its first frame"; return o; }
        o.Painted = Number(PaintedAt, rest);
        o.Usable = Number(UsableAt, rest);
        if (o.Painted == null) o.Problem = "its first frame has no time";
        else if (o.Usable == null && rest.Contains("interactive")) o.Problem = "its first rows have no time";
        return o;
    }

    /// <summary>An open that was asked for and wrote no line at all.</summary>
    public static OpenLine Missing(string surface, bool warm, string why) { return new OpenLine { Surface = surface, Warm = warm, Problem = why }; }

    static double? Number(Regex r, string s)
    {
        var m = r.Match(s);
        return m.Success ? double.Parse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture) : (double?)null;
    }

    /// <summary>Electron's rule (tools/perf-budget.js): the nearest rank, never a number nobody measured.</summary>
    public static double Quantile(IEnumerable<double> values, double p)
    {
        var s = values.OrderBy(v => v).ToArray();
        if (s.Length == 0) throw new ArgumentException("no values");
        return s[Math.Min(s.Length - 1, (int)Math.Floor(p * (s.Length - 1) + 0.5))];
    }

    /// <summary>The report, one "OPENS ..." line for each surface and heat; the last line is the verdict. A surface of
    /// <paramref name="asked"/> with no open of its own fails too: what was not measured is not fine.</summary>
    public static string[] Report(string[] asked, OpenLine[] opens)
    {
        var said = new List<string>();
        var broke = new List<string>();
        int over = 0, timed = 0;
        foreach (string name in asked)
        {
            var mine = opens.Where(o => o.Surface == name).ToArray();
            if (mine.Length == 0) { said.Add("OPENS " + name + ": no open was measured"); broke.Add(name + " was not measured"); continue; }
            foreach (bool warm in new[] { false, true })
            {
                var g = mine.Where(o => o.Warm == warm).ToArray();
                if (g.Length == 0) continue;
                string tag = name + (warm ? " warm" : " cold");
                var good = g.Where(o => o.Problem == null && o.Worst != null).ToArray();
                var bad = g.Where(o => o.Problem != null || o.Worst == null).ToArray();
                timed += good.Length;
                string text = "OPENS " + tag + ": " + g.Length + (g.Length == 1 ? " open" : " opens");
                if (good.Length > 0)
                {
                    var painted = good.Select(o => o.Painted!.Value).ToArray();
                    var usable = good.Where(o => o.Usable != null).Select(o => Math.Max(o.Usable!.Value, o.Painted!.Value)).ToArray();
                    double worst = good.Max(o => o.Worst!.Value);
                    text += "; painted p50 " + Num(Quantile(painted, .5)) + (warm ? Limit(Quantile(painted, .5), WarmPaintedP50, ref over) : "")
                        + ", p95 " + Num(Quantile(painted, .95)) + Limit(Quantile(painted, .95), warm ? WarmPaintedP95 : ColdPaintedP95, ref over)
                        + (usable.Length == 0 ? "; usable not said" : "; usable p50 " + Num(Quantile(usable, .5)) + ", p95 " + Num(Quantile(usable, .95))
                            + (warm ? Limit(Quantile(usable, .95), WarmUsableP95, ref over) : ""))
                        + "; slowest " + Num(worst) + " ms";
                    int slow = good.Count(o => o.Worst!.Value > Ceiling);
                    if (slow > 0) { text += " OVER THE CEILING (" + Num(Ceiling) + ")"; broke.Add(tag + " took " + Num(worst) + " ms"); }
                }
                if (bad.Length > 0)
                {
                    string why = bad[0].Problem ?? "no time";
                    text += "; " + bad.Length + " did not come: " + why;
                    broke.Add(tag + ": " + bad.Length + " of " + g.Length + " did not come (" + why + ")");
                }
                said.Add(text);
            }
        }
        said.Add(broke.Count == 0
            ? "OPENS: ok (" + asked.Length + " surfaces, " + timed + " opens, none over " + Num(Ceiling) + " ms; " + over + " tighter limits over, told and not failed)"
            : "OPENS: FAILED (" + string.Join("; ", broke) + ")");
        return said.ToArray();
    }

    static string Limit(double v, double limit, ref int over)
    {
        if (v <= limit) return " (limit " + Num(limit) + ": under)";
        over++;
        return " (limit " + Num(limit) + ": OVER)";
    }
    static string Num(double v) { return Math.Round(v).ToString(CultureInfo.InvariantCulture); }
}
