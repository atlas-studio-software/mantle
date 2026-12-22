using System;

namespace Mantle.Core.Features.Launcher;

/// <summary>Where the selection goes (launcher.js move / select and its key handler; LAU-048..050).</summary>
public static class LauncherKeys
{
    /// Down and Up wrap round the ends: twelve rows, one hand.
    public static int Move(int sel, int by, int count) => count <= 0 ? 0 : ((sel + by) % count + count) % count;

    /// PageDown and PageUp stop at the ends, never wrap.
    public static int Page(int sel, int pages, int page, int count) => count <= 0 ? 0 : Math.Clamp(sel + pages * page, 0, count - 1);

    /// One page = the rows that fit, less one, so a row of the last page stays in sight.
    public static int PageSize(double viewport, double row) => row <= 0 || !(viewport > 0) ? 1 : Math.Max(1, (int)(viewport / row) - 1);

    /// The row to stay on after a merge: the one with this id when it is still there, else the first.
    public static int Keep(string? id, System.Collections.Generic.IReadOnlyList<Mantle.Core.Features.Search.LauncherRow> rows)
    {
        if (id != null)
            for (int i = 0; i < rows.Count; i++) if (rows[i].Item.Id == id) return i;
        return 0;
    }

    /// True when the row at <paramref name="sel"/> is the first of its group, so the group's heading comes into view with it (LAU-048).
    public static bool FirstOfGroup(System.Collections.Generic.IReadOnlyList<Mantle.Core.Features.Search.LauncherGroup> groups, int sel, out int group)
    {
        int at = 0;
        for (group = 0; group < groups.Count; group++)
        {
            if (groups[group].Rows.Count > 0 && at == sel) return true;
            at += groups[group].Rows.Count;
            if (at > sel) return false;
        }
        group = -1;
        return false;
    }
}
