using System;
using System.Globalization;

namespace Mantle.Core.Features.Wallpapers.Window;

/// <summary>Small helpers for the window's words.</summary>
static class WallpaperWords
{
    public static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A reason as a sentence: with its full stop, and a capital unless it follows a "Could not …:".</summary>
    public static string Sentence(string s, bool cap = true)
    {
        s = s.Trim();
        if (s == "") return "";
        if (cap) s = Cap(s);
        return s[^1] is '.' or '!' or '?' or '…' ? s : s + ".";
    }

    /// <summary>The library's reasons name the wallpaper ("X" cannot play: why). After a headline that already does, only the why is left.</summary>
    public static string After(string reason, string title)
    {
        string named = $"\"{title}\" ";
        if (!reason.StartsWith(named, StringComparison.Ordinal)) return reason;
        string rest = reason[named.Length..];
        foreach (string s in new[] { "cannot play: ", "cannot be used: " }) if (rest.StartsWith(s, StringComparison.Ordinal)) return rest[s.Length..];
        return "it " + rest;
    }

    public static string FileName(string path)
    {
        string p = path.TrimEnd('\\', '/');
        string name = p[(p.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        return name == "" ? path : name;
    }

    /// "2026-03-04 12:00" on his clock, "" when it is no time at all.
    public static string When(string iso)
        => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
}
