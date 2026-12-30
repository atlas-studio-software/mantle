using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.BarShell;

/// <summary>
/// Where the bar's settings links go (lib/open-route.js): Mantle Settings, at the page that covers the Windows page asked
/// for; Windows' own page when Mantle has none, or when Mantle Settings did not open, and then with the reason. Anything
/// that is not an <c>ms-settings:</c> page (Windows' Wi-Fi list, its quick settings) is Windows' own as asked.
/// </summary>
public static class SettingsLink
{
    /// <param name="FellBack">Windows' page came up in place of Mantle's: why.</param>
    /// <param name="Failed">Nothing opened: why.</param>
    public sealed record Said(string? FellBack = null, string? Failed = null)
    {
        public bool Ok => Failed == null;
    }

    public const string FellBackTitle = "Opened Windows Settings";

    /// What <c>settings.open</c> takes for this link; empty = its front page, null = no page of Mantle's is it.
    public static JsonObject? ArgsFor(string target)
    {
        string t = target.Trim();
        if (!t.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return null;
        if (t["ms-settings:".Length..].Trim('/').Length == 0) return new JsonObject();
        return SettingsTable.CoverOf(t) is { } c ? new JsonObject { ["section"] = c.Section, ["page"] = c.Page, ["row"] = c.Row } : null;
    }

    /// Where to go instead when Windows would not open an address: its Wi-Fi list has a settings page that does the same
    /// (qs-more.js openOut's fallback, BAR-624). Null = nowhere else.
    static string? InsteadOf(string target) =>
        target.Trim().StartsWith("ms-availablenetworks:", StringComparison.OrdinalIgnoreCase) ? "ms-settings:network-wifi" : null;

    /// <param name="mantle">settings.open with these arguments.</param>
    /// <param name="windows">Opens the address with Windows; null = it opened, else why not.</param>
    public static async Task<Said> OpenAsync(string target, Func<JsonObject, Task<CommandResult>> mantle, Func<string, string?> windows)
    {
        string? why = null;
        if (ArgsFor(target) is { } args)
        {
            try { why = BarAnswer.Failure(await mantle(args)); }
            catch (Exception e) { why = PlatformWords.Why(e); }
            if (why == null) return new();
        }
        string? no;
        try { no = windows(target); }
        catch (Exception e) { no = PlatformWords.Why(e); }
        if (no == null) return new(FellBack: why);
        if (InsteadOf(target) is { } other)
        {
            var then = await OpenAsync(other, mantle, windows);
            return then.Ok ? then : new(Failed: no + "; then " + then.Failed);
        }
        return new(Failed: why == null ? no : why + "; then " + no);
    }
}
