using System;
using System.Globalization;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Apps (ui/settings/sections/applist.js): what is installed, defaults, optional features, startup.</summary>
[Section]
public static class AppsSection
{
    public static SectionDef Section => new("applist", "Apps")
    {
        Icon = "apps", Order = 50, Help = "Installed apps, default apps, optional features, startup",
        Keywords = "apps programs software applications uninstall remove install",
    };
}

/// <summary>What the Apps pages share: Electron's small words.</summary>
static class AppsText
{
    public static string? Size(double? bytes) => bytes switch
    {
        null => null,
        >= 1e9 => (bytes.Value / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1e6 => Math.Floor(bytes.Value / 1e6 + 0.5) + " MB",
        _ => Math.Max(1, Math.Floor(bytes.Value / 1e3 + 0.5)) + " KB",
    };

    public static string? Day(double? ms)
        => ms is { } t and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)t).ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture) : null;

    public static string? Dots(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } s ? s : null;

    /// Null instead of nothing, so an empty reason draws no line.
    public static string? Some(this Reading r, string path) => r.Text(path) is { Length: > 0 } s ? s : null;
}
