using System;
using System.Globalization;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A moment as Electron's sections write it (toLocaleString with a short month): "Sep 28, 2026, 09:14 PM", or
/// "28 Sep 2026, 21:14" where the day comes first and the clock has 24 hours.</summary>
public static class ShortDate
{
    /// <param name="ms">Milliseconds since 1970 (UTC), as the sidecar sends them; shown in this PC's time.</param>
    public static string Of(double ms, CultureInfo? culture = null)
    {
        try { return Of(DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime, culture); }
        catch (ArgumentOutOfRangeException) { return ms.ToString(CultureInfo.InvariantCulture); }
    }

    public static string Of(DateTime at, CultureInfo? culture = null)
    {
        var c = culture ?? CultureInfo.CurrentCulture;
        var f = c.DateTimeFormat;
        string p = f.ShortDatePattern.TrimStart('\'', ' ');
        string day = p.StartsWith('M') ? "MMM d, yyyy" : p.StartsWith('y') ? "yyyy MMM d" : "d MMM yyyy";
        return at.ToString(day + (f.ShortTimePattern.Contains('H') ? "', 'HH:mm" : "', 'hh:mm tt"), c);
    }
}
