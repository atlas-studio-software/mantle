using System;

namespace Mantle.Core.Features.Launcher;

/// <summary>The Start button's press can close an open launcher (it loses the keyboard) before the click arrives: that click opens
/// nothing (lib/surface-gate.js). Both times are of one clock; the press and the close come in either order.</summary>
public static class SameClick
{
    public const int SlackMs = 250;
    public static bool Closed(long pressAt, long clickedAwayAt) => pressAt >= 0 && clickedAwayAt >= 0 && clickedAwayAt >= pressAt - SlackMs;
}

/// <summary>The background rebuild of the index (LAU-018): at most every 30 s, and a new search only when a source's count changed.</summary>
public sealed class IndexFreshen
{
    public const int EveryMs = 30_000, AfterMs = 250;
    long _last = long.MinValue / 2;

    public bool Due(long nowMs)
    {
        if (nowMs - _last < EveryMs) return false;
        _last = nowMs;
        return true;
    }

    /// The per-source counts as one text: two of them differ exactly when a source has more or fewer rows.
    public static string Counts(System.Collections.Generic.IEnumerable<LauncherIndex.IndexSource> sources)
    {
        var parts = new System.Collections.Generic.List<string>();
        foreach (var s in sources) parts.Add(s.Name + ":" + s.Count);
        return string.Join('|', parts);
    }
}
