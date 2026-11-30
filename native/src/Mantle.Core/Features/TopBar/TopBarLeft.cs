using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.TopBar;

// TopBarLeft.cs - the top bar's left side keeps its buttons, as the right side does (TopBarRight.cs; the CEO t_04d046 /
// t_20b024 via the EM t_c5c050). Pure: no WinUI.
//
// Render used to clear the left panel and make every title again, and Fit made a new "»" each time it ran. The new look
// re-renders the whole strip on every ink side change (TopBarSurface.Ink.cs), so a press on a title could land on a
// button a redraw had thrown away. Now each title is made ONCE per title key (KeptPool, keyed by its automation id),
// "»" once, and the panel is changed only by Steps: a title that stays is never taken out; only "»" moves.
//
// A title's key is positional ("m2" is the app's third menu), so a kept button can be relabelled by an app switch. Its
// index is found from its key when the click fires (Pick), and a click on a title whose label changed since it was
// drawn is dropped: the user pressed what they saw, and that menu is gone.

/// <summary>A title press resolved when its click fires: the index now, or why it is dropped (and no menu opens).</summary>
public sealed record TitlePick(int Index, string? Dropped)
{
    public bool Ok => Dropped == null;
}

public static class TopBarLeft
{
    /// "»"'s automation id (and its key in the panel).
    public const string More = "topbar.more";
    const string TitlePrefix = "topbar.title.";

    /// A title's automation id (and its key in the panel).
    public static string Title(string key) => TitlePrefix + key;

    /// Is this panel key a title (not "»")?
    public static bool IsTitle(string id) => id != null && id.StartsWith(TitlePrefix, StringComparison.Ordinal);

    /// The title key in a title's automation id ("topbar.title.m2" -> "m2"); anything else as it is.
    public static string KeyOf(string id) => IsTitle(id) ? id[TitlePrefix.Length..] : id;

    /// The left side's keys in order: every title, and "»" at <paramref name="moreAt"/> (clamped to 0..count) when given.
    public static List<string> Order(IEnumerable<string> titleKeys, int? moreAt)
    {
        ArgumentNullException.ThrowIfNull(titleKeys);
        var o = titleKeys.Select(Title).ToList();
        if (moreAt is int at) o.Insert(Math.Clamp(at, 0, o.Count), More);
        return o;
    }

    /// Where "»" is in a laid list, or null when it is not there.
    public static int? MoreAt(IReadOnlyList<string> laid)
    {
        for (int i = 0; i < laid.Count; i++) if (laid[i] == More) return i;
        return null;
    }

    /// The title keys of a laid list, in order ("»" left out).
    public static List<string> TitleKeys(IEnumerable<string> laid) => laid.Where(IsTitle).Select(KeyOf).ToList();

    /// The steps that turn <paramref name="now"/> into <paramref name="want"/>, never moving a title: when the titles and
    /// "»"'s place are the same, none; otherwise "»" comes out first (if it is in), the titles change by TopBarRight.Steps
    /// (only those that come or go), and "»" goes in at its wanted place. <paramref name="moved"/> counts titles moved
    /// (TopBarRight.Steps' moves: only when the titles' own order changed, which their keys never do).
    public static List<RightStep> Steps(IReadOnlyList<string> now, IReadOnlyList<string> want, out int moved)
    {
        ArgumentNullException.ThrowIfNull(now); ArgumentNullException.ThrowIfNull(want);
        moved = 0;
        var nowT = now.Where(k => k != More).ToList();
        var wantT = want.Where(k => k != More).ToList();
        int? nowAt = MoreAt(now), wantAt = MoreAt(want);
        var steps = new List<RightStep>();
        if (nowAt == wantAt && nowT.SequenceEqual(wantT, StringComparer.Ordinal)) return steps;
        if (nowAt is int na) steps.Add(new RightStep(false, More, na));
        steps.AddRange(TopBarRight.Steps(nowT, wantT, out moved));
        if (wantAt is int wa) steps.Add(new RightStep(true, More, wa));
        return steps;
    }

    /// A press on the title with <paramref name="key"/>, resolved when the click fires: its index in
    /// <paramref name="titles"/> now, or dropped when it is no longer a title or its label is no longer the one it
    /// showed (<paramref name="shown"/>, the label it was last drawn with; null: never drawn).
    public static TitlePick Pick(IReadOnlyList<TopBarTitle> titles, string key, string? shown)
    {
        ArgumentNullException.ThrowIfNull(titles);
        for (int i = 0; i < titles.Count; i++)
        {
            if (!string.Equals(titles[i].Key, key, StringComparison.Ordinal)) continue;
            return string.Equals(titles[i].Label, shown, StringComparison.Ordinal)
                ? new TitlePick(i, null)
                : new TitlePick(-1, "its label changed since it was drawn: the titles moved on under the press");
        }
        return new TitlePick(-1, "it is no longer a title");
    }
}
