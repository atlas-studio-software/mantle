using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Switcher;

/// <summary>
/// Every word the Alt+Tab panel says by itself (ui/switcher/switcher.js WORDS and plainThumb): exactly these, never the
/// reason as Windows or the preview code puts it. That reason goes to the log.
/// </summary>
public static class SwitcherPageWords
{
    public const string Empty = "No open windows", Untitled = "Untitled window", Hung = "Not responding", Minimized = "Minimized",
        NoPreviews = "Previews aren't available right now", Offset = "Previews may sit a little off their tiles",
        ScreenOrder = "Shown in screen order, not most recent first", ClickFailed = "That click didn't switch. Let go of Alt to switch instead.";

    /// What the box of a window without a picture says. The reasons are Previews.CloakWho, Previews.HrWords and Thumbs'.
    public static string Thumb(string? reason)
    {
        string r = reason ?? "";
        bool Has(params string[] any) => Array.Exists(any, x => r.Contains(x, StringComparison.OrdinalIgnoreCase));
        if (Has("has closed", "window closed")) return "This window has closed";
        if (Has("not allowed", "refused access", "access denied")) return "Windows doesn't let Mantle preview this window";
        // "is hiding it": Previews.CloakWho's words for a window Windows hides along with its owner
        if (Has("cloak", "hidden", "is hiding it", "another desktop", "suspended")) return "Windows is keeping this window out of sight, so there is no preview";
        if (Has("0 x 0", "no room")) return "This window has no size right now, so there is no preview";
        return "Windows didn't give Mantle a preview of this window";
    }

    /// The foot's words for one answer about the previews: null when they are all right (or only some are missing: those say so
    /// on their own tiles).
    public static string? ThumbsFoot(SwitcherThumbsMsg m)
    {
        if (!m.Ok) return NoPreviews;
        if (m.Reason != null) return Offset;
        return m.Items is { Count: > 0 } items && items.All(i => !i.Ok) ? NoPreviews : null;
    }

    /// "4 more above, 8 more below" when the rows do not all fit; null when they do.
    public static string? More(SwitcherGeometry lay, int first, int count)
    {
        if (!lay.Scroll) return null;
        int above = first * lay.Cols, below = Math.Max(0, count - (first + lay.VisibleRows) * lay.Cols);
        return above > 0 && below > 0 ? FormattableString.Invariant($"{above} more above, {below} more below")
            : above > 0 ? FormattableString.Invariant($"{above} more above") : below > 0 ? FormattableString.Invariant($"{below} more below") : null;
    }
}

/// <summary>The quiet line under the tiles: one part per thing that is not as it should be in this Alt+Tab, always in the same order.</summary>
public sealed class SwitcherFoot
{
    static readonly string[] Order = { "click", "thumbs", "order", "rows" };
    readonly Dictionary<string, string> _parts = new(StringComparer.Ordinal);

    public void Clear() => _parts.Clear();
    /// Null words take the part away.
    public void Set(string part, string? words) { if (words == null) _parts.Remove(part); else _parts[part] = words; }
    /// "" when there is nothing to say.
    public string Line => string.Join(" · ", Order.Where(_parts.ContainsKey).Select(k => _parts[k]));
}
