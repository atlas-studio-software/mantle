using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TopBar;

// TopBarRight.cs - the top bar's right side keeps its buttons (the CEO t_f742ea via the EM t_e3d0ea; run
// 20261130-013304-4447c2 failed a timer press with UIA 0x8000000B). Pure: no WinUI.
//
// A redraw of the right side (RenderRight: timer.state, notes.state, a strip note set or cleared, a timer face changing
// width, stats paused or back, a menu closing over a changed focus) used to clear the panel and make every button again.
// A press on the old instance was lost: a real mouse click presses one Button and releases on its replacement, and UIA's
// Invoke reaches an element that is gone. Now every stat cell, the timer and the notes button is made ONCE per key
// (KeptPool), its Click wired once, and restyled in place; the panel is changed by Steps, which never take out a child
// that stays (only the children that come or go are inserted or removed). The strip note and "stats paused" are words,
// not buttons: they are made again (a new key each time) and simply replaced.

/// <summary>One change to a panel's children: remove the child with this key, or insert it at this index.</summary>
public sealed record RightStep(bool Insert, string Key, int At);

public static class TopBarRight
{
    public const string Timer = "topbar.tool.timer", Notes = "topbar.tool.notes";

    /// A stat cell's key (its automation id).
    public static string Stat(string key) => "topbar.stat." + key;

    /// The right side's keys in order (topbar.js renderStats): the strip note, then "stats paused" or the stat cells, then
    /// the two tools when they live in the same panel (the electron face; the new look keeps them in their own host).
    /// <paramref name="noteKey"/> and <paramref name="pausedKey"/>: the words' keys this time, or null when not shown.
    public static List<string> Order(string? noteKey, string? pausedKey, IEnumerable<string> statKeys, bool toolsHere)
    {
        var o = new List<string>();
        if (noteKey != null) o.Add(noteKey);
        if (pausedKey != null) o.Add(pausedKey);
        else o.AddRange(statKeys.Select(Stat));
        if (toolsHere) { o.Add(Timer); o.Add(Notes); }
        return o;
    }

    /// The steps that turn <paramref name="now"/> into <paramref name="want"/>: first every child that is not wanted is
    /// removed (from the end), then each wanted child missing at its place is inserted there. A child in both lists is
    /// never removed while the order of the kept children is unchanged; only when it did change is the misplaced one
    /// moved (a remove and an insert of the same key, counted in <paramref name="moved"/>). Keys are unique per list.
    public static List<RightStep> Steps(IReadOnlyList<string> now, IReadOnlyList<string> want, out int moved)
    {
        ArgumentNullException.ThrowIfNull(now); ArgumentNullException.ThrowIfNull(want);
        moved = 0;
        var steps = new List<RightStep>();
        var wanted = new HashSet<string>(want, StringComparer.Ordinal);
        var cur = now.ToList();
        for (int i = cur.Count - 1; i >= 0; i--)
            if (!wanted.Contains(cur[i])) { steps.Add(new RightStep(false, cur[i], i)); cur.RemoveAt(i); }
        for (int i = 0; i < want.Count; i++)
        {
            if (i < cur.Count && cur[i] == want[i]) continue;
            int at = cur.IndexOf(want[i]);
            if (at >= 0) { steps.Add(new RightStep(false, want[i], at)); cur.RemoveAt(at); moved++; }
            steps.Add(new RightStep(true, want[i], i)); cur.Insert(i, want[i]);
        }
        return steps;
    }

    /// <paramref name="now"/> after <paramref name="steps"/> (tests, and a check the App can log against).
    public static List<string> Apply(IReadOnlyList<string> now, IEnumerable<RightStep> steps)
    {
        var cur = now.ToList();
        foreach (var s in steps)
        {
            if (s.Insert) cur.Insert(s.At, s.Key);
            else { if (cur[s.At] != s.Key) throw new SaidException($"step remove {s.Key} at {s.At} finds {cur[s.At]}"); cur.RemoveAt(s.At); }
        }
        return cur;
    }
}

/// <summary>
/// One instance per key, made the first time it is asked for and handed back every time after (the right side's
/// buttons). <c>Made</c> counts the instances ever made, so a test can see that a redraw made none.
/// </summary>
public sealed class KeptPool<T> where T : class
{
    readonly Dictionary<string, T> _items = new(StringComparer.Ordinal);
    readonly Func<string, T> _make;

    public KeptPool(Func<string, T> make) { _make = make ?? throw new ArgumentNullException(nameof(make)); }

    /// Instances made so far.
    public int Made { get; private set; }

    /// The kept instance for <paramref name="key"/>, made now if this is its first time.
    public T Get(string key)
    {
        if (_items.TryGetValue(key, out var v)) return v;
        v = _make(key); Made++;
        _items[key] = v;
        return v;
    }

    /// The kept instance, or null when it was never made.
    public T? Peek(string key) => _items.TryGetValue(key, out var v) ? v : null;
}
