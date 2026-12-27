using System;
using System.Globalization;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>Numbers as the task manager writes them. Null (or not a number) gives null: the cell then shows a dash and why.</summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static bool Ok(double? n) => n is { } v && double.IsFinite(v);

    /// Half goes up, as JavaScript rounds.
    private static double Round(double n) => Math.Floor(n + 0.5);

    private static string Fixed(double n, int places) => Math.Round(n, places, MidpointRounding.AwayFromZero).ToString("F" + places, Inv);

    /// <c>12,345</c>
    public static string? Num(double? n) => Ok(n) ? Round(n!.Value).ToString("N0", Inv) : null;

    /// <c>0%</c>, <c>3.2%</c>, <c>47%</c>
    public static string? Pct(double? n) => !Ok(n) ? null : n <= 0 ? "0%" : n < 10 ? Fixed(n!.Value, 1) + "%" : Round(n!.Value).ToString("F0", Inv) + "%";

    /// <c>47%</c>, never a decimal.
    public static string? Pct0(double? n) => Ok(n) ? Round(n!.Value).ToString("F0", Inv) + "%" : null;

    /// Bytes as <c>1,234.5 MB</c>
    public static string? Mb(double? bytes) => Ok(bytes) ? (bytes!.Value / 1048576).ToString("N1", Inv) + " MB" : null;

    /// Bytes as <c>1,235 MB</c>
    public static string? MbWhole(double? bytes) => Ok(bytes) ? Num(bytes!.Value / 1048576) + " MB" : null;

    /// Bytes as <c>11.7 GB</c>
    public static string? Gb(double? bytes, int places = 1) => Ok(bytes) ? Fixed(bytes!.Value / 1073741824, places) + " GB" : null;

    /// Bytes as <c>1,234 K</c>
    public static string? Kb(double? bytes) => Ok(bytes) ? Num(bytes!.Value / 1024) + " K" : null;

    /// Bytes a second as <c>1.5 MB/s</c>
    public static string? Rate(double? bytes)
    {
        if (!Ok(bytes)) return null;
        var mb = bytes!.Value / 1048576;
        return mb < 0.05 ? "0 MB/s" : mb.ToString("N1", Inv) + " MB/s";
    }

    /// Bytes a second as <c>1.5 Mbps</c>
    public static string? Mbps(double? bytes)
    {
        if (!Ok(bytes)) return null;
        var m = bytes!.Value * 8 / 1e6;
        return m < 0.05 ? "0 Mbps" : m.ToString("N1", Inv) + " Mbps";
    }

    /// Seconds as <c>3:04:05:06</c>
    public static string? Uptime(double? seconds)
    {
        if (!Ok(seconds)) return null;
        var s = (long)Math.Max(0, seconds!.Value);
        return string.Create(Inv, $"{s / 86400}:{s / 3600 % 24:00}:{s / 60 % 60:00}:{s % 60:00}");
    }

    /// Seconds as <c>27:04:05</c>
    public static string? Hms(double? seconds)
    {
        if (!Ok(seconds)) return null;
        var s = (long)Math.Max(0, seconds!.Value);
        return string.Create(Inv, $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}");
    }

    /// <summary>One failure in words: <c>head (what went wrong). tail</c>. A message that is already a whole sentence of
    /// Mantle's own is used as it is.</summary>
    public static string Fail(string head, string? error, string tail)
    {
        var e = (error ?? "").Trim();
        if (e.StartsWith("Mantle did not answer.", StringComparison.Ordinal) || e.StartsWith("This page asked Mantle for something", StringComparison.Ordinal))
            return e;
        e = e.TrimEnd('.');
        return (e.Length == 0 ? head + "." : head + " (" + e + ").") + (tail.Length == 0 ? "" : " " + tail);
    }

    /// How warm a cell is, 0 to 5: how many of the steps the value has reached.
    public static int Heat(double? value, params ReadOnlySpan<double> steps)
    {
        if (!Ok(value)) return 0;
        var n = 0;
        foreach (var s in steps) if (value >= s) n++;
        return Math.Min(n, 5);
    }
}
